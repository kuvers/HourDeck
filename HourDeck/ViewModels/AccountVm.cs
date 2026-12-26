// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using System.Collections.ObjectModel;
using System.ComponentModel;

namespace HourDeck;

public sealed record FaqItem(string Question, string Answer);
public sealed record GameRowVm(uint AppId, string Name, bool IsSelected, string PlaytimeDisplay = "");

public enum AccountLogLevel
{
    Info,
    Warning,
    Error
}

public sealed record AccountLogEntry(string TimeText, AccountLogLevel Level, string Message)
{
    private static readonly System.Windows.Media.Brush BrushInfo = Freeze(59, 130, 246);
    private static readonly System.Windows.Media.Brush BrushWarn = Freeze(245, 158, 11);
    private static readonly System.Windows.Media.Brush BrushErr = Freeze(239, 68, 68);

    private static System.Windows.Media.Brush Freeze(byte r, byte g, byte b)
    {
        var br = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    public System.Windows.Media.Brush LevelBrush => Level switch
    {
        AccountLogLevel.Warning => BrushWarn,
        AccountLogLevel.Error => BrushErr,
        _ => BrushInfo
    };
}

public sealed class AccountVm : INotifyPropertyChanged
{
    private const int MaxLogEntries = 150;

    private static readonly System.Windows.Media.Brush BrushRunning = CreateFrozen(34, 197, 94);
    private static readonly System.Windows.Media.Brush BrushAmber = CreateFrozen(245, 158, 11);
    private static readonly System.Windows.Media.Brush BrushRed = CreateFrozen(239, 68, 68);
    private static readonly System.Windows.Media.Brush BrushGray = CreateFrozen(107, 114, 128);

    private static System.Windows.Media.Brush CreateFrozen(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public AccountConfig Config { get; }
    public bool IsLocal { get; }
    public int DisplayIndex { get; set; }
    public bool StreamerMode { get; set; }
    private WorkerState _state = WorkerState.Idle;
    private string _subText = string.Empty;
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? AutoStopAtUtc { get; set; }
    public LocalLibrarySource? LocalSource { get; set; }
    public ObservableCollection<AccountLogEntry> Logs { get; } = [];
    public string LastEventSummary { get; private set; } = string.Empty;

    public AccountVm(AccountConfig config, bool isLocal = false)
    {
        Config = config;
        IsLocal = isLocal;
        UpdateSubText();
    }

    public string Username => IsLocal ? "Local Steam" : Config.Username;

    public string DisplayName => IsLocal
        ? "Local Steam"
        : (StreamerMode ? $"Account #{DisplayIndex}" : Config.Username);

    public bool HasError => _state == WorkerState.AuthNeeded;

    public WorkerState State
    {
        get => _state;
        set
        {
            _state = value;
            UpdateSubText();
            OnChanged(nameof(State));
            OnChanged(nameof(StatusBrush));
            OnChanged(nameof(HasError));
        }
    }

    public string SubText
    {
        get => _subText;
        private set
        {
            _subText = value;
            OnChanged(nameof(SubText));
        }
    }

    public System.Windows.Media.Brush StatusBrush => _state switch
    {
        WorkerState.Running => BrushRunning,
        WorkerState.Connecting or WorkerState.Reconnecting => BrushAmber,
        WorkerState.AuthNeeded => BrushRed,
        _ => BrushGray
    };

    public void AddLog(AccountLogLevel level, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var time = DateTime.Now.ToString("HH:mm:ss");
        var entry = new AccountLogEntry(time, level, message);
        Logs.Insert(0, entry);
        while (Logs.Count > MaxLogEntries)
            Logs.RemoveAt(Logs.Count - 1);
        LastEventSummary = $"[{DateTime.Now:HH:mm}] {message}";
        OnChanged(nameof(LastEventSummary));
    }

    public void ClearLogs()
    {
        Logs.Clear();
        LastEventSummary = string.Empty;
        OnChanged(nameof(LastEventSummary));
    }

    public string GetBottomSummary()
    {
        if (string.IsNullOrEmpty(LastEventSummary))
            return $"{DisplayName} • {SubText}";
        return $"{DisplayName} • {SubText} • {LastEventSummary}";
    }

    public void RefreshDisplayName() => OnChanged(nameof(DisplayName));

    public void UpdateSubText()
    {
        SubText = _state switch
        {
            WorkerState.Connecting => Lang.T("status_connecting"),
            WorkerState.Running => FormatRunningText(),
            WorkerState.Reconnecting => Lang.T("status_reconnecting"),
            WorkerState.AuthNeeded => Lang.T("status_auth_needed"),
            WorkerState.ReplacedElsewhere => Lang.T("status_replaced"),
            _ => IsLocal ? Lang.T("local_sub") : Lang.T("status_idle")
        };
    }

    private string FormatRunningText()
    {
        var baseText = string.Format(Lang.T("status_running"), Config.Games.Count);
        if (StartedAtUtc is null) return baseText;
        var elapsed = DateTime.UtcNow - StartedAtUtc.Value;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var text = $"{baseText} • {(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
        if (AutoStopAtUtc is { } stopAt)
        {
            var rem = stopAt - DateTime.UtcNow;
            if (rem > TimeSpan.Zero)
                text += $" (−{(int)rem.TotalHours:D2}:{rem.Minutes:D2}:{rem.Seconds:D2})";
        }
        return text;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
