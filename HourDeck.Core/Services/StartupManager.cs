using Microsoft.Win32;

namespace HourDeck;

public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppValueName = "HourDeck";
    private const string LegacyAppValueName = "PureIdle";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(AppValueName) is string val && !string.IsNullOrWhiteSpace(val))
                return true;
            return key?.GetValue(LegacyAppValueName) is string legacy && !string.IsNullOrWhiteSpace(legacy);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null) return false;

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe)) return false;
                key.SetValue(AppValueName, $"\"{exe}\" --minimized", RegistryValueKind.String);
                key.DeleteValue(LegacyAppValueName, throwOnMissingValue: false);
            }
            else
            {
                key.DeleteValue(AppValueName, throwOnMissingValue: false);
                key.DeleteValue(LegacyAppValueName, throwOnMissingValue: false);
            }
            return true;
        }
        catch (Exception ex)
        {
            CrashLogger.Log("StartupManager.SetEnabled", ex);
            return false;
        }
    }
}
