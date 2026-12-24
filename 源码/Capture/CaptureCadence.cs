using System;
using System.Threading;

/// <summary>
/// Adaptive capture cadence. Fast sampling is requested only for a bounded
/// candidate window; otherwise the capture loop runs at a lower steady rate.
/// </summary>
sealed class CaptureCadence
{
    public volatile bool Adaptive = true;
    public int FastMs = 6;
    public int NormalMs = 16;
    public int IdleMs = 33;
    public int HoldMs = 700;

    int fastUntil;

    public void RequestFast()
    {
        if (!Adaptive) return;
        int hold = Math.Max(100, HoldMs);
        int until = unchecked(System.Environment.TickCount + hold);
        int current = Volatile.Read(ref fastUntil);
        if (unchecked(until - current) > 0) Volatile.Write(ref fastUntil, until);
    }

    public bool IsFast()
    {
        if (!Adaptive) return true;
        return unchecked(Volatile.Read(ref fastUntil) - System.Environment.TickCount) > 0;
    }

    public void ResetFast()
    {
        Volatile.Write(ref fastUntil, 0);
    }

    public int NextWait(bool gameActive, int spentMs, int normalOverrideMs = -1)
    {
        int normal = normalOverrideMs > 0 ? normalOverrideMs : NormalMs;
        int interval = !gameActive ? IdleMs : (IsFast() ? Math.Min(FastMs, normal) : normal);
        if (interval < 1) interval = 1;
        int wait = interval - spentMs;
        return wait < 0 ? 0 : wait;
    }
}
