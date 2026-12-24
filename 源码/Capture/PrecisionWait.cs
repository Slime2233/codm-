using System;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// Per-process high-resolution wait. Unlike timeBeginPeriod(1), this does not
/// raise the timer resolution for the whole desktop.
/// </summary>
sealed class PrecisionWait : IDisposable
{
    const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
    const uint TIMER_ALL_ACCESS = 0x001F0003;
    const uint INFINITE = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, string lpTimerName, uint dwFlags, uint dwDesiredAccess);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetWaitableTimer(IntPtr hTimer, ref long liDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, bool fResume);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr hObject);

    IntPtr handle;

    public PrecisionWait()
    {
        try { handle = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS); }
        catch { handle = IntPtr.Zero; }
    }

    public void Wait(int milliseconds)
    {
        if (milliseconds <= 0) return;
        if (handle == IntPtr.Zero) { Thread.Sleep(milliseconds); return; }
        try
        {
            long due = -(long)milliseconds * 10000L;
            if (!SetWaitableTimer(handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                Thread.Sleep(milliseconds);
                return;
            }
            WaitForSingleObject(handle, (uint)Math.Max(1, milliseconds + 50));
        }
        catch
        {
            Thread.Sleep(milliseconds);
        }
    }

    public void Dispose()
    {
        if (handle != IntPtr.Zero)
        {
            try { CloseHandle(handle); } catch { }
            handle = IntPtr.Zero;
        }
    }
}
