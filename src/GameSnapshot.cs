namespace RonPresence;

internal enum GamePhase { Unknown, Starting, MainMenu, Loading, Headquarters, Training, Briefing, Mission, MissionEnded }

internal enum SessionKind { None, Solo, Public, Friends }

/// <summary>Bilan de fin de mission, calculé comme dans le jeu.</summary>
/// <param name="Cleared">Tout est sécurisé, objectifs secondaires compris.</param>
/// <param name="ObjectivesCleared">Les objectifs principaux sont remplis, ce qui suffit à réussir la mission.</param>
internal sealed record MissionResult(bool Cleared, bool ObjectivesCleared, bool Failed, int Score, int MaxScore)
{
    public double Ratio => MaxScore > 0 ? Math.Clamp((double)Score / MaxScore, 0, 1) : 0;

    public string Grade => Ratio switch
    {
        <= 0 => "F",
        >= 1 => "S",
        >= 0.95 => "A+",
        >= 0.90 => "A",
        >= 0.80 => "B",
        >= 0.70 => "C",
        >= 0.60 => "D",
        >= 0.50 => "E",
        _ => Cleared ? "E" : "F",
    };
}

/// <summary>État de la partie à un instant donné. Une valeur absente vaut null ou zéro.</summary>
internal sealed record GameSnapshot(GamePhase Phase)
{
    public string? Mission { get; init; }
    public string? Location { get; init; }
    public string? Mode { get; init; }
    public string? Difficulty { get; init; }

    public SessionKind Session { get; init; }
    public int Players { get; init; }
    public int MaxPlayers { get; init; }

    public bool Commander { get; init; }
    public bool Ironman { get; init; }
    public int CompletedMissions { get; init; }

    public bool Paused { get; init; }
    public TimeSpan Elapsed { get; init; }

    public int SuspectsArrested { get; init; }
    public int SuspectsNeutralized { get; init; }
    public int CiviliansRescued { get; init; }

    public int ObjectivesDone { get; init; }
    public int ObjectivesTotal { get; init; }
    public string? CurrentObjective { get; init; }

    public int SquadAlive { get; init; }
    public int SquadTotal { get; init; }
    public bool PlayerDown { get; init; }
    public int? HealthPercent { get; init; }
    public string? Weapon { get; init; }

    public MissionResult? Result { get; init; }
}
