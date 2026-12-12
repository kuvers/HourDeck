using System.Runtime.InteropServices;

namespace HourDeck;

public static class SystemHelpers
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    public static void SetPreventSleep(bool prevent)
    {
        try
        {
            _ = SetThreadExecutionState(prevent ? (EsContinuous | EsSystemRequired) : EsContinuous);
        }
        catch { /* ignore on non-standard environments */ }
    }

    public static void TrimWorkingSet()
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            _ = SetProcessWorkingSetSize(proc.Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { /* ignore */ }
    }
}
