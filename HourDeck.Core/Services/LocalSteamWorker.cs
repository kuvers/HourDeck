// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace HourDeck;

public enum LocalLibrarySource
{
    OwnedProfile,
    PrivateProfileFallback,
    OfflineFallback,
    NotSignedIn
}

public sealed record LocalLibraryResult(uint ActiveUserId, List<GameEntry> Games, LocalLibrarySource Source);

public interface IStubProcess : IDisposable
{
    bool HasExited { get; }
    event EventHandler? Exited;
    void SignalStop();
    bool WaitForExit(int milliseconds);
    void Kill();
}

public interface ILocalSteamEnvironment
{
    (string? SteamPath, uint ActiveUserId) GetLocalSteamInfo();
    string? FindSteamApiDllDir();
    string? ExecutablePath { get; }
    int CurrentProcessId { get; }
    IStubProcess? StartStubProcess(uint appId, int parentPid, string dllDir, string exePath);
}

public sealed partial class LocalSteamWorker : IDisposable
{
    private sealed class StubHandle(IStubProcess process)
    {
        public IStubProcess Process { get; } = process;
        public EventHandler? ExitedHandler { get; set; }
    }

    private sealed class DefaultStubProcess(Process proc, EventWaitHandle? stopEvent) : IStubProcess
    {
        private int _disposed;

        public bool HasExited
        {
            get
            {
                try { return proc.HasExited; }
                catch { return true; }
            }
        }

        public event EventHandler? Exited
        {
            add => proc.Exited += value;
            remove => proc.Exited -= value;
        }

        public void SignalStop()
        {
            try { stopEvent?.Set(); } catch { /* ignore */ }
        }

        public bool WaitForExit(int milliseconds)
        {
            try { return proc.HasExited || proc.WaitForExit(milliseconds); }
            catch { return true; }
        }

        public void Kill()
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill();
            }
            catch { /* ignore */ }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { proc.Dispose(); } catch { /* ignore */ }
            try { stopEvent?.Dispose(); } catch { /* ignore */ }
        }
    }

    private sealed class DefaultLocalSteamEnvironment : ILocalSteamEnvironment
    {
        public (string? SteamPath, uint ActiveUserId) GetLocalSteamInfo() => LocalSteamWorker.GetLocalSteamInfo();
        public string? FindSteamApiDllDir() => LocalSteamWorker.FindSteamApiDllDir();
        public string? ExecutablePath => Environment.ProcessPath;
        public int CurrentProcessId => Environment.ProcessId;

        public IStubProcess? StartStubProcess(uint appId, int parentPid, string dllDir, string exePath)
        {
            var evName = GetStubEventName(parentPid, appId);
            var stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, evName);
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = $"--stub {appId} {parentPid}",
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                psi.Environment["HOURDECK_DLL_DIR"] = dllDir;
                var proc = Process.Start(psi);
                if (proc is null)
                {
                    stopEvent.Dispose();
                    return null;
                }
                proc.EnableRaisingEvents = true;
                return new DefaultStubProcess(proc, stopEvent);
            }
            catch
            {
                stopEvent.Dispose();
                return null;
            }
        }
    }

    private readonly ILocalSteamEnvironment _env;
    private readonly List<StubHandle> _stubs = [];
    private readonly object _stubsSync = new();
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private long _runGeneration;
    private int _disposedFlag;

    private bool IsDisposed => Volatile.Read(ref _disposedFlag) != 0;

    public LocalSteamWorker(ILocalSteamEnvironment? env = null)
    {
        _env = env ?? new DefaultLocalSteamEnvironment();
    }

    public bool IsRunning
    {
        get
        {
            lock (_stubsSync)
            {
                return _stubs.Count > 0;
            }
        }
    }

    public int ActiveStubCount
    {
        get
        {
            lock (_stubsSync)
            {
                return _stubs.Count;
            }
        }
    }

    public event Action<WorkerState, string>? StateChanged;

    public static string GetStubEventName(int parentPid, uint appId) =>
        $"Local\\HourDeck_Stub_{parentPid}_{appId}";

    public static string? FindSteamApiDllDir()
    {
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "steam_api64.dll")))
            return AppContext.BaseDirectory;

        var (steamPath, _) = GetLocalSteamInfo();
        if (string.IsNullOrEmpty(steamPath)) return null;

        foreach (var lib in GetSteamLibraryFolders(steamPath))
        {
            var common = Path.Combine(lib, "steamapps", "common");
            if (!Directory.Exists(common)) continue;
            try
            {
                foreach (var gameDir in Directory.EnumerateDirectories(common))
                {
                    var direct = Path.Combine(gameDir, "steam_api64.dll");
                    if (File.Exists(direct)) return gameDir;
                }
            }
            catch { /* ignore inaccessible folder */ }
        }
        return null;
    }

    public static (string? SteamPath, uint ActiveUserId) GetLocalSteamInfo()
    {
        try
        {
            using var steamKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var path = steamKey?.GetValue("SteamPath") as string;

            using var activeKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam\ActiveProcess");
            var rawUser = activeKey?.GetValue("ActiveUser");
            uint activeUser = rawUser is int i ? unchecked((uint)i) : 0;

            return (path, activeUser);
        }
        catch
        {
            return (null, 0);
        }
    }

    public static GameEntry? ParseAppManifest(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return null;

        var idMatch = AppIdRegex().Match(content);
        var nameMatch = NameRegex().Match(content);
        if (idMatch.Success && nameMatch.Success &&
            uint.TryParse(idMatch.Groups[1].Value, out uint appId) && appId > 0)
        {
            return new GameEntry { AppId = appId, Name = nameMatch.Groups[1].Value };
        }
        return null;
    }

    public static IReadOnlyList<string> ParseLibraryFolders(string vdfContent)
    {
        var paths = new List<string>();
        if (string.IsNullOrWhiteSpace(vdfContent))
            return paths;

        foreach (Match m in PathRegex().Matches(vdfContent))
        {
            var p = m.Groups[1].Value.Replace("\\\\", "\\");
            if (!string.IsNullOrWhiteSpace(p))
                paths.Add(p);
        }
        return paths;
    }

    public static List<GameEntry> ParseSteamCommunityGamesXml(string xml)
    {
        var list = new List<GameEntry>();
        if (string.IsNullOrWhiteSpace(xml))
            return list;

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };
        using var sr = new StringReader(xml);
        using var reader = XmlReader.Create(sr, settings);
        var doc = XDocument.Load(reader);

        foreach (var game in doc.Descendants("game"))
        {
            var idStr = game.Element("appID")?.Value;
            var name = game.Element("name")?.Value;
            if (uint.TryParse(idStr, out uint appId) && appId > 0 && !string.IsNullOrWhiteSpace(name))
            {
                list.Add(new GameEntry { AppId = appId, Name = name });
            }
        }
        return list;
    }

    public static bool IsPrivateProfileXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return false;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var sr = new StringReader(xml);
            using var reader = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(reader);
            return doc.Root?.Element("error") is not null;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<List<GameEntry>> FetchLocalLibraryAsync()
    {
        var detailed = await FetchLocalLibraryDetailedAsync().ConfigureAwait(false);
        return detailed.Games;
    }

    public static async Task<LocalLibraryResult> FetchLocalLibraryDetailedAsync()
    {
        var (_, activeUser) = GetLocalSteamInfo();

        if (activeUser == 0)
            return new LocalLibraryResult(0, [], LocalLibrarySource.NotSignedIn);

        ulong steamId64 = 76561197960265728UL + activeUser;
        try
        {
            var xml = await Http.GetStringAsync($"https://steamcommunity.com/profiles/{steamId64}/games/?tab=all&xml=1").ConfigureAwait(false);
            if (IsPrivateProfileXml(xml))
                return new LocalLibraryResult(activeUser, [], LocalLibrarySource.PrivateProfileFallback);

            var owned = ParseSteamCommunityGamesXml(xml)
                .GroupBy(g => g.AppId)
                .Select(g => g.First())
                .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new LocalLibraryResult(activeUser, owned, LocalLibrarySource.OwnedProfile);
        }
        catch
        {
            return new LocalLibraryResult(activeUser, [], LocalLibrarySource.OfflineFallback);
        }
    }

    private static IEnumerable<string> GetSteamLibraryFolders(string steamPath)
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
        var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdfPath))
        {
            try
            {
                foreach (var p in ParseLibraryFolders(File.ReadAllText(vdfPath)))
                {
                    if (Directory.Exists(p))
                        folders.Add(p);
                }
            }
            catch { /* ignore */ }
        }
        return folders;
    }

    public void Start(IEnumerable<GameEntry> games) => _ = StartSafeAsync(games);

    private async Task StartSafeAsync(IEnumerable<GameEntry> games)
    {
        try
        {
            await StartAsync(games).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* disposed */ }
        catch (Exception ex)
        {
            CrashLogger.Log("LocalSteamWorker.Start", ex);
            if (!IsDisposed)
                StateChanged?.Invoke(WorkerState.Idle, string.Empty);
        }
    }

    public async Task StartAsync(IEnumerable<GameEntry> games)
    {
        if (IsDisposed) return;
        var gameList = games.Take(ReconnectPolicy.MaxTotalSlots).ToList();

        bool lockAcquired = false;
        try
        {
            await _lifecycleLock.WaitAsync(_disposeCts.Token).ConfigureAwait(false);
            lockAcquired = true;

            if (IsDisposed) return;
            await StopInternalAsync(notifyIdle: false).ConfigureAwait(false);
            if (IsDisposed) return;

            var (_, activeUser) = _env.GetLocalSteamInfo();
            if (activeUser == 0)
            {
                StateChanged?.Invoke(WorkerState.AuthNeeded, Lang.T("local_err_nosteam"));
                return;
            }

            if (gameList.Count == 0)
            {
                StateChanged?.Invoke(WorkerState.Idle, Lang.T("local_no_games"));
                return;
            }

            var dllDir = _env.FindSteamApiDllDir();
            if (string.IsNullOrEmpty(dllDir))
            {
                StateChanged?.Invoke(WorkerState.AuthNeeded, Lang.T("local_err_nodll"));
                return;
            }

            var exePath = _env.ExecutablePath;
            if (string.IsNullOrEmpty(exePath)) return;

            var gen = Interlocked.Increment(ref _runGeneration);
            int myPid = _env.CurrentProcessId;

            foreach (var game in gameList)
            {
                if (IsDisposed || gen != Volatile.Read(ref _runGeneration))
                    break;

                try
                {
                    var proc = _env.StartStubProcess(game.AppId, myPid, dllDir, exePath);
                    if (proc is null) continue;

                    var handle = new StubHandle(proc);
                    EventHandler onExited = (_, _) => OnStubExited(handle, gen);
                    handle.ExitedHandler = onExited;
                    proc.Exited += onExited;

                    bool discard = false;
                    lock (_stubsSync)
                    {
                        if (IsDisposed || gen != Volatile.Read(ref _runGeneration) || proc.HasExited)
                        {
                            discard = true;
                        }
                        else
                        {
                            _stubs.Add(handle);
                        }
                    }

                    if (discard)
                    {
                        try { proc.Exited -= onExited; } catch { /* ignore */ }
                        proc.SignalStop();
                        if (!proc.HasExited) proc.Kill();
                        proc.Dispose();
                    }
                }
                catch { /* ignore individual stub failure */ }
            }

            if (IsDisposed || gen != Volatile.Read(ref _runGeneration))
                return;

            int count = ActiveStubCount;
            if (count > 0)
                StateChanged?.Invoke(WorkerState.Running, string.Format(Lang.T("local_running"), count));
            else
                StateChanged?.Invoke(WorkerState.Idle, Lang.T("local_no_games"));
        }
        catch (OperationCanceledException) { /* disposed while waiting */ }
        catch (ObjectDisposedException) { /* disposed */ }
        finally
        {
            if (lockAcquired)
            {
                try { _lifecycleLock.Release(); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private void OnStubExited(StubHandle handle, long gen)
    {
        bool removed;
        int remaining;
        lock (_stubsSync)
        {
            removed = _stubs.Remove(handle);
            remaining = _stubs.Count;
        }

        if (!removed) return;

        if (handle.ExitedHandler is not null)
        {
            try { handle.Process.Exited -= handle.ExitedHandler; } catch { /* ignore */ }
        }
        handle.Process.Dispose();

        if (IsDisposed) return;

        if (remaining == 0)
        {
            if (Interlocked.CompareExchange(ref _runGeneration, gen + 1, gen) == gen)
                StateChanged?.Invoke(WorkerState.AuthNeeded, Lang.T("log_stub_exited"));
        }
        else if (gen == Volatile.Read(ref _runGeneration))
        {
            StateChanged?.Invoke(WorkerState.Running, string.Format(Lang.T("local_running"), remaining));
        }
    }

    public async Task StopAsync()
    {
        if (IsDisposed) return;
        bool lockAcquired = false;
        try
        {
            await _lifecycleLock.WaitAsync(_disposeCts.Token).ConfigureAwait(false);
            lockAcquired = true;
            if (IsDisposed) return;
            await StopInternalAsync(notifyIdle: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* disposed while waiting */ }
        catch (ObjectDisposedException) { /* disposed */ }
        finally
        {
            if (lockAcquired)
            {
                try { _lifecycleLock.Release(); }
                catch (ObjectDisposedException) { }
            }
        }
    }

    private async Task StopInternalAsync(bool notifyIdle)
    {
        Interlocked.Increment(ref _runGeneration);

        List<StubHandle> snapshot;
        lock (_stubsSync)
        {
            if (_stubs.Count == 0)
            {
                if (notifyIdle && !IsDisposed)
                    StateChanged?.Invoke(WorkerState.Idle, string.Empty);
                return;
            }
            snapshot = _stubs.ToList();
            _stubs.Clear();
        }

        foreach (var handle in snapshot)
        {
            if (handle.ExitedHandler is not null)
            {
                try { handle.Process.Exited -= handle.ExitedHandler; } catch { /* ignore */ }
            }
            handle.Process.SignalStop();
        }

        await Task.Run(() =>
        {
            foreach (var handle in snapshot)
            {
                try
                {
                    if (!handle.Process.HasExited && !handle.Process.WaitForExit(1500))
                        handle.Process.Kill();
                }
                catch { /* ignore */ }
                finally
                {
                    handle.Process.Dispose();
                }
            }
        }).ConfigureAwait(false);

        if (notifyIdle && !IsDisposed)
            StateChanged?.Invoke(WorkerState.Idle, string.Empty);
    }

    public void Stop()
    {
        Interlocked.Increment(ref _runGeneration);

        List<StubHandle> snapshot;
        lock (_stubsSync)
        {
            snapshot = _stubs.ToList();
            _stubs.Clear();
        }

        foreach (var handle in snapshot)
        {
            if (handle.ExitedHandler is not null)
            {
                try { handle.Process.Exited -= handle.ExitedHandler; } catch { /* ignore */ }
            }
            handle.Process.SignalStop();
        }

        foreach (var handle in snapshot)
        {
            try
            {
                if (!handle.Process.HasExited && !handle.Process.WaitForExit(1500))
                    handle.Process.Kill();
            }
            catch { /* ignore */ }
            finally
            {
                handle.Process.Dispose();
            }
        }

        if (!IsDisposed)
            StateChanged?.Invoke(WorkerState.Idle, string.Empty);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposedFlag, 1) != 0)
            return;

        try { _disposeCts.Cancel(); } catch { /* ignore */ }
        Stop();
        try { _disposeCts.Dispose(); } catch { /* ignore */ }
    }

    [GeneratedRegex("\"appid\"\\s+\"(\\d+)\"")]
    private static partial Regex AppIdRegex();

    [GeneratedRegex("\"name\"\\s+\"([^\"]+)\"")]
    private static partial Regex NameRegex();

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex PathRegex();
}
