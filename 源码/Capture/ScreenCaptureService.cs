using System;
using System.Drawing;
using System.Runtime.InteropServices;

/// <summary>
/// Chooses DXGI Desktop Duplication with a GDI fallback. GDI fallback includes
/// CAPTUREBLT so layered windows and desktop overlays remain visible.
/// </summary>
sealed class GdiScreenCapture
{
    const int SRCCOPY = 0x00CC0020;
    const int CAPTUREBLT = 0x40000000;

    [DllImport("user32.dll")]
    static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")]
    static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll", SetLastError = true)]
    static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int width, int height,
        IntPtr hdcSrc, int xSrc, int ySrc, int rop);

    public bool TryCapture(Rectangle region, Bitmap destination, out bool newFrame)
    {
        newFrame = true;
        if (destination == null || destination.Width != region.Width || destination.Height != region.Height) return false;
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return false;
        try
        {
            using (Graphics g = Graphics.FromImage(destination))
            {
                IntPtr destDc = g.GetHdc();
                try
                {
                    if (!BitBlt(destDc, 0, 0, region.Width, region.Height, screenDc,
                        region.X, region.Y, SRCCOPY | CAPTUREBLT))
                        return false;
                }
                finally { g.ReleaseHdc(destDc); }
            }
            return true;
        }
        finally { ReleaseDC(IntPtr.Zero, screenDc); }
    }
}

sealed class ScreenCaptureService : IDisposable
{
    readonly string requestedMode;
    readonly Action<string> log;
    readonly GdiScreenCapture gdi = new GdiScreenCapture();
    DxgiScreenCapture dxgi;
    int nextDxgiAt;
    int lastFallbackLogAt;
    string backend = "gdi";

    public ScreenCaptureService(string mode, Action<string> log)
    {
        requestedMode = string.IsNullOrEmpty(mode) ? "auto" : mode.Trim().ToLowerInvariant();
        if (requestedMode != "dxgi" && requestedMode != "gdi") requestedMode = "auto";
        this.log = log;
    }

    public string Backend { get { return backend; } }
    public string RequestedMode { get { return requestedMode; } }

    public bool TryCapture(Rectangle region, Bitmap destination, out bool newFrame)
    {
        newFrame = false;
        if (requestedMode != "gdi")
        {
            int now = Environment.TickCount;
            if (dxgi == null) dxgi = new DxgiScreenCapture();
            if (unchecked(now - nextDxgiAt) >= 0)
            {
                bool captured = false;
                try { captured = dxgi.TryCapture(region, destination, out newFrame); }
                catch { captured = false; }
                if (captured)
                {
                    if (backend != "dxgi")
                    {
                        backend = "dxgi";
                        LogOnce("抓屏后端：DXGI Desktop Duplication");
                    }
                    return true;
                }
                nextDxgiAt = unchecked(Environment.TickCount + 3000);
                if (backend != "dxgi" || unchecked(Environment.TickCount - lastFallbackLogAt) >= 10000)
                {
                    lastFallbackLogAt = Environment.TickCount;
                    string msg = "DXGI 抓屏暂不可用，回退 GDI/CaptureBlt" + (requestedMode == "dxgi" ? "（配置指定 dxgi，但仍保留安全回退）" : "");
                    if (log != null) log(msg);
                }
            }
            backend = "gdi";
        }

        bool gdiOk = gdi.TryCapture(region, destination, out newFrame);
        if (gdiOk && backend != "gdi")
        {
            backend = "gdi";
            LogOnce("抓屏后端：GDI（SourceCopy | CaptureBlt）");
        }
        return gdiOk;
    }

    void LogOnce(string msg)
    {
        if (requestedMode == "gdi" || backend == "gdi" || backend == "dxgi")
        {
            if (log != null) log(msg);
        }
    }

    public void Dispose()
    {
        try { if (dxgi != null) dxgi.Dispose(); } catch { }
        dxgi = null;
    }
}
