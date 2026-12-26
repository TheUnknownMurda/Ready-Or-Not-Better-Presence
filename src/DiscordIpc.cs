using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RonPresence;

/// <summary>Liaison locale avec le client Discord (stable, PTB ou Canary) par son canal nommé.</summary>
internal sealed class DiscordIpc(string clientId, string largeImage) : IDisposable
{
    private enum Opcode { Handshake, Frame, Close, Ping, Pong }

    private const string DownloadPage = "https://github.com/TheUnknownMurda/Ready-Or-Not-Better-Presence/releases/latest";
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(3);

    private readonly string _partyId = Guid.NewGuid().ToString("N");
    private readonly Lock _writing = new();
    private NamedPipeClientStream? _pipe;

    public bool IsConnected => _pipe is { IsConnected: true };

    /// <summary>Dernier refus de Discord, par exemple un identifiant d'application invalide.</summary>
    public string? LastError { get; private set; }

    public bool TryConnect()
    {
        Dispose();
        foreach (var path in Directory.EnumerateFiles(@"\\.\pipe\", "discord-ipc-*").Order())
        {
            var pipe = new NamedPipeClientStream(".", Path.GetFileName(path), PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                pipe.Connect(1000);
                _pipe = pipe;
                var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = ReadLoopAsync(pipe, ready);
                Send(Opcode.Handshake, new JsonObject { ["v"] = 1, ["client_id"] = clientId });
                if (ready.Task.Wait(TimeSpan.FromSeconds(5)) && ready.Task.Result)
                {
                    LastError = null;
                    return true;
                }
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException)
            {
                LastError = e.Message;
            }
            Dispose();
        }
        return false;
    }

    /// <summary>Affiche l'activité, ou l'efface si elle est nulle.</summary>
    public void SetActivity(int gameProcessId, PresenceActivity? activity)
    {
        try
        {
            Send(Opcode.Frame, new JsonObject
            {
                ["cmd"] = "SET_ACTIVITY",
                ["args"] = new JsonObject { ["pid"] = gameProcessId, ["activity"] = activity is null ? null : ToJson(activity) },
                ["nonce"] = Guid.NewGuid().ToString(),
            });
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException)
        {
            Dispose(); // Discord est fermé ou figé : la reconnexion se fera au prochain envoi
        }
    }

    private JsonObject ToJson(PresenceActivity activity)
    {
        var json = new JsonObject
        {
            ["type"] = 0,
            ["details"] = activity.Details,
            ["assets"] = new JsonObject { ["large_image"] = largeImage, ["large_text"] = activity.ImageText },
            ["buttons"] = new JsonArray(new JsonObject { ["label"] = "Get This Presence", ["url"] = DownloadPage }),
            ["instance"] = false,
        };
        if (activity.State is not null) json["state"] = activity.State;
        if (activity.Start is { } start) json["timestamps"] = new JsonObject { ["start"] = start.ToUnixTimeMilliseconds() };
        if (activity.PartySize > 0) json["party"] = new JsonObject { ["id"] = _partyId, ["size"] = new JsonArray(activity.PartySize, activity.PartyMax) };
        return json;
    }

    private void Send(Opcode opcode, JsonObject payload)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(payload);
        var frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, (int)opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);

        // Un Discord figé ne lit plus son canal : sans délai, l'écriture attendrait indéfiniment.
        using var timeout = new CancellationTokenSource(SendTimeout);
        lock (_writing) (_pipe ?? throw new IOException("Discord n'est pas connecté.")).WriteAsync(frame, timeout.Token).AsTask().GetAwaiter().GetResult();
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, TaskCompletionSource<bool> ready)
    {
        try
        {
            var header = new byte[8];
            while (true)
            {
                await pipe.ReadExactlyAsync(header).ConfigureAwait(false);
                var body = new byte[Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4)), 0, 1 << 20)];
                await pipe.ReadExactlyAsync(body).ConfigureAwait(false);
                var message = JsonNode.Parse(body) as JsonObject;
                var name = (string?)message?["evt"];

                switch ((Opcode)BinaryPrimitives.ReadInt32LittleEndian(header))
                {
                    case Opcode.Ping:
                        Send(Opcode.Pong, message ?? []);
                        break;
                    case Opcode.Close:
                        Report((string?)message?["message"]);
                        return;
                    case Opcode.Frame when name == "READY":
                        ready.TrySetResult(true);
                        break;
                    case Opcode.Frame when name == "ERROR":
                        Report((string?)message?["data"]?["message"]);
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException or JsonException)
        {
            // Canal fermé par Discord ou par nous
        }
        finally
        {
            ready.TrySetResult(false);
            pipe.Dispose();
        }
    }

    private void Report(string? error)
    {
        LastError = error;
        Log.Write($"Discord : {error}");
    }

    public void Dispose()
    {
        _pipe?.Dispose();
        _pipe = null;
    }
}
