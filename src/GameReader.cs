namespace RonPresence;

/// <summary>Traduit la mémoire de Ready or Not en <see cref="GameSnapshot"/>.</summary>
internal sealed class GameReader
{
    private const int CoopSquadSize = 5;

    private readonly UnrealRuntime _unreal;
    private readonly nint _engine, _difficulties;

    private readonly byte _suspect, _civilian;
    private readonly byte _downed, _incapacitated, _dead;
    private readonly byte _playing, _roundEnded, _matchEnded, _leaving;
    private readonly byte _solo, _public, _friends;
    private readonly byte _objectiveDone, _objectiveInProgress;

    // Fiche de la mission en cours : la retrouver demande un parcours complet des objets, fait une fois par carte.
    private nint _missionWorld, _missionInfo;
    private int _missionInfoAttempts;
    private DateTime _nextMissionInfoAttempt;

    // Sort des suspects et des civils, retenu par nom : le jeu en retire certains en pleine mission et ne réutilise pas leur nom.
    private enum Fate { Arrested, Neutralized, Rescued }
    private readonly Dictionary<string, Fate> _fates = [];

    // Bilan de fin, figé dès que le jeu a compté les derniers points.
    private static readonly TimeSpan ResultSettling = TimeSpan.FromSeconds(3);
    private (nint World, byte Match) _stage;
    private DateTime _stageSince;
    private MissionResult? _result;

    public GameReader(GameMemory memory)
    {
        _unreal = new UnrealRuntime(memory, "GameEngine", "DifficultySubsystem");
        _engine = _unreal.Singleton("GameEngine");
        _difficulties = _unreal.Singleton("DifficultySubsystem");
        if (_unreal.Pointer(_engine, "Engine.GameViewport") == 0) throw new InvalidOperationException("Le moteur du jeu n'est pas encore prêt.");

        _suspect = _unreal.EnumValue("ETeamType", "TT_SUSPECT", 3);
        _civilian = _unreal.EnumValue("ETeamType", "TT_CIVILIAN", 4);
        _downed = _unreal.EnumValue("EPlayerHealthStatus", "HS_Downed", 2);
        _incapacitated = _unreal.EnumValue("EPlayerHealthStatus", "HS_Incapacitated", 3);
        _dead = _unreal.EnumValue("EPlayerHealthStatus", "HS_Dead", 4);
        _playing = _unreal.EnumValue("EMatchState", "MS_Playing", 2);
        _roundEnded = _unreal.EnumValue("EMatchState", "MS_RoundEnded", 3);
        _matchEnded = _unreal.EnumValue("EMatchState", "MS_MatchEnded", 4);
        _leaving = _unreal.EnumValue("EMatchState", "MS_GoingToNextLevel", 5);
        _solo = _unreal.EnumValue("ESessionType", "ST_SinglePlayer", 1);
        _public = _unreal.EnumValue("ESessionType", "ST_Public", 2);
        _friends = _unreal.EnumValue("ESessionType", "ST_Friends", 3);
        _objectiveInProgress = _unreal.EnumValue("EObjectiveStatus", "Objective_InProgress", 0);
        _objectiveDone = _unreal.EnumValue("EObjectiveStatus", "Objective_Complete", 1);
    }

    public GameSnapshot Read()
    {
        var viewport = _unreal.Pointer(_engine, "Engine.GameViewport");
        var world = _unreal.Pointer(viewport, "GameViewportClient.World");
        var state = _unreal.Pointer(world, "World.GameState");
        var worldName = world == 0 ? "" : _unreal.NameOf(world);

        if (worldName.Contains("Menu", StringComparison.OrdinalIgnoreCase)) return Leave(GamePhase.MainMenu);
        if (worldName == "TransitionMap" || !_unreal.IsA(state, "ReadyOrNotGameState")) return Leave(GamePhase.Loading);

        var instance = _unreal.Pointer(viewport, "GameViewportClient.GameInstance");
        var gameMode = _unreal.Pointer(world, "World.AuthorityGameMode"); // absent quand un autre joueur héberge
        var snapshot = ReadSession(instance, state, gameMode);

        if (_unreal.IsA(state, "LobbyGS"))
            return ReadCommander(snapshot, _unreal.Pointer(gameMode, "LobbyGM.CommanderProfile")) with { Phase = GamePhase.Headquarters };
        if (_unreal.IsA(state, "TrainingGS") || _unreal.IsA(state, "TutorialGS")) return snapshot with { Phase = GamePhase.Training };

        var match = _unreal.Value<byte>(state, "ReadyOrNotGameState.MatchState");
        if (_stage != (world, match))
        {
            (_stage, _stageSince, _result) = ((world, match), DateTime.UtcNow, null);
            _fates.Clear();
        }
        if (match == _leaving) return Leave(GamePhase.Loading);

        var phase = match == _playing ? GamePhase.Mission
            : match == _roundEnded || match == _matchEnded ? GamePhase.MissionEnded
            : _unreal.Flag(state, "ReadyOrNotGameState.bHasHostFinishedLoading") ? GamePhase.Briefing
            : GamePhase.Loading;

        snapshot = ReadMission(snapshot, world, state, gameMode, worldName) with { Phase = phase };
        return phase switch
        {
            GamePhase.Mission => ReadProgress(snapshot, world, state, instance, hosting: gameMode != 0),
            GamePhase.MissionEnded => snapshot with { Elapsed = ReadElapsed(state), Result = ReadFinalResult(state) },
            _ => snapshot,
        };
    }

    private GameSnapshot Leave(GamePhase phase)
    {
        _missionWorld = 0;
        return new GameSnapshot(phase);
    }

    private GameSnapshot ReadSession(nint instance, nint state, nint gameMode)
    {
        var type = _unreal.Value<byte>(instance, "ReadyOrNotGameInstance.SessionType");
        var players = _unreal.Pointers(state, "GameStateBase.PlayerArray").Length;
        var allowed = _unreal.Value<int>(gameMode, "ReadyOrNotGameMode.MaxPlayersAllowed");
        return new GameSnapshot(GamePhase.Loading)
        {
            Session = type == _solo ? SessionKind.Solo : type == _public ? SessionKind.Public : type == _friends ? SessionKind.Friends : SessionKind.None,
            Players = players,
            MaxPlayers = Math.Max(players, allowed is > 0 and <= 64 ? allowed : CoopSquadSize),
        };
    }

    private GameSnapshot ReadCommander(GameSnapshot snapshot, nint profile) => profile == 0 ? snapshot : snapshot with
    {
        Commander = true,
        Ironman = _unreal.Flag(profile, "CommanderProfile.bIronmanMode"),
        CompletedMissions = _unreal.Elements(profile, "CommanderProfile.CompletedLevels").Length,
    };

    // ---- Mission ----

    private GameSnapshot ReadMission(GameSnapshot snapshot, nint world, nint state, nint gameMode, string worldName)
    {
        if (_unreal.IsA(state, "CommanderGS"))
            snapshot = ReadCommander(snapshot, _unreal.Pointer(gameMode, "CommanderGM.CommanderProfile")) with { Commander = true };

        var level = _unreal.Address(MissionInfo(world), "MissionInformationSubsystem.CachedLevelData");
        return snapshot with
        {
            Mission = _unreal.Text(level, "LevelDataLookupTable.FriendlyLevelName") ?? ReadableMapName(worldName),
            Location = _unreal.Text(level, "LevelDataLookupTable.LevelNickname"),
            Mode = _unreal.Text(state, "ReadyOrNotGameState.ModeName"),
            Difficulty = gameMode == 0 ? null : ReadDifficulty(), // chez un invité, ce réglage est le sien, pas celui de la partie
        };
    }

    private nint MissionInfo(nint world)
    {
        if (world != _missionWorld) (_missionWorld, _missionInfo, _missionInfoAttempts, _nextMissionInfoAttempt) = (world, 0, 0, default);
        if (_missionInfo != 0 || _missionInfoAttempts >= 5 || DateTime.UtcNow < _nextMissionInfoAttempt) return _missionInfo;
        _missionInfoAttempts++;
        _nextMissionInfoAttempt = DateTime.UtcNow.AddSeconds(5);
        var type = _unreal.FindClass("MissionInformationSubsystem");
        return type == 0 ? 0 : _missionInfo = _unreal.Objects().FirstOrDefault(o => o.Class == type && o.Outer == world).Address;
    }

    private string? ReadDifficulty()
    {
        var tag = _unreal.Value<ulong>(_difficulties, "DifficultySubsystem.CurrentDifficulty");
        return _unreal.Text(_unreal.MapValue(_difficulties, "DifficultySubsystem.DifficultyDataMap", tag), "DifficultyData.DifficultyName");
    }

    /// <summary>« RoN_Gas_BarricadedSuspects_Core » devient « Gas » : dépannage pour une carte sans fiche.</summary>
    private static string? ReadableMapName(string worldName)
    {
        var parts = worldName.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.Equals("RoN", StringComparison.OrdinalIgnoreCase) && !p.Equals("Core", StringComparison.OrdinalIgnoreCase)
                && !p.Equals("BarricadedSuspects", StringComparison.OrdinalIgnoreCase) && !p.Equals("ActiveShooter", StringComparison.OrdinalIgnoreCase));
        return string.Join(' ', parts) is { Length: > 0 } name ? name : null;
    }

    private GameSnapshot ReadProgress(GameSnapshot snapshot, nint world, nint state, nint instance, bool hosting)
    {
        // Chez un invité, un personnage lointain disparaît puis revient sous un autre nom : le retenir le compterait deux fois.
        if (!hosting) _fates.Clear();
        foreach (var character in _unreal.Pointers(state, "ReadyOrNotGameState.AllReadyOrNotCharacters")) RecordFate(character);

        var squad = _unreal.Pointers(state, "ReadyOrNotGameState.AllSWATCharacters");
        var objectives = _unreal.Pointers(state, "ReadyOrNotGameState.MissionObjectives")
            .Where(o => !_unreal.Flag(o, "Objective.bHiddenObjective"))
            .Select(o => (Address: o, Status: _unreal.Value<byte>(o, "Objective.ObjectiveStatus")))
            .ToList();
        var current = objectives.FirstOrDefault(o => o.Status == _objectiveInProgress).Address;

        var controller = _unreal.Pointer(_unreal.Pointers(instance, "GameInstance.LocalPlayers").FirstOrDefault(), "Player.PlayerController");
        var pawn = _unreal.Pointer(controller, "Controller.Pawn");
        var inPerson = _unreal.IsA(pawn, "ReadyOrNotCharacter");
        var health = inPerson ? _unreal.Pointer(pawn, "ReadyOrNotCharacter.CharacterHealth") : 0;
        var maxHealth = _unreal.Value<float>(health, "ResourceComponent.MaxResource");
        var weapon = inPerson ? _unreal.Pointer(_unreal.Pointer(pawn, "ReadyOrNotCharacter.InventoryComp"), "InventoryComponent.LastEquippedWeapon") : 0;
        var settings = _unreal.Pointer(_unreal.Pointer(world, "World.PersistentLevel"), "Level.WorldSettings");

        return snapshot with
        {
            Paused = _unreal.Pointer(settings, "WorldSettings.PauserPlayerState") != 0,
            Elapsed = ReadElapsed(state),
            SuspectsArrested = CountFates(Fate.Arrested),
            SuspectsNeutralized = CountFates(Fate.Neutralized),
            CiviliansRescued = CountFates(Fate.Rescued),
            ObjectivesTotal = objectives.Count,
            ObjectivesDone = objectives.Count(o => o.Status == _objectiveDone),
            CurrentObjective = _unreal.Text(current, "Objective.ObjectiveName"),
            SquadTotal = squad.Length,
            SquadAlive = squad.Count(o => !IsOut(o)),
            PlayerDown = !inPerson || IsOut(pawn),
            HealthPercent = maxHealth > 0 ? (int)Math.Clamp(MathF.Ceiling(100 * _unreal.Value<float>(health, "ResourceComponent.Resource") / maxHealth), 0, 100) : null,
            Weapon = _unreal.Text(weapon, "BaseItem.ItemName"),
        };
    }

    /// <summary>Un suspect neutralisé puis menotté compte comme arrêté ; mort une fois menotté, il le reste.</summary>
    private void RecordFate(nint character)
    {
        var team = _unreal.Value<byte>(character, "ReadyOrNotCharacter.DefaultTeam");
        var cuffed = _unreal.Flag(character, "ReadyOrNotCharacter.bArrestComplete");
        Fate? fate = team == _civilian && cuffed ? Fate.Rescued
            : team != _suspect ? null
            : cuffed ? Fate.Arrested
            : IsNeutralized(character) ? Fate.Neutralized
            : null;

        // Vérifié après coup : un personnage retiré pendant sa lecture aurait donné n'importe quoi.
        if (fate is not { } known || !_unreal.IsA(character, "ReadyOrNotCharacter")) return;
        var name = _unreal.NameOf(character);
        if (known == Fate.Neutralized) _fates.TryAdd(name, known);
        else _fates[name] = known;
    }

    private int CountFates(Fate fate) => _fates.Values.Count(f => f == fate);

    private byte HealthStatus(nint character) =>
        _unreal.Value<byte>(_unreal.Pointer(character, "ReadyOrNotCharacter.CharacterHealth"), "CharacterHealthComponent.HealthStatus");

    /// <summary>Un suspect seulement à terre peut se relever : il ne compte pas encore.</summary>
    private bool IsNeutralized(nint character) => HealthStatus(character) is var status && (status == _incapacitated || status == _dead);

    /// <summary>Un policier à terre peut être relevé, mais il est hors combat en attendant.</summary>
    private bool IsOut(nint character) => IsNeutralized(character) || HealthStatus(character) == _downed;

    private TimeSpan ReadElapsed(nint state) =>
        TimeSpan.FromSeconds(Math.Clamp(_unreal.Value<float>(state, "ReadyOrNotGameState.RoundTimeElapsed"), 0f, 86400f));

    /// <summary>
    /// La partie continue derrière l'écran de fin : un suspect qui apparaît encore ferait varier le score,
    /// alors que celui affiché par le jeu ne bouge plus.
    /// </summary>
    private MissionResult? ReadFinalResult(nint state)
    {
        if (_result is null || DateTime.UtcNow - _stageSince < ResultSettling) _result = ReadResult(state);
        return _result;
    }

    /// <summary>Même calcul que l'écran de fin du jeu : bonus obtenus et visibles, moins les pénalités.</summary>
    private MissionResult? ReadResult(nint state)
    {
        var scoring = _unreal.Pointer(state, "ReadyOrNotGameState.ScoringManager");
        if (scoring == 0) return null;

        var score = _unreal.Value<int>(scoring, "ScoringManager.OverrideScoreTotal");
        if (score < 0)
        {
            score = -_unreal.Elements(scoring, "ScoringManager.PenaltyScoreGroups").Sum(p => _unreal.Value<int>(p, "ScorePenaltyData.Score"));
            foreach (var group in _unreal.Elements(scoring, "ScoringManager.ObjectiveScoreGroups"))
                foreach (var line in _unreal.Elements(group, "ScoreGroup.Scores"))
                    if (!_unreal.Flag(line, "ScoreData.bHiddenScore"))
                        foreach (var bonus in _unreal.Elements(line, "ScoreData.Bonuses"))
                            if (_unreal.Flag(bonus, "ScoreBonus.bEnabled") && _unreal.Flag(bonus, "ScoreBonus.bGiven"))
                                score += _unreal.Value<int>(bonus, "ScoreBonus.Score");
        }

        return new MissionResult(
            Cleared: _unreal.Flag(scoring, "ScoringManager.bCachedHasClearedMission"),
            ObjectivesCleared: _unreal.Flag(scoring, "ScoringManager.bCachedSoftClearedMission"),
            Failed: _unreal.Flag(scoring, "ScoringManager.bCachedMissionFailed") || _unreal.Flag(state, "CoopGS.bAllPlayerCharactesDead"),
            Score: score,
            MaxScore: _unreal.Value<int>(scoring, "ScoringManager.TotalScorePool"));
    }
}
