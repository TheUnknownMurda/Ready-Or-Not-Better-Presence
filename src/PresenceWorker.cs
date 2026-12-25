using System.Diagnostics;

namespace RonPresence;

/// <summary>Attend le jeu, le lit chaque seconde et tient Discord à jour, sur un fil de faible priorité.</summary>
internal sealed class PresenceWorker
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1), Idle = TimeSpan.FromSeconds(3), Retry = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StartupLimit = TimeSpan.FromMinutes(3);

    // Discord accepte 5 mises à jour par tranche de 20 secondes et ignore le surplus.
    private const int BurstSize = 5;
    private static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(20);

    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private readonly Config _config;
    private readonly DiscordIpc _discord;
    private readonly Queue<DateTimeOffset> _sends = new();

    private PresenceActivity? _shown;
    private string? _lastFailure;
    private DateTimeOffset _nextConnection;

    public PresenceWorker(Config config)
    {
        _config = config;
        _discord = new DiscordIpc(config.ClientId, config.LargeImage);
        _thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Presence" };
    }

    public string Status { get; private set; } = "Démarrage";

    public void Start() => _thread.Start();

    public void Stop()
    {
        _stop.Cancel();
        _thread.Join(TimeSpan.FromSeconds(3));
    }

    private void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var game = FindGame();
                if (game is not null) Follow(game);
                else Status = "En attente de Ready or Not";
            }
            catch (Exception e)
            {
                if (_lastFailure != e.Message) Log.Write($"Erreur inattendue : {e}");
                _lastFailure = e.Message;
            }
            _stop.Token.WaitHandle.WaitOne(Idle);
        }
    }

    private static Process? FindGame()
    {
        Process? game = null;
        foreach (var process in Process.GetProcesses())
        {
            if (game is null && process.ProcessName.StartsWith("ReadyOrNot", StringComparison.OrdinalIgnoreCase)
                && process.ProcessName.EndsWith("-Shipping", StringComparison.OrdinalIgnoreCase)) game = process;
            else process.Dispose();
        }
        return game;
    }

    private void Follow(Process game)
    {
        Log.Write($"Jeu détecté ({game.ProcessName}, processus {game.Id}).");
        var started = new DateTimeOffset(game.StartTime);
        var builder = new PresenceBuilder(TimeSpan.FromSeconds(_config.RotationSeconds));
        GameMemory? memory = null;
        GameReader? reader = null;
        var nextAttach = DateTimeOffset.MinValue;
        string? attachError = null;

        try
        {
            while (!_stop.IsCancellationRequested && !game.HasExited)
            {
                if (reader is null && DateTimeOffset.UtcNow >= nextAttach)
                {
                    try
                    {
                        memory = new GameMemory(game);
                        reader = new GameReader(memory);
                        attachError = null;
                        Log.Write("Lecture de la partie active.");
                    }
                    catch (Exception e)
                    {
                        // Normal pendant le lancement : le moteur n'a pas encore créé ses tables.
                        memory?.Dispose();
                        nextAttach = DateTimeOffset.UtcNow + Idle;
                        if (attachError != e.Message) Log.Write($"Jeu pas encore lisible : {attachError = e.Message}");
                    }
                }

                var snapshot = reader?.Read() ?? new GameSnapshot(DateTimeOffset.UtcNow - started < StartupLimit ? GamePhase.Starting : GamePhase.Unknown);
                var now = DateTimeOffset.UtcNow; // après la lecture : le chrono de mission en dépend
                var activity = builder.Build(snapshot, started, now);
                Publish(game.Id, activity, now);

                Status = !_discord.IsConnected ? _discord.LastError is { } error ? $"Discord indisponible : {error}" : "En attente de Discord"
                    : snapshot.Phase == GamePhase.Unknown ? $"Détails illisibles : {attachError}"
                    : activity.Details;
                _stop.Token.WaitHandle.WaitOne(Tick);
            }
        }
        finally
        {
            memory?.Dispose();
            if (_discord.IsConnected) _discord.SetActivity(game.Id, null);
            _discord.Dispose();
            _shown = null;
            Log.Write("Jeu fermé ou application quittée : activité effacée.");
        }
    }

    private void Publish(int gameProcessId, PresenceActivity activity, DateTimeOffset now)
    {
        if (!_discord.IsConnected)
        {
            _shown = null;
            if (now < _nextConnection) return;
            _nextConnection = now + Retry;
            if (!_discord.TryConnect()) return;
            Log.Write("Connecté à Discord.");
        }
        if (activity == _shown) return;

        while (_sends.TryPeek(out var oldest) && now - oldest >= BurstWindow) _sends.Dequeue();
        if (_sends.Count >= BurstSize) return; // l'état le plus récent partira dès qu'une place se libère

        _sends.Enqueue(now);
        _discord.SetActivity(gameProcessId, activity);
        _shown = activity;
        Log.Write($"→ {activity.Details} | {activity.State} | {activity.ImageText}{(activity.PartySize > 0 ? $" | {activity.PartySize}/{activity.PartyMax}" : "")}");
    }
}
