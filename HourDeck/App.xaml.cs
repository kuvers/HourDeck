// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace HourDeck;

public partial class App : System.Windows.Application
{
    public static bool StartMinimized { get; private set; }
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    internal const string ActivateEventName = "Local\\HourDeck_Activate_v1";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern bool SteamAPI_Init();

    [DllImport("steam_api64.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void SteamAPI_Shutdown();

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 3 && e.Args[0] == "--stub" &&
            uint.TryParse(e.Args[1], out uint appId) &&
            int.TryParse(e.Args[2], out int parentPid))
        {
            RunStubProcess(appId, parentPid);
            Shutdown();
            return;
        }

        _singleInstanceMutex = new Mutex(true, "Local\\HourDeck_SingleInstance_v1", out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            bool signaledLiveInstance = false;
            try
            {
                using var ev = EventWaitHandle.OpenExisting(ActivateEventName);
                ev.Set();
                signaledLiveInstance = true;
            }
            catch { /* previous instance may have crashed before/after closing event */ }

            if (!signaledLiveInstance)
            {
                try
                {
                    _ownsMutex = _singleInstanceMutex.WaitOne(1500);
                }
                catch (AbandonedMutexException)
                {
                    _ownsMutex = true;
                }
                catch { }
            }

            if (!_ownsMutex)
            {
                Shutdown();
                return;
            }
        }

        StartMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainException;
        TaskScheduler.UnobservedTaskException += OnTaskException;
        base.OnStartup(e);
    }

    private static void RunStubProcess(uint appId, int parentPid)
    {
        bool steamInitialized = false;
        try
        {
            var dllDir = Environment.GetEnvironmentVariable("HOURDECK_DLL_DIR");
            if (!string.IsNullOrEmpty(dllDir))
                SetDllDirectory(dllDir);

            Environment.SetEnvironmentVariable("SteamAppId", appId.ToString());
            Environment.SetEnvironmentVariable("SteamGameId", appId.ToString());

            steamInitialized = SteamAPI_Init();
            if (!steamInitialized)
                return;

            using var parent = Process.GetProcessById(parentPid);
            EventWaitHandle? stopEvent = null;
            try
            {
                stopEvent = EventWaitHandle.OpenExisting(LocalSteamWorker.GetStubEventName(parentPid, appId));
            }
            catch { /* fallback to parent exit polling */ }

            using (stopEvent)
            {
                while (!parent.HasExited)
                {
                    if (stopEvent is not null && stopEvent.WaitOne(1000))
                        break;
                    if (stopEvent is null)
                        Thread.Sleep(1000);
                }
            }
        }
        catch { /* parent exited or steam_api64 missing */ }
        finally
        {
            if (steamInitialized)
            {
                try { SteamAPI_Shutdown(); } catch { /* ignore */ }
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex) { try { _singleInstanceMutex?.ReleaseMutex(); } catch { } }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        CrashLogger.Log("UI", e.Exception);
        e.Handled = true;
    }

    private static void OnDomainException(object sender, UnhandledExceptionEventArgs e)
    {
        CrashLogger.Log("Domain", e.ExceptionObject as Exception);
    }

    private static void OnTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashLogger.Log("Task", e.Exception);
        e.SetObserved();
    }
}
