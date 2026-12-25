using System.Text.Json;

namespace RonPresence;

/// <summary>Réglages lus dans config.json, à côté du programme. Un fichier absent ou invalide laisse les valeurs par défaut.</summary>
internal sealed record Config
{
    public string ClientId { get; init; } = "1585887941136351265";
    public string LargeImage { get; init; } = "logo";

    /// <summary>Durée d'affichage de chaque information en mission ; 0 pour ne montrer que les suspects.</summary>
    public int RotationSeconds { get; init; } = 12;

    public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, "config.json");

    public static Config Load()
    {
        try
        {
            var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), JsonSerializerOptions.Web) ?? new Config();
            return config with { RotationSeconds = config.RotationSeconds <= 0 ? 0 : Math.Clamp(config.RotationSeconds, 5, 600) };
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Write($"config.json ignoré : {e.Message}");
            return new Config();
        }
    }
}
