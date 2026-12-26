// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

namespace HourDeck;

public enum WorkerState
{
    Idle,
    Connecting,
    Running,
    Reconnecting,
    AuthNeeded,
    ReplacedElsewhere
}

public enum PersonaMode
{
    Invisible = 0,
    Online = 1,
    Away = 2,
    Busy = 3
}

public sealed class GameEntry
{
    public uint AppId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int PlaytimeMinutes { get; set; }
    public double TargetHours { get; set; }
}

public sealed class AccountConfig
{
    public string Username { get; set; } = string.Empty;
    public string EncryptedRefreshToken { get; set; } = string.Empty;

    // Legacy bool kept for backwards compatibility with existing config.json
    public bool Invisible
    {
        get => Persona == PersonaMode.Invisible;
        set
        {
            if (Persona == PersonaMode.Invisible && !value)
                Persona = PersonaMode.Online;
            else if (value)
                Persona = PersonaMode.Invisible;
        }
    }

    public PersonaMode Persona { get; set; } = PersonaMode.Invisible;
    public bool AutoPauseOnConflict { get; set; } = true;
    public bool WasRunning { get; set; }
    public int AutoStopMinutes { get; set; }
    public string CustomGameTitle { get; set; } = string.Empty;
    public List<GameEntry> Games { get; set; } = [];
    public List<GameEntry> Library { get; set; } = [];
}

public sealed class AppConfig
{
    public const int CurrentSchemaVersion = 1;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public string? Language { get; set; }
    public bool AutoResumeIdling { get; set; } = true;
    public bool PreventSleepWhileIdling { get; set; } = true;
    public bool StreamerMode { get; set; }
    public bool AutoInstallUpdates { get; set; }
    public bool LocalWasRunning { get; set; }
    public int LocalAutoStopMinutes { get; set; }
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public string? LastSelectedAccount { get; set; }
    public uint LocalLibrarySteamId { get; set; }
    public List<GameEntry> LocalGames { get; set; } = [];
    public List<GameEntry> LocalLibrary { get; set; } = [];
    public List<AccountConfig> Accounts { get; set; } = [];
}
