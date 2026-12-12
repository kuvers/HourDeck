using SteamKit2;
using System.Net.Http;
using Xunit;

namespace HourDeck.Tests;

public sealed class SteamWorkerLifecycleTests
{
    [Fact]
    public async Task StartStopStartDispose_WithMissingToken_TransitionsCleanlyWithoutThrowing()
    {
        var acc = new AccountConfig
        {
            Username = "test_account",
            EncryptedRefreshToken = string.Empty
        };

        using var worker = new SteamWorker(acc);

        await worker.StartAsync();
        await Task.Delay(50);
        await worker.StopAsync();
        await worker.StartAsync();
        await Task.Delay(50);

        // Should safely transition to AuthNeeded (missing token) without unhandled exceptions
        Assert.Equal(WorkerState.AuthNeeded, worker.State);
    }

    [Fact]
    public async Task DisposeAsync_DuringActiveOrRepeatedOperations_IsIdempotent()
    {
        var acc = new AccountConfig
        {
            Username = "dispose_test",
            EncryptedRefreshToken = string.Empty
        };

        var worker = new SteamWorker(acc);
        worker.Start();
        await worker.DisposeAsync();
        await worker.DisposeAsync(); // second dispose must not throw
        await worker.StartAsync();  // post-dispose start must be a safe no-op
    }

    [Fact]
    public async Task RapidStartStopCycles_DoNotLeaveRunningState()
    {
        var acc = new AccountConfig
        {
            Username = "rapid_cycle_test",
            EncryptedRefreshToken = string.Empty
        };

        using var worker = new SteamWorker(acc);

        for (int i = 0; i < 4; i++)
        {
            await worker.StartAsync();
            await worker.StopAsync();
        }

        Assert.Equal(WorkerState.Idle, worker.State);
    }

    [Fact]
    public async Task RefreshLibraryAsync_WhenIdle_ReturnsFalse()
    {
        var acc = new AccountConfig
        {
            Username = "refresh_idle_test",
            EncryptedRefreshToken = string.Empty
        };

        using var worker = new SteamWorker(acc);
        var result = await worker.RefreshLibraryAsync();
        Assert.False(result);
    }

    [Theory]
    [InlineData("game", true)]
    [InlineData("Game", true)]
    [InlineData("application", true)]
    [InlineData("demo", true)]
    [InlineData("beta", true)]
    [InlineData("dlc", false)]
    [InlineData("tool", false)]
    [InlineData("music", false)]
    [InlineData("video", false)]
    [InlineData("config", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsSupportedAppType_IncludesGamesAppsDemosBetasAndExcludesDlcAndTools(string? type, bool expected)
    {
        Assert.Equal(expected, SteamWorker.IsSupportedAppType(type));
    }

    [Fact]
    public async Task ExecuteLibraryFetchAsync_RepeatedRefresh_UpdatesWithLatestAndIgnoresStale()
    {
        var acc = new AccountConfig { Username = "refresh_race", EncryptedRefreshToken = string.Empty };
        using var worker = new SteamWorker(acc);

        var loaded = new List<List<GameEntry>>();
        worker.LibraryLoaded += (_, games) => loaded.Add(games);

        var tcs1 = new TaskCompletionSource<List<GameEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs2 = new TaskCompletionSource<List<GameEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);

        var task1 = worker.ExecuteLibraryFetchAsync(_ => tcs1.Task, expectedRunGen: 0, CancellationToken.None);
        var task2 = worker.ExecuteLibraryFetchAsync(_ => tcs2.Task, expectedRunGen: 0, CancellationToken.None);

        tcs2.SetResult([new GameEntry { AppId = 570, Name = "Dota 2" }]);
        Assert.True(await task2);

        tcs1.SetResult([new GameEntry { AppId = 730, Name = "Counter-Strike 2" }]);
        Assert.False(await task1); // stale fetch #1 must be discarded

        Assert.Single(loaded);
        Assert.Single(loaded[0]);
        Assert.Equal(570u, loaded[0][0].AppId);
    }

    [Fact]
    public async Task ExecuteLibraryFetchAsync_EmptyResult_EmitsEmptyLibraryToClearOldData()
    {
        var acc = new AccountConfig { Username = "empty_lib", EncryptedRefreshToken = string.Empty };
        using var worker = new SteamWorker(acc);

        List<GameEntry>? received = null;
        worker.LibraryLoaded += (_, games) => received = games;

        var ok = await worker.ExecuteLibraryFetchAsync(
            _ => Task.FromResult(new List<GameEntry>()),
            expectedRunGen: 0,
            CancellationToken.None);

        Assert.True(ok);
        Assert.NotNull(received);
        Assert.Empty(received!);
    }

    [Fact]
    public async Task ExecuteLibraryFetchAsync_StoppedDuringFetch_DiscardsStaleResult()
    {
        var acc = new AccountConfig { Username = "stop_during_fetch", EncryptedRefreshToken = string.Empty };
        using var worker = new SteamWorker(acc);

        var loadedCount = 0;
        worker.LibraryLoaded += (_, _) => loadedCount++;

        var tcs = new TaskCompletionSource<List<GameEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fetchTask = worker.ExecuteLibraryFetchAsync(_ => tcs.Task, expectedRunGen: 0, CancellationToken.None);

        worker.Stop();
        tcs.SetResult([new GameEntry { AppId = 730, Name = "Counter-Strike 2" }]);

        Assert.False(await fetchTask);
        Assert.Equal(0, loadedCount);
    }

    [Fact]
    public async Task ExecuteLibraryFetchAsync_MultipleAccounts_RemainIsolatedDuringConcurrentRefresh()
    {
        var accA = new AccountConfig { Username = "accA", EncryptedRefreshToken = string.Empty };
        var accB = new AccountConfig { Username = "accB", EncryptedRefreshToken = string.Empty };
        using var workerA = new SteamWorker(accA);
        using var workerB = new SteamWorker(accB);

        var results = new Dictionary<string, List<GameEntry>>();
        workerA.LibraryLoaded += (u, g) => results[u] = g;
        workerB.LibraryLoaded += (u, g) => results[u] = g;

        var tA = workerA.ExecuteLibraryFetchAsync(
            async ct => { await Task.Delay(20, ct); return [new GameEntry { AppId = 730, Name = "CS2" }]; },
            0, CancellationToken.None);
        var tB = workerB.ExecuteLibraryFetchAsync(
            async ct => { await Task.Delay(5, ct); return [new GameEntry { AppId = 570, Name = "Dota 2" }]; },
            0, CancellationToken.None);

        Assert.True(await tA);
        Assert.True(await tB);
        Assert.Equal(730u, results["accA"].Single().AppId);
        Assert.Equal(570u, results["accB"].Single().AppId);
    }

    [Fact]
    public async Task HandleLicenseList_EmptyLicenses_ClearsOldLibraryAndPreservesManualGames()
    {
        var acc = new AccountConfig
        {
            Username = "empty_license_test",
            EncryptedRefreshToken = string.Empty,
            Games = [new GameEntry { AppId = 730, Name = "Counter-Strike 2" }],
            Library = [new GameEntry { AppId = 570, Name = "Dota 2" }]
        };
        using var worker = new SteamWorker(acc);

        var tcs = new TaskCompletionSource<List<GameEntry>>(TaskCreationOptions.RunContinuationsAsynchronously);
        worker.LibraryLoaded += (_, games) =>
        {
            acc.Library = games;
            tcs.TrySetResult(games);
        };

        worker.HandleLicenseList(Array.Empty<SteamApps.LicenseListCallback.License>(), expectedRunGen: 0, CancellationToken.None);

        var result = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Empty(result);
        Assert.Empty(acc.Library);
        Assert.Single(acc.Games);
        Assert.Equal(730u, acc.Games[0].AppId);
    }

    [Fact]
    public async Task ExecuteLibraryFetchAsync_NetworkError_DoesNotClearExistingLibrary()
    {
        var existing = new List<GameEntry> { new() { AppId = 730, Name = "Counter-Strike 2" } };
        var acc = new AccountConfig
        {
            Username = "network_error_test",
            EncryptedRefreshToken = string.Empty,
            Library = existing
        };
        using var worker = new SteamWorker(acc);

        bool eventFired = false;
        worker.LibraryLoaded += (_, games) =>
        {
            eventFired = true;
            acc.Library = games;
        };

        var ok = await worker.ExecuteLibraryFetchAsync(
            _ => throw new HttpRequestException("Simulated network error"),
            expectedRunGen: 0,
            CancellationToken.None);

        Assert.False(ok);
        Assert.False(eventFired);
        Assert.Single(acc.Library);
        Assert.Equal(730u, acc.Library[0].AppId);
    }

    [Fact]
    public async Task StopAsync_ConcurrentWithDispose_DoesNotThrowObjectDisposedException()
    {
        var acc = new AccountConfig { Username = "stop_dispose_race", EncryptedRefreshToken = string.Empty };
        var worker = new SteamWorker(acc);

        await worker.StartAsync();
        var stopTask = worker.StopAsync();
        worker.Dispose();
        await stopTask;
    }

    [Fact]
    public async Task Dispose_ClearsEventSubscriptionsAndPreventsPostDisposeCallbacks()
    {
        var acc = new AccountConfig { Username = "event_cleanup", EncryptedRefreshToken = string.Empty };
        var worker = new SteamWorker(acc);

        int stateChangedAfterDispose = 0;
        worker.StateChanged += (_, _, _) => Interlocked.Increment(ref stateChangedAfterDispose);

        worker.Dispose();
        stateChangedAfterDispose = 0;

        await worker.StopAsync();
        await worker.StartAsync();
        worker.Stop();

        Assert.Equal(0, stateChangedAfterDispose);
    }

    [Fact]
    public async Task ConcurrentStartAsyncAndDispose_NeverLeaksRunningLoop()
    {
        for (int i = 0; i < 10; i++)
        {
            var acc = new AccountConfig { Username = $"race_{i}", EncryptedRefreshToken = string.Empty };
            var worker = new SteamWorker(acc);
            var startTask = Task.Run(() => worker.StartAsync());
            worker.Dispose();
            await startTask;
        }
    }
}
