using System.Globalization;
using System.Text.RegularExpressions;

namespace RonPresence;

/// <summary>Contenu affiché sur Discord.</summary>
internal sealed record PresenceActivity(string Details)
{
    public string? State { get; init; }
    public string ImageText { get; init; } = "Ready or Not";
    public DateTimeOffset? Start { get; init; }
    public int PartySize { get; init; }
    public int PartyMax { get; init; }
}

/// <summary>
/// Met l'état de la partie en mots. Discord n'offre que deux lignes : en mission, la seconde alterne
/// entre suspects, objectifs et escouade, et revient aux suspects dès qu'il se passe quelque chose.
/// </summary>
internal sealed partial class PresenceBuilder(TimeSpan rotation)
{
    private const int DiscordTextLimit = 128;
    private static readonly TimeSpan TimerTolerance = TimeSpan.FromSeconds(3);
    private static readonly TextInfo French = CultureInfo.GetCultureInfo("fr-FR").TextInfo;

    /// <summary>Mots de liaison français et anglais, y compris les lettres élidées : d', l', 's, 't.</summary>
    private static readonly HashSet<string> LinkWords =
    [
        "de", "du", "des", "la", "le", "les", "un", "une", "et", "ou", "à", "au", "aux", "en", "sur", "dans", "par", "pour", "d", "l",
        "of", "the", "and", "a", "an", "to", "in", "on", "at", "for", "s", "t",
    ];

    private DateTimeOffset? _missionStart;
    private TimeSpan _lastElapsed;
    private (int, int, int) _lastContacts;
    private DateTimeOffset? _pageSince;
    private int _page;

    public PresenceActivity Build(GameSnapshot game, DateTimeOffset gameStarted, DateTimeOffset now)
    {
        if (game.Phase != GamePhase.Mission) (_missionStart, _lastContacts, _page, _pageSince) = (null, default, 0, null);

        var activity = game.Phase switch
        {
            GamePhase.MainMenu => new PresenceActivity("Dans le menu principal") { Start = gameStarted },
            GamePhase.Loading => new PresenceActivity("Chargement…") { State = Title(game), Start = gameStarted },
            GamePhase.Headquarters => Headquarters(game) with { Start = gameStarted },
            GamePhase.Training => new PresenceActivity("À l'entraînement") { Start = gameStarted },
            GamePhase.Briefing => new PresenceActivity(Title(game) ?? "En mission") { State = "Briefing et équipement", ImageText = Setting(game) },
            GamePhase.Mission => Mission(game, now),
            GamePhase.MissionEnded => Debriefing(game),
            GamePhase.Unknown => new PresenceActivity("En jeu") { Start = gameStarted },
            _ => new PresenceActivity("Lancement du jeu") { Start = gameStarted },
        };

        if (game.Session is SessionKind.Public or SessionKind.Friends || game.Players > 1)
            activity = activity with { PartySize = Math.Max(1, game.Players), PartyMax = Math.Max(1, game.MaxPlayers) };

        return activity with { Details = Clip(activity.Details)!, State = Clip(activity.State), ImageText = Clip(activity.ImageText)! };
    }

    private static PresenceActivity Headquarters(GameSnapshot game)
    {
        const string place = "Au poste de police";
        if (game.Commander)
            return new PresenceActivity(CommanderLabel(game)) { State = Join(place, game.CompletedMissions > 0 ? Count(game.CompletedMissions, "mission réussie", "missions réussies") : null) };

        return new PresenceActivity(place)
        {
            State = game.Session switch
            {
                SessionKind.Public => "Salon public",
                SessionKind.Friends => "Salon entre amis",
                _ => "Prépare la prochaine mission",
            },
        };
    }

    private PresenceActivity Mission(GameSnapshot game, DateTimeOffset now)
    {
        var activity = new PresenceActivity(Title(game) ?? "En mission") { ImageText = Setting(game) };
        if (game.Paused)
        {
            _missionStart = null;
            return activity with { State = "En pause" };
        }
        return activity with { State = CurrentPage(game, now), Start = MissionStart(game, now) };
    }

    /// <summary>Le début affiché ne bouge que si le chrono du jeu s'en écarte vraiment, pour ne pas renvoyer l'activité à chaque seconde.</summary>
    private DateTimeOffset MissionStart(GameSnapshot game, DateTimeOffset now)
    {
        var start = now - game.Elapsed;
        var running = game.Elapsed != _lastElapsed;
        _lastElapsed = game.Elapsed;
        if (_missionStart is not { } shown || running && (start - shown).Duration() > TimerTolerance) _missionStart = shown = start;
        return shown;
    }

    private string CurrentPage(GameSnapshot game, DateTimeOffset now)
    {
        var contacts = (game.SuspectsArrested, game.SuspectsNeutralized, game.CiviliansRescued);
        _pageSince ??= now;
        if (contacts != _lastContacts) (_lastContacts, _page, _pageSince) = (contacts, 0, now);
        else if (rotation > TimeSpan.Zero && now - _pageSince >= rotation) (_page, _pageSince) = (_page + 1, now);

        string[] pages = [.. new[] { Contacts(game), Objectives(game), Squad(game) }.OfType<string>()];
        return pages[_page % pages.Length];
    }

    private static string Contacts(GameSnapshot game) => Join(
        game.SuspectsArrested > 0 ? Count(game.SuspectsArrested, "arrêté", "arrêtés") : null,
        game.SuspectsNeutralized > 0 ? Count(game.SuspectsNeutralized, "neutralisé", "neutralisés") : null,
        game.CiviliansRescued > 0 ? Count(game.CiviliansRescued, "civil sauvé", "civils sauvés") : null) ?? "Aucun contact pour l'instant";

    private static string? Objectives(GameSnapshot game) =>
        game.ObjectivesTotal == 0 ? null
        : game.CurrentObjective is null ? $"Objectifs {game.ObjectivesDone}/{game.ObjectivesTotal}"
        : $"Objectifs {game.ObjectivesDone}/{game.ObjectivesTotal} · {game.CurrentObjective}";

    private static string? Squad(GameSnapshot game) => Join(
        game.PlayerDown ? "Hors combat" : game.HealthPercent is { } health ? $"Santé {health} %" : null,
        game.SquadTotal > 1 ? $"Escouade {game.SquadAlive}/{game.SquadTotal}" : null,
        game.PlayerDown ? null : game.Weapon);

    private static PresenceActivity Debriefing(GameSnapshot game)
    {
        var outcome = game.Result switch
        {
            { Failed: true } => "Mission échouée",
            { Cleared: true } or { ObjectivesCleared: true } => "Mission accomplie",
            _ => "Mission terminée",
        };
        return new PresenceActivity(TitleCase(game.Mission) is { } mission ? $"{mission} · {outcome}" : outcome)
        {
            State = game.Result is { MaxScore: > 0 } result ? $"Note {result.Grade} · {result.Score}/{result.MaxScore} pts" : null,
            ImageText = Join(Setting(game), $"Durée {game.Elapsed:h\\:mm\\:ss}")!,
        };
    }

    private static string? Title(GameSnapshot game) => Join(TitleCase(game.Mission), game.Mode);

    /// <summary>Texte au survol du logo.</summary>
    private static string Setting(GameSnapshot game) => Join(
        TitleCase(game.Location),
        game.Difficulty is null ? null : $"Difficulté : {DifficultyName(game.Difficulty)}",
        game.Commander ? CommanderLabel(game) : null) ?? "Ready or Not";

    /// <summary>Le jeu ne donne ce nom qu'en anglais ; une difficulté ajoutée par un mod garde le sien.</summary>
    private static string DifficultyName(string name) => name switch { "Casual" => "Facile", "Hard" => "Difficile", _ => name };

    private static string CommanderLabel(GameSnapshot game) => game.Ironman ? "Mode Commandant (Ironman)" : "Mode Commandant";

    private static string Count(int count, string one, string many) => $"{count} {(count > 1 ? many : one)}";

    private static string? Join(params string?[] parts) =>
        string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : null;

    /// <summary>
    /// Le jeu écrit la plupart de ses noms en capitales : « COTEAU DE SULLIVAN » devient « Coteau de Sullivan ».
    /// Dans un texte mixte comme « LOGEMENTS 213 Park », les mots courts sont laissés : ce sont peut-être des sigles.
    /// </summary>
    private static string? TitleCase(string? text)
    {
        if (text is null) return null;
        var allCapitals = !text.Any(char.IsLower);
        return Word().Replace(text, match =>
        {
            var word = match.Value;
            if (!allCapitals && (word.Length <= 4 || word.Any(char.IsLower))) return word;
            var lower = French.ToLower(word);
            var startsSentence = match.Index == 0 || text[..match.Index].TrimEnd() is [.., '.' or '!' or '?' or ':'];
            return LinkWords.Contains(lower) && !startsSentence ? lower : French.ToTitleCase(lower);
        });
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    private static string? Clip(string? text) =>
        text is null || text.Length <= DiscordTextLimit ? text : text[..(DiscordTextLimit - 1)] + "…";
}
