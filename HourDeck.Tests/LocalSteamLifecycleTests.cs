using Xunit;

namespace HourDeck.Tests;

public sealed class LocalSteamLifecycleTests
{
    private sealed class FakeStubProcess(uint appId, bool blockOnStop = false) : IStubProcess
    {
        private readonly ManualResetEventSlim _stopProceed = new(!blockOnStop);
        public uint AppId { get; } = appId;
        public bool HasExited { get; private set; }
        public int SignalStopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public int KillCount { get; private set; }
        public event EventHandler? Exited;

        public void AllowStopExit() => _stopProceed.Set();

        public void SimulateUnexpectedExit()
        {
            HasExited = true;
            Exited?.Invoke(this, EventArgs.Empty);
        }

        public void SignalStop()
        {
            SignalStopCount++;
        }

        public bool WaitForExit(int milliseconds)
        {
            if (HasExited) return true;
            if (_stopProceed.Wait(milliseconds))
            {
                HasExited = true;
                return true;
            }
            return false;
        }

        public void Kill()
        {
            KillCount++;
            HasExited = true;
        }

        public void Dispose()
        {
            DisposeCount++;
            _stopProceed.Dispose();
        }
    }

    private sealed class FakeLocalSteamEnvironment : ILocalSteamEnvironment
    {
        public uint ActiveUserId { get; set; } = 123456;
        public string? DllDir { get; set; } = @"C:\Steam";
        public string? ExecutablePath { get; set; } = @"C:\HourDeck\HourDeck.exe";
        public int CurrentProcessId => 4242;
        public bool BlockStopOnNextProcesses { get; set; }
        public Action<int>? OnStartingStub { get; set; }
        public List<FakeStubProcess> CreatedProcesses { get; } = [];

        public (string? SteamPath, uint ActiveUserId) GetLocalSteamInfo() => (@"C:\Steam", ActiveUserId);
        public string? FindSteamApiDllDir() => DllDir;

        public IStubProcess? StartStubProcess(uint appId, int parentPid, string dllDir, string exePath)
        {
            OnStartingStub?.Invoke(CreatedProcesses.Count);
            var proc = new FakeStubProcess(appId, BlockStopOnNextProcesses);
            CreatedProcesses.Add(proc);
            return proc;
        }
    }

    private static List<GameEntry> MakeGames(params uint[] appIds) =>
        appIds.Select(id => new GameEntry { AppId = id, Name = $"Game {id}" }).ToList();

    [Fact]
    public async Task RapidStartStopStart_StopsAndDisposesOldProcessesBeforeLaunchingNewOnes()
    {
        var env = new FakeLocalSteamEnvironment();
        using var worker = new LocalSteamWorker(env);

        await worker.StartAsync(MakeGames(730, 570));
        Assert.True(worker.IsRunning);
        Assert.Equal(2, worker.ActiveStubCount);

        await worker.StopAsync();
        Assert.False(worker.IsRunning);
        Assert.Equal(0, worker.ActiveStubCount);
        Assert.All(env.CreatedProcesses, p =>
        {
            Assert.Equal(1, p.SignalStopCount);
            Assert.Equal(1, p.DisposeCount);
        });

        await worker.StartAsync(MakeGames(730));
        Assert.True(worker.IsRunning);
        Assert.Equal(1, worker.ActiveStubCount);
        Assert.Equal(3, env.CreatedProcesses.Count);
    }

    [Fact]
    public async Task ConcurrentStopRequests_AreSerializedAndIdempotent()
    {
        var env = new FakeLocalSteamEnvironment();
        using var worker = new LocalSteamWorker(env);

        await worker.StartAsync(MakeGames(730, 570));
        await Task.WhenAll(worker.StopAsync(), worker.StopAsync(), worker.StopAsync());

        Assert.False(worker.IsRunning);
        Assert.Equal(0, worker.ActiveStubCount);
        Assert.All(env.CreatedProcesses, p => Assert.Equal(1, p.DisposeCount));
    }

    [Fact]
    public async Task RestartBeforePreviousCleanupFinishes_WaitsForCleanupWithoutDuplicates()
    {
        var env = new FakeLocalSteamEnvironment { BlockStopOnNextProcesses = true };
        using var worker = new LocalSteamWorker(env);

        await worker.StartAsync(MakeGames(730));
        var firstProc = env.CreatedProcesses.Single();

        env.BlockStopOnNextProcesses = false;
        var stopTask = worker.StopAsync();
        var restartTask = worker.StartAsync(MakeGames(570));

        await Task.Delay(40);
        Assert.Single(env.CreatedProcesses); // restart must wait for cleanup

        firstProc.AllowStopExit();
        await Task.WhenAll(stopTask, restartTask);

        Assert.True(worker.IsRunning);
        Assert.Equal(1, worker.ActiveStubCount);
        Assert.Equal(2, env.CreatedProcesses.Count);
        Assert.Equal(1, firstProc.DisposeCount);
    }

    [Fact]
    public async Task UnexpectedExitOfAllStubs_ClearsListDisposesResourcesAndUpdatesIsRunning()
    {
        var env = new FakeLocalSteamEnvironment();
        using var worker = new LocalSteamWorker(env);
        var states = new List<WorkerState>();
        worker.StateChanged += (s, _) => states.Add(s);

        await worker.StartAsync(MakeGames(730));
        var proc = env.CreatedProcesses.Single();

        proc.SimulateUnexpectedExit();

        Assert.False(worker.IsRunning);
        Assert.Equal(0, worker.ActiveStubCount);
        Assert.Equal(1, proc.DisposeCount);
        Assert.Contains(WorkerState.AuthNeeded, states);
    }

    [Fact]
    public async Task UnexpectedExitOfPartialStubs_RemovesOnlyExitedStubAndKeepsRemainingRunning()
    {
        var env = new FakeLocalSteamEnvironment();
        using var worker = new LocalSteamWorker(env);
        var messages = new List<(WorkerState State, string Info)>();
        worker.StateChanged += (s, info) => messages.Add((s, info));

        await worker.StartAsync(MakeGames(730, 570));
        var p1 = env.CreatedProcesses[0];
        var p2 = env.CreatedProcesses[1];

        p1.SimulateUnexpectedExit();

        Assert.True(worker.IsRunning);
        Assert.Equal(1, worker.ActiveStubCount);
        Assert.Equal(1, p1.DisposeCount);
        Assert.Equal(0, p2.DisposeCount);
        Assert.Equal(WorkerState.Running, messages.Last().State);

        await worker.StopAsync();
        Assert.False(worker.IsRunning);
        Assert.Equal(1, p2.DisposeCount);
    }

    [Fact]
    public async Task Dispose_StopsActiveStubsAndDisposesAllResources()
    {
        var env = new FakeLocalSteamEnvironment();
        var worker = new LocalSteamWorker(env);

        await worker.StartAsync(MakeGames(730, 570, 440));
        worker.Dispose();
        worker.Dispose();

        Assert.False(worker.IsRunning);
        Assert.Equal(0, worker.ActiveStubCount);
        Assert.All(env.CreatedProcesses, p => Assert.Equal(1, p.DisposeCount));
    }

    [Fact]
    public async Task DisposeDuringStartAsync_StopsAndDisposesStartedProcessesWithoutLeaks()
    {
        var env = new FakeLocalSteamEnvironment();
        var worker = new LocalSteamWorker(env);

        env.OnStartingStub = idx =>
        {
            if (idx == 1)
                worker.Dispose();
        };

        await worker.StartAsync(MakeGames(730, 570, 440));

        Assert.False(worker.IsRunning);
        Assert.Equal(0, worker.ActiveStubCount);
        Assert.True(env.CreatedProcesses.Count <= 2);
        Assert.All(env.CreatedProcesses, p => Assert.Equal(1, p.DisposeCount));
    }

    [Fact]
    public async Task SimultaneousExitOfAllProcesses_EmitsAuthNeededOnceAndDisposesEachOnce()
    {
        var env = new FakeLocalSteamEnvironment();
        using var worker = new LocalSteamWorker(env);
        int authNeededCount = 0;
        worker.StateChanged += (state, _) =>
        {
            if (state == WorkerState.AuthNeeded)
                Interlocked.Increment(ref authNeededCount);
        };

        await worker.StartAsync(MakeGames(730, 570, 440));
        var procs = env.CreatedProcesses.ToArray();

        Parallel.ForEach(procs, p => p.SimulateUnexpectedExit());

        Assert.False(worker.IsRunning);
        Assert.Equal(0, worker.ActiveStubCount);
        Assert.Equal(1, authNeededCount);
        Assert.All(procs, p => Assert.Equal(1, p.DisposeCount));
    }

    [Fact]
    public async Task PostDisposeCalls_AreSafeNoOps()
    {
        var env = new FakeLocalSteamEnvironment();
        var worker = new LocalSteamWorker(env);

        await worker.StartAsync(MakeGames(730));
        worker.Dispose();
        worker.Dispose();

        await worker.StartAsync(MakeGames(570));
        await worker.StopAsync();
        worker.Stop();

        Assert.False(worker.IsRunning);
        Assert.Equal(0, worker.ActiveStubCount);
        Assert.Single(env.CreatedProcesses);
        Assert.Equal(1, env.CreatedProcesses[0].DisposeCount);
    }
}
