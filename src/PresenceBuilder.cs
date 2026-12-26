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
/// Met l'état de la partie en mots, en anglais. Discord n'offre que deux lignes : en mission, la seconde alterne
/// entre suspects, objectifs et escouade, et revient aux suspects dès qu'il se passe quelque chose.
/// </summary>
internal sealed partial class PresenceBuilder(TimeSpan rotation)
{
    private const int DiscordTextLimit = 128;
    private static readonly TimeSpan TimerTolerance = TimeSpan.FromSeconds(3);

    /// <summary>Mots laissés en minuscules dans un titre, y compris la fin de « Sullivan's » et de « Don't ».</summary>
    private static readonly HashSet<string> LinkWords = ["of", "the", "and", "or", "a", "an", "to", "in", "on", "at", "by", "for", "s", "t"];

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
            GamePhase.MainMenu => new PresenceActivity("In the main menu") { Start = gameStarted },
            GamePhase.Loading => new PresenceActivity("Loading…") { State = Title(game), Start = gameStarted },
            GamePhase.Headquarters => Headquarters(game) with { Start = gameStarted },
            GamePhase.Training => new PresenceActivity("In training") { Start = gameStarted },
            GamePhase.Briefing => new PresenceActivity(Title(game) ?? "On a mission") { State = "Briefing and loadout", ImageText = Setting(game) },
            GamePhase.Mission => Mission(game, now),
            GamePhase.MissionEnded => Debriefing(game),
            GamePhase.Unknown => new PresenceActivity("In game") { Start = gameStarted },
            _ => new PresenceActivity("Starting the game") { Start = gameStarted },
        };

        if (game.Session is SessionKind.Public or SessionKind.Friends || game.Players > 1)
            activity = activity with { PartySize = Math.Max(1, game.Players), PartyMax = Math.Max(1, game.MaxPlayers) };

        return activity with { Details = Clip(activity.Details)!, State = Clip(activity.State), ImageText = Clip(activity.ImageText)! };
    }

    private static PresenceActivity Headquarters(GameSnapshot game)
    {
        const string place = "At the police station";
        if (game.Commander)
            return new PresenceActivity(CommanderLabel(game)) { State = Join(place, game.CompletedMissions > 0 ? $"{Count(game.CompletedMissions, "mission")} completed" : null) };

        return new PresenceActivity(place)
        {
            State = game.Session switch
            {
                SessionKind.Public => "Public lobby",
                SessionKind.Friends => "Friends lobby",
                _ => "Preparing the next mission",
            },
        };
    }

    private PresenceActivity Mission(GameSnapshot game, DateTimeOffset now)
    {
        var activity = new PresenceActivity(Title(game) ?? "On a mission") { ImageText = Setting(game) };
        if (game.Paused)
        {
            _missionStart = null;
            return activity with { State = "Paused" };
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
        game.SuspectsArrested > 0 ? $"{game.SuspectsArrested} arrested" : null,
        game.SuspectsNeutralized > 0 ? $"{game.SuspectsNeutralized} neutralized" : null,
        game.CiviliansRescued > 0 ? $"{Count(game.CiviliansRescued, "civilian")} rescued" : null) ?? "No contact yet";

    private static string? Objectives(GameSnapshot game) =>
        game.ObjectivesTotal == 0 ? null
        : game.CurrentObjective is null ? $"Objectives {game.ObjectivesDone}/{game.ObjectivesTotal}"
        : $"Objectives {game.ObjectivesDone}/{game.ObjectivesTotal} · {game.CurrentObjective}";

    private static string? Squad(GameSnapshot game) => Join(
        game.PlayerDown ? "Out of action" : game.HealthPercent is { } health ? $"Health {health}%" : null,
        game.SquadTotal > 1 ? $"Squad {game.SquadAlive}/{game.SquadTotal}" : null,
        game.PlayerDown ? null : game.Weapon);

    private static PresenceActivity Debriefing(GameSnapshot game)
    {
        var outcome = game.Result switch
        {
            { Failed: true } => "Mission failed",
            { Cleared: true } or { ObjectivesCleared: true } => "Mission complete",
            _ => "Mission over",
        };
        return new PresenceActivity(TitleCase(game.Mission) is { } mission ? $"{mission} · {outcome}" : outcome)
        {
            State = game.Result is { MaxScore: > 0 } result ? $"Grade {result.Grade} · {result.Score}/{result.MaxScore} pts" : null,
            ImageText = Join(Setting(game), $"Duration {game.Elapsed:h\\:mm\\:ss}")!,
        };
    }

    private static string? Title(GameSnapshot game) => Join(TitleCase(game.Mission), game.Mode);

    /// <summary>Texte au survol du logo.</summary>
    private static string Setting(GameSnapshot game) => Join(
        TitleCase(game.Location),
        game.Difficulty is null ? null : $"Difficulty: {game.Difficulty}",
        game.Commander ? CommanderLabel(game) : null) ?? "Ready or Not";

    private static string CommanderLabel(GameSnapshot game) => game.Ironman ? "Commander Mode (Ironman)" : "Commander Mode";

    private static string Count(int count, string noun) => $"{count} {noun}{(count > 1 ? "s" : "")}";

    private static string? Join(params string?[] parts) =>
        string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : null;

    /// <summary>Le jeu écrit beaucoup de ses noms en capitales : « A LETHAL OBSESSION » devient « A Lethal Obsession ».</summary>
    private static string? TitleCase(string? text)
    {
        if (text is null || text.Any(char.IsLower)) return text;
        return Word().Replace(text, match =>
        {
            var word = match.Value.ToLowerInvariant();
            var startsSentence = match.Index == 0 || text[..match.Index].TrimEnd() is [.., '.' or '!' or '?' or ':'];
            return LinkWords.Contains(word) && !startsSentence ? word : CultureInfo.InvariantCulture.TextInfo.ToTitleCase(word);
        });
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex Word();

    private static string? Clip(string? text) =>
        text is null || text.Length <= DiscordTextLimit ? text : text[..(DiscordTextLimit - 1)] + "…";
}
