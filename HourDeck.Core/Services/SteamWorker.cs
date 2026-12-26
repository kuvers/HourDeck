// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using SteamKit2;
using SteamKit2.Authentication;
using SteamKit2.Internal;

namespace HourDeck;

public sealed class SteamWorker : IDisposable, IAsyncDisposable
{
    private readonly AccountConfig _account;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private SteamClient? _client;
    private CallbackManager? _callbacks;
    private SteamUser? _steamUser;
    private SteamFriends? _steamFriends;
    private SteamApps? _steamApps;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private int _reconnectAttempts;
    private long _runGeneration;
    private long _libraryFetchGeneration;
    private IReadOnlyCollection<SteamApps.LicenseListCallback.License>? _lastLicenses;
    private volatile bool _userStopped;
    private volatile bool _disposed;

    public WorkerState State { get; private set; } = WorkerState.Idle;
    public event Action<string, WorkerState, string>? StateChanged;
    public event Action<string, List<GameEntry>>? LibraryLoaded;

    public SteamWorker(AccountConfig account)
    {
        _account = account;
    }

    public void Start() => _ = StartSafeAsync();

    private async Task StartSafeAsync()
    {
        try
        {
            await StartAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException) { /* worker disposed */ }
        catch (Exception ex)
        {
            CrashLogger.Log("SteamWorker.Start", ex);
            SetState(WorkerState.Idle, "Start failed");
        }
    }

    public async Task StartAsync()
    {
        if (_disposed) return;

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;

            if (_loopTask is { IsCompleted: false })
            {
                if (!_userStopped)
                    return;

                try { await _loopTask.ConfigureAwait(false); }
                catch { /* ignore previous loop exit */ }
            }

            _cts?.Dispose();
            if (_disposed) return;

            var cts = new CancellationTokenSource();
            _cts = cts;
            _userStopped = false;
            _reconnectAttempts = 0;
            var gen = Interlocked.Increment(ref _runGeneration);
            if (_disposed)
            {
                _cts = null;
                cts.Dispose();
                return;
            }
            _loopTask = Task.Run(() => RunLoopAsync(cts.Token, gen));
        }
        finally
        {
            if (!_disposed)
            {
                try { _lifecycleLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public void Stop(WorkerState targetState = WorkerState.Idle)
    {
        _userStopped = true;
        Interlocked.Increment(ref _runGeneration);
        Interlocked.Increment(ref _libraryFetchGeneration);
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _client?.Disconnect(); } catch { /* ignore */ }
        SetState(targetState, string.Empty);
    }

    public async Task StopAsync(WorkerState targetState = WorkerState.Idle)
    {
        if (_disposed) return;

        try
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        try
        {
            Stop(targetState);
            if (_loopTask is not null)
            {
                try { await _loopTask.ConfigureAwait(false); } catch { /* ignore */ }
            }
        }
        finally
        {
            if (!_disposed)
            {
                try { _lifecycleLock.Release(); } catch (ObjectDisposedException) { }
            }
        }
    }

    public async Task<bool> RefreshLibraryAsync()
    {
        if (_disposed || State != WorkerState.Running || _lastLicenses is null)
            return false;

        var ct = _cts?.Token ?? CancellationToken.None;
        var runGen = Volatile.Read(ref _runGeneration);
        if (_lastLicenses.Count == 0)
            return await ExecuteLibraryFetchAsync(_ => Task.FromResult(new List<GameEntry>()), runGen, ct).ConfigureAwait(false);

        if (_steamApps is null)
            return false;

        return await FetchLibraryAsync(_steamApps, _lastLicenses, runGen, ct).ConfigureAwait(false);
    }

    public void UpdateGamesAndStatus()
    {
        var client = _client;
        if (client is null || !client.IsConnected || State != WorkerState.Running)
            return;

        SendPersona();
        SendGamesPlayed(client);
    }

    private async Task RunLoopAsync(CancellationToken ct, long gen)
    {
        while (!ct.IsCancellationRequested && !_userStopped)
        {
            var token = Storage.UnprotectToken(_account.EncryptedRefreshToken);
            if (string.IsNullOrEmpty(token))
            {
                SetState(WorkerState.AuthNeeded, "Invalid or missing refresh token");
                return;
            }

            if (gen != Volatile.Read(ref _runGeneration) || _userStopped) return;
            SetState(_reconnectAttempts == 0 ? WorkerState.Connecting : WorkerState.Reconnecting, string.Empty);

            _client = new SteamClient();
            _callbacks = new CallbackManager(_client);
            _steamUser = _client.GetHandler<SteamUser>();
            _steamFriends = _client.GetHandler<SteamFriends>();
            _steamApps = _client.GetHandler<SteamApps>();

            var disconnectedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sessionReplaced = false;
            var authFailed = false;

            _callbacks.Subscribe<SteamClient.ConnectedCallback>(_ =>
            {
                if (gen != Volatile.Read(ref _runGeneration) || _userStopped || ct.IsCancellationRequested)
                    return;

                _steamUser?.LogOn(new SteamUser.LogOnDetails
                {
                    Username = _account.Username,
                    AccessToken = token,
                    ShouldRememberPassword = true
                });
            });

            _callbacks.Subscribe<SteamClient.DisconnectedCallback>(cb =>
            {
                disconnectedTcs.TrySetResult(cb.UserInitiated);
            });

            _callbacks.Subscribe<SteamUser.LoggedOnCallback>(cb =>
            {
                if (gen != Volatile.Read(ref _runGeneration) || _userStopped) return;
                if (cb.Result == EResult.OK)
                {
                    _reconnectAttempts = 0;
                    SetState(WorkerState.Running, Lang.T("status_ready"));
                    SendPersona();
                    if (_client is not null)
                        SendGamesPlayed(_client);
                    return;
                }

                if (ReconnectPolicy.IsFatalAuthError(cb.Result))
                {
                    authFailed = true;
                    SetState(WorkerState.AuthNeeded, $"{Lang.T("status_auth_needed")} ({cb.Result})");
                    _client?.Disconnect();
                    return;
                }

                if (ReconnectPolicy.IsRateLimited(cb.Result))
                {
                    authFailed = true;
                    SetState(WorkerState.AuthNeeded, $"{Lang.T("status_auth_needed")} ({cb.Result})");
                    _client?.Disconnect();
                    return;
                }

                if (cb.Result == EResult.LogonSessionReplaced)
                {
                    sessionReplaced = true;
                }
            });

            _callbacks.Subscribe<SteamUser.LoggedOffCallback>(cb =>
            {
                if (gen != Volatile.Read(ref _runGeneration) || _userStopped)
                    return;

                if (cb.Result == EResult.LogonSessionReplaced)
                {
                    sessionReplaced = true;
                }
            });

            _callbacks.Subscribe<SteamApps.LicenseListCallback>(cb =>
            {
                HandleLicenseList(cb.LicenseList, gen, ct);
            });

            _client.Connect();

            while (!disconnectedTcs.Task.IsCompleted && !ct.IsCancellationRequested)
            {
                _callbacks.RunWaitCallbacks(TimeSpan.FromMilliseconds(200));
            }

            if (_userStopped || ct.IsCancellationRequested || authFailed)
                return;

            if (sessionReplaced && _account.AutoPauseOnConflict)
            {
                SetState(WorkerState.ReplacedElsewhere, Lang.T("status_replaced"));
                try
                {
                    // Initial grace period so Steam finishes handing off the session to the real game
                    await Task.Delay(TimeSpan.FromSeconds(30), ct).ConfigureAwait(false);
                    while (!_userStopped && !ct.IsCancellationRequested)
                    {
                        if (!IsLocalSteamGameRunning())
                        {
                            // Wait an extra 15s to confirm the game wasn't just restarted
                            await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                            if (!IsLocalSteamGameRunning())
                                break;
                        }
                        await Task.Delay(TimeSpan.FromSeconds(15), ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                if (_userStopped || ct.IsCancellationRequested)
                    return;

                _reconnectAttempts = 0;
                continue;
            }

            _reconnectAttempts++;
            var delaySec = ReconnectPolicy.GetBackoffSeconds(_reconnectAttempts);

            SetState(WorkerState.Reconnecting, $"{Lang.T("status_reconnecting")} ({delaySec}s)");
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(delaySec), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    internal void HandleLicenseList(
        IReadOnlyCollection<SteamApps.LicenseListCallback.License> licenses,
        long expectedRunGen,
        CancellationToken ct)
    {
        if (_disposed || _userStopped || ct.IsCancellationRequested ||
            expectedRunGen != Volatile.Read(ref _runGeneration))
        {
            return;
        }

        _lastLicenses = licenses;

        if (licenses.Count == 0)
        {
            _ = Task.Run(() => ExecuteLibraryFetchAsync(_ => Task.FromResult(new List<GameEntry>()), expectedRunGen, ct), ct);
            return;
        }

        if (_steamApps is not null)
        {
            SetState(State, Lang.T("status_loading_lib"));
            var steamApps = _steamApps;
            _ = Task.Run(() => FetchLibraryAsync(steamApps, licenses, expectedRunGen, ct), ct);
        }
    }

    public static bool IsSupportedAppType(string? appType) =>
        string.Equals(appType, "game", StringComparison.OrdinalIgnoreCase)
        || string.Equals(appType, "application", StringComparison.OrdinalIgnoreCase)
        || string.Equals(appType, "demo", StringComparison.OrdinalIgnoreCase)
        || string.Equals(appType, "beta", StringComparison.OrdinalIgnoreCase);

    internal async Task<bool> ExecuteLibraryFetchAsync(
        Func<CancellationToken, Task<List<GameEntry>>> fetchFunc,
        long expectedRunGen,
        CancellationToken ct)
    {
        var fetchGen = Interlocked.Increment(ref _libraryFetchGeneration);
        try
        {
            if (_disposed || ct.IsCancellationRequested || expectedRunGen != Volatile.Read(ref _runGeneration))
                return false;

            var rawGames = await fetchFunc(ct).ConfigureAwait(false);

            if (_disposed || ct.IsCancellationRequested || _userStopped ||
                expectedRunGen != Volatile.Read(ref _runGeneration) ||
                fetchGen != Volatile.Read(ref _libraryFetchGeneration))
            {
                return false;
            }

            var sorted = rawGames
                .Where(g => g.AppId > 0 && !string.IsNullOrWhiteSpace(g.Name))
                .GroupBy(g => g.AppId)
                .Select(g => g.First())
                .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            LibraryLoaded?.Invoke(_account.Username, sorted);

            if (State == WorkerState.Running && expectedRunGen == Volatile.Read(ref _runGeneration))
                SetState(WorkerState.Running, Lang.T("status_ready"));

            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            CrashLogger.Log("SteamWorker.FetchLibrary", ex);
            return false;
        }
    }

    private Task<bool> FetchLibraryAsync(
        SteamApps steamApps,
        IReadOnlyCollection<SteamApps.LicenseListCallback.License> licenses,
        long runGen,
        CancellationToken ct) =>
        ExecuteLibraryFetchAsync(async token =>
        {
            var appIds = new HashSet<uint>();
            foreach (var chunk in licenses.Chunk(250))
            {
                token.ThrowIfCancellationRequested();
                var pkgReqs = chunk.Select(l => new SteamApps.PICSRequest(l.PackageID, l.AccessToken));
                var pkgJob = await steamApps.PICSGetProductInfo([], pkgReqs).ToTask().WaitAsync(token).ConfigureAwait(false);
                if (pkgJob.Results is null) continue;

                foreach (var res in pkgJob.Results)
                {
                    foreach (var pkg in res.Packages.Values)
                    {
                        foreach (var child in pkg.KeyValues["appids"].Children)
                        {
                            uint id = child.AsUnsignedInteger();
                            if (id > 0) appIds.Add(id);
                        }
                    }
                }
            }

            var games = new List<GameEntry>();
            foreach (var chunk in appIds.Chunk(250))
            {
                token.ThrowIfCancellationRequested();
                var appReqs = chunk.Select(id => new SteamApps.PICSRequest(id));
                var appJob = await steamApps.PICSGetProductInfo(appReqs, []).ToTask().WaitAsync(token).ConfigureAwait(false);
                if (appJob.Results is null) continue;

                foreach (var res in appJob.Results)
                {
                    foreach (var app in res.Apps.Values)
                    {
                        var common = app.KeyValues["common"];
                        var type = common["type"].AsString();
                        var name = common["name"].AsString();
                        if (IsSupportedAppType(type) && !string.IsNullOrWhiteSpace(name))
                        {
                            games.Add(new GameEntry { AppId = app.ID, Name = name });
                        }
                    }
                }
            }
            return games;
        }, runGen, ct);

    private void SendPersona()
    {
        var state = _account.Persona switch
        {
            PersonaMode.Online => EPersonaState.Online,
            PersonaMode.Away => EPersonaState.Away,
            PersonaMode.Busy => EPersonaState.Busy,
            _ => EPersonaState.Invisible
        };
        _steamFriends?.SetPersonaState(state);
    }

    private void SendGamesPlayed(SteamClient client)
    {
        if (!client.IsConnected)
            return;

        var msg = new ClientMsgProtobuf<CMsgClientGamesPlayed>(EMsg.ClientGamesPlayed);
        int maxGames = ReconnectPolicy.GetMaxGameSlots(_account.CustomGameTitle);

        if (!string.IsNullOrWhiteSpace(_account.CustomGameTitle))
        {
            msg.Body.games_played.Add(new CMsgClientGamesPlayed.GamePlayed
            {
                game_id = 15190414816125648896UL,
                game_extra_info = _account.CustomGameTitle.Trim()
            });
        }

        foreach (var game in _account.Games.Take(maxGames))
        {
            msg.Body.games_played.Add(new CMsgClientGamesPlayed.GamePlayed
            {
                game_id = new GameID(game.AppId)
            });
        }
        client.Send(msg);
    }

    private void SetState(WorkerState state, string info)
    {
        State = state;
        StateChanged?.Invoke(_account.Username, state, info);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        StateChanged = null;
        LibraryLoaded = null;

        var task = _loopTask;
        var cts = _cts;
        if (task is { IsCompleted: false })
        {
            _ = task.ContinueWith(_ =>
            {
                try { cts?.Dispose(); } catch { }
                try { _lifecycleLock.Dispose(); } catch { }
            }, TaskScheduler.Default);
        }
        else
        {
            cts?.Dispose();
            _lifecycleLock.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        StateChanged = null;
        LibraryLoaded = null;

        if (_loopTask is not null)
        {
            try { await _loopTask.ConfigureAwait(false); } catch { /* ignore */ }
        }

        _cts?.Dispose();
        _lifecycleLock.Dispose();
    }

    // --- Interactive First-Time Authentication Helpers ---

    private static async Task<T> RunAuthSessionAsync<T>(Func<SteamClient, Task<T>> action, CancellationToken ct)
    {
        var client = new SteamClient();
        var callbacks = new CallbackManager(client);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        callbacks.Subscribe<SteamClient.ConnectedCallback>(_ => connected.TrySetResult());
        client.Connect();

        using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pumpTask = Task.Run(() =>
        {
            while (!pumpCts.IsCancellationRequested)
                callbacks.RunWaitCallbacks(TimeSpan.FromMilliseconds(100));
        }, pumpCts.Token);

        try
        {
            await connected.Task.WaitAsync(ct).ConfigureAwait(false);
            return await action(client).ConfigureAwait(false);
        }
        finally
        {
            pumpCts.Cancel();
            try { client.Disconnect(); } catch { /* ignore */ }
            try { await pumpTask.ConfigureAwait(false); } catch { /* ignore */ }
        }
    }

    public static Task<(string Username, string RefreshToken)> AuthenticateWithQrAsync(
        Action<string> onQrUrl,
        CancellationToken ct) =>
        RunAuthSessionAsync(async client =>
        {
            var session = await client.Authentication.BeginAuthSessionViaQRAsync(new AuthSessionDetails
            {
                DeviceFriendlyName = "HourDeck",
                IsPersistentSession = true
            });

            session.ChallengeURLChanged = () => onQrUrl(session.ChallengeURL);
            onQrUrl(session.ChallengeURL);

            var poll = await session.PollingWaitForResultAsync(ct).ConfigureAwait(false);
            return (poll.AccountName, poll.RefreshToken);
        }, ct);

    public static Task<(string Username, string RefreshToken)> AuthenticateWithCredentialsAsync(
        string username,
        string password,
        IAuthenticator authenticator,
        CancellationToken ct) =>
        RunAuthSessionAsync(async client =>
        {
            var session = await client.Authentication.BeginAuthSessionViaCredentialsAsync(new AuthSessionDetails
            {
                Username = username,
                Password = password,
                DeviceFriendlyName = "HourDeck",
                IsPersistentSession = true,
                Authenticator = authenticator
            });

            var poll = await session.PollingWaitForResultAsync(ct).ConfigureAwait(false);
            return (poll.AccountName, poll.RefreshToken);
        }, ct);

    private static bool IsLocalSteamGameRunning()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var val = key?.GetValue("RunningAppID");
            if (val is int i) return i > 0;
            if (val is long l) return l > 0;
            if (val != null && int.TryParse(val.ToString(), out var parsed)) return parsed > 0;
        }
        catch
        {
        }
        return false;
    }
}
