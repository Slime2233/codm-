// ============================================================================
// CODM 击杀音效助手 · 精简优化版
// 只保留两个功能：击杀音效 / 爆头音效（截屏识别 + 播放）
// 识别引擎沿用原版 v1：准星击杀标记 / 左侧击杀栏 / 两者都用（含爆头红叉）
// 不注入游戏、不读内存、不改游戏文件、不模拟任何键鼠操作
// ============================================================================
#if STARTUP_HOST
using System;
using System.IO;
using System.Reflection;

static class StartupHost
{
    [STAThread]
    static void Main()
    {
        string directory = AppDomain.CurrentDomain.BaseDirectory;
        try
        {
            // 以登录用户权限启动托盘常驻程序，不申请管理员。
            Environment.CurrentDirectory = directory;
            var app = Assembly.LoadFrom(Path.Combine(directory, "击杀音效助手.exe"));
            app.EntryPoint.Invoke(null, new object[] { new[] { "--windows-startup" } });
        }
        catch (Exception failure)
        {
            try { File.WriteAllText(Path.Combine(directory, "开机启动错误.txt"), failure.ToString()); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

#else
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using CrosshairYolo;

static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string msg);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);
    internal static readonly int WM_SHOWME = unchecked((int)RegisterWindowMessage("CODM_KillSoundHelper_ShowMe_2026"));
    const int HWND_BROADCAST = 0xFFFF;

    [STAThread]
    static void Main(string[] args)
    {
        bool automaticStartup = Array.IndexOf(args, StartupRegistration.LaunchArgument) >= 0;
        bool startInTray = Array.IndexOf(args, "--tray") >= 0;
        bool adminRestart = Array.IndexOf(args, "--adminrestart") >= 0;
        // A --test run must be possible while the user's normal instance is open.
        string instanceMutexName = Array.IndexOf(args, "--test") >= 0
            ? "CODM_KillSoundHelper_OnlyOne_Test" : "CODM_KillSoundHelper_OnlyOne";
        bool createdNew = false;
        Mutex mtx;
        try { mtx = new Mutex(true, instanceMutexName, out createdNew); }
        catch (UnauthorizedAccessException)
        {
            if (automaticStartup) return;
            try { System.Windows.Forms.MessageBox.Show("检测到已有旧版本实例正在运行且权限不同，请先从托盘退出旧实例，再重新打开本程序。", "CODM 音效助手", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information); } catch { }
            return;
        }
        if (!createdNew && adminRestart)
        {
            for (int i = 0; i < 50 && !createdNew; i++)
            {
                Thread.Sleep(100);
                try { mtx.Dispose(); } catch { }
                mtx = new Mutex(true, instanceMutexName, out createdNew);
            }
        }
        if (!createdNew)
        {
            // 已有实例：通知它把窗口弹出来，然后自己退出
            try { if (!automaticStartup) PostMessage((IntPtr)HWND_BROADCAST, WM_SHOWME, IntPtr.Zero, IntPtr.Zero); } catch { }
            return;
        }
        CalibrationDpi.Initialize();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        KillSoundApp app;
        try { app = new KillSoundApp(args); }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location), "启动错误.txt"),
                    DateTime.Now.ToString() + "\r\n" + ex.ToString(), new UTF8Encoding(false));
            }
            catch { }
            return;
        }
        if (automaticStartup || startInTray)
        {
            if (app.Handle == IntPtr.Zero) return;
            if (automaticStartup) { app.Log("由 Windows 登录启动，主窗口在托盘。"); app.FlushLog(); }
            using (ApplicationContext context = new ApplicationContext())
            {
                app.FormClosed += delegate { context.ExitThread(); };
                // 不把主窗体传给 Application.Run，避免启动时弹出窗口。
                Application.Run(context);
            }
        }
        else Application.Run(app);
        GC.KeepAlive(mtx);
    }
}

enum StartupState { Off, On, Moved }

sealed class StartupRegistration
{
    // 旧版开机启动入口文件名：仅用于兼容清理旧通知缓存与识别旧启动项
    public const string HostProcessName = "击杀音效助手-开机";
    public const string LaunchArgument = "--windows-startup";
    internal const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "CODM.SoundAssistant";
    readonly string runKeyPath, host;

    public StartupRegistration(string directory) : this(directory, RegistryPath) { }
    internal StartupRegistration(string directory, string registryPath)
    {
        // 单文件版：开机自启动直接指向主程序自身（asInvoker 普通权限，无 UAC 弹窗）
        host = Path.Combine(directory, "击杀音效助手.exe");
        runKeyPath = registryPath;
    }

    string Command { get { return "\"" + host + "\" " + LaunchArgument; } }

    public StartupState Read()
    {
        object command;
        using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKeyPath))
        {
            command = key == null ? null : key.GetValue(ValueName, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
        }
        if (command == null) return StartupState.Off;
        string existing = command as string;
        if (String.Equals(existing, Command, StringComparison.OrdinalIgnoreCase)) return StartupState.On;
        // 旧版开机入口（开机.exe）或旧目录路径：自动迁移为当前单 exe 命令
        try
        {
            using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKeyPath, true))
            {
                if (key != null)
                {
                    key.SetValue(ValueName, Command, Microsoft.Win32.RegistryValueKind.String);
                    return StartupState.On;
                }
            }
        }
        catch { }
        return StartupState.Moved;
    }

    public void Set(bool enabled)
    {
        if (enabled)
        {
            if (!File.Exists(host)) throw new FileNotFoundException("缺少主程序，请使用完整程序目录。");
            if (Command.Length > 260) throw new InvalidOperationException("程序路径太长，请移到较短的文件夹再启用。");
            using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(runKeyPath))
            {
                if (key == null) throw new InvalidOperationException("无法写入当前用户的启动项。");
                key.SetValue(ValueName, Command, Microsoft.Win32.RegistryValueKind.String);
            }
        }
        else
        {
            using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(runKeyPath, true))
                if (key != null) key.DeleteValue(ValueName, false);
        }
    }
}

sealed class CardPanel : Panel
{
    public CardPanel()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(20, 29, 40);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using (Pen p = new Pen(Color.FromArgb(42, 56, 72)))
            e.Graphics.DrawRectangle(p, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
    }
}

// 屏幕检测框（鼠标点击穿透，只覆盖被标注的区域）
sealed class RegionBoxForm : Form
{
    public int rx = 0, ry = 0, rw = 100, rh = 100;
    public string title = "";
    public bool hit = false;
    const int WS_EX_TOOLWINDOW = 0x00000080, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x00000008, WS_EX_TRANSPARENT = 0x00000020;
    static readonly Color KEY = Color.FromArgb(1, 2, 3);
    readonly Color cc;
    readonly Font f;
    readonly Pen pen, penH;
    readonly Brush br, brH, brBlack;
    int lastPaint = 0;
    bool dirty = true;

    public RegionBoxForm(Color color)
    {
        cc = color;
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true; ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = KEY; TransparencyKey = KEY;
        f = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        pen = new Pen(cc, 2f); penH = new Pen(Color.FromArgb(0, 255, 60), 3f);
        br = new SolidBrush(cc); brH = new SolidBrush(Color.FromArgb(0, 255, 60)); brBlack = new SolidBrush(Color.Black);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
    }

    public void SetRoi(int x, int y, int w, int h, bool isHit)
    {
        if (rx == x && ry == y && rw == w && rh == h && hit == isHit) return;
        rx = x; ry = y; rw = w; rh = h; hit = isHit;
        Bounds = new Rectangle(rx - 4, ry - 4, rw + 8, rh + 34);
        dirty = true;
    }

    public void Pump()
    {
        int t = Environment.TickCount;
        if (!dirty) return;
        if (lastPaint != 0 && t - lastPaint < 150) return;
        dirty = false; lastPaint = t;
        try { Invalidate(); } catch { }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT;
            return cp;
        }
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(KEY); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
        Rectangle r = new Rectangle(4, 4, rw, rh);
        g.DrawRectangle(hit ? penH : pen, r);
        string cap = title + " (" + rw + "×" + rh + ")";
        if (hit) cap += " ★识别中";
        SizeF sz = g.MeasureString(cap, f);
        float ty = r.Bottom + 4;
        g.FillRectangle(hit ? brH : br, 4, ty, sz.Width + 6, sz.Height + 2);
        g.DrawString(cap, f, brBlack, 7, ty + 1);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { f.Dispose(); pen.Dispose(); penH.Dispose(); br.Dispose(); brH.Dispose(); brBlack.Dispose(); }
        base.Dispose(disposing);
    }
}

// 可选小状态条（点击穿透、分层透明玻璃胶囊）
sealed class OverlayForm : Form
{
    const int WS_EX_TOOLWINDOW = 0x00000080, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x00000008, WS_EX_TRANSPARENT = 0x00000020, WS_EX_LAYERED = 0x00080000;
    const int ULW_ALPHA = 0x02, AC_SRC_OVER = 0, AC_SRC_ALPHA = 1;
    const int BodyHeight = 30, PadLeft = 13, PadRight = 13, DotSize = 6, DotGap = 8, ShadowMargin = 2;

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct NativeSize { public int Width, Height; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct NativeBlend { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref NativePoint pptDst, ref NativeSize psize,
        IntPtr hdcSrc, ref NativePoint pptSrc, int crKey, ref NativeBlend pblend, int dwFlags);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);

    bool running = true;
    int kills, headshots;
    double latencyMs;
    string lastKey = "";

    public OverlayForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        TopMost = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(10, 10);
        Size = new Size(1, 1);
        BackColor = Color.Black;
    }

    public void SetStatus(bool detectionRunning, int killCount, int headshotCount, double avgMs)
    {
        string key = (detectionRunning ? "1" : "0") + "|" + killCount + "|" + headshotCount + "|" + avgMs.ToString("0");
        if (key == lastKey) return;
        running = detectionRunning;
        kills = killCount;
        headshots = headshotCount;
        latencyMs = avgMs;
        lastKey = key;
        Render();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT | WS_EX_LAYERED;
            return cp;
        }
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Render(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Render(); }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e) { }

    void Render()
    {
        if (!IsHandleCreated) return;
        string text = "击杀 " + kills + "  ·  爆头 " + headshots + "  ·  " + latencyMs.ToString("0") + " ms";
        int textWidth;
        using (Bitmap measure = new Bitmap(1, 1, PixelFormat.Format32bppArgb))
        using (Graphics mg = Graphics.FromImage(measure))
        using (StringFormat sf = CreateTextFormat())
            textWidth = (int)Math.Ceiling(mg.MeasureString(text, Mh.F10B, new SizeF(4096f, BodyHeight), sf).Width);

        int bodyWidth = PadLeft + DotSize + DotGap + textWidth + PadRight;
        int frameWidth = bodyWidth + ShadowMargin * 2;
        int frameHeight = BodyHeight + ShadowMargin * 2;
        using (Bitmap frame = new Bitmap(frameWidth, frameHeight, PixelFormat.Format32bppArgb))
        using (Graphics g = Graphics.FromImage(frame))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            RectangleF body = new RectangleF(ShadowMargin, ShadowMargin, bodyWidth, BodyHeight);

            using (GraphicsPath shadow = Mh.Round(new RectangleF(body.X, body.Y + 2f, body.Width, body.Height), body.Height / 2f))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(26, 20, 30, 55)))
                g.FillPath(sb, shadow);

            using (GraphicsPath pill = Mh.Round(body, body.Height / 2f))
            {
                using (LinearGradientBrush lb = new LinearGradientBrush(
                    new RectangleF(body.X, body.Y - 1f, body.Width, body.Height + 2f),
                    Color.FromArgb(150, 255, 255, 255), Color.FromArgb(94, 224, 232, 246), 90f))
                    g.FillPath(lb, pill);
                using (Pen pen = new Pen(Color.FromArgb(172, 255, 255, 255), 1f))
                    g.DrawPath(pen, pill);
            }

            Color dotColor = running ? Mh.Green : Mh.Faint;
            RectangleF dot = new RectangleF(ShadowMargin + PadLeft, body.Y + (BodyHeight - DotSize) / 2f, DotSize, DotSize);
            using (SolidBrush halo = new SolidBrush(Color.FromArgb(34, dotColor.R, dotColor.G, dotColor.B)))
                g.FillEllipse(halo, dot.X - 2.5f, dot.Y - 2.5f, dot.Width + 5f, dot.Height + 5f);
            using (SolidBrush db = new SolidBrush(dotColor))
                g.FillEllipse(db, dot);

            float textX = dot.Right + DotGap;
            using (StringFormat sf = CreateTextFormat())
            using (SolidBrush tb = new SolidBrush(Mh.Text))
                g.DrawString(text, Mh.F10B, tb, new RectangleF(textX, body.Y, textWidth + 1f, BodyHeight), sf);

            PushLayer(frame);
        }
    }

    static StringFormat CreateTextFormat()
    {
        StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        sf.FormatFlags |= StringFormatFlags.NoWrap;
        sf.Alignment = StringAlignment.Near;
        sf.LineAlignment = StringAlignment.Center;
        return sf;
    }

    void PushLayer(Bitmap frame)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return;
        IntPtr memDc = CreateCompatibleDC(screenDc);
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        try
        {
            if (memDc == IntPtr.Zero) return;
            hBitmap = frame.GetHbitmap(Color.FromArgb(0));
            oldBitmap = SelectObject(memDc, hBitmap);
            NativePoint dst = new NativePoint { X = Left, Y = Top };
            NativePoint src = new NativePoint();
            NativeSize size = new NativeSize { Width = frame.Width, Height = frame.Height };
            NativeBlend blend = new NativeBlend { BlendOp = AC_SRC_OVER, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = AC_SRC_ALPHA };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) SelectObject(memDc, oldBitmap);
            if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            if (memDc != IntPtr.Zero) DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}

// 游戏窗口内亮色内容的边界（用于全屏黑边/窗口化时的坐标换算）
static class CalibrationBounds
{
    public static unsafe Rectangle ContentBounds(Bitmap image)
    {
        int w = image.Width, h = image.Height;
        var bits = image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            IntPtr origin = bits.Scan0; int stride = bits.Stride;
            Func<int, int, bool> darkAt = delegate(int x, int y)
            {
                byte* rgb = (byte*)origin + y * stride + x * 3;
                return 114 * rgb[0] + 587 * rgb[1] + 299 * rgb[2] < 7000;
            };
            int top = 0, bottom = h - 1, left = 0, right = w - 1;
            Func<int, bool> row = delegate(int y)
            {
                int dark = 0, n = 0;
                for (int x = 0; x < w; x += Math.Max(1, w / 200)) { n++; if (darkAt(x, y)) dark++; }
                return dark >= n * .995;
            };
            Func<int, bool> col = delegate(int x)
            {
                int dark = 0, n = 0;
                for (int y = top; y <= bottom; y += Math.Max(1, h / 160)) { n++; if (darkAt(x, y)) dark++; }
                return dark >= n * .995;
            };
            while (top < h / 5 && row(top)) top++;
            while (bottom > h * 4 / 5 && row(bottom)) bottom--;
            while (left < w / 5 && col(left)) left++;
            while (right > w * 4 / 5 && col(right)) right--;
            if (top == h / 5 || bottom == h * 4 / 5 || left == w / 5 || right == w * 4 / 5) return new Rectangle(0, 0, w, h);
            if (top < 3) top = 0;
            if (h - 1 - bottom < 3) bottom = h - 1;
            if (left < 3) left = 0;
            if (w - 1 - right < 3) right = w - 1;
            if (Math.Abs(top - (h - 1 - bottom)) > Math.Max(4, h * .01)) { top = 0; bottom = h - 1; }
            if (Math.Abs(left - (w - 1 - right)) > Math.Max(4, w * .01)) { left = 0; right = w - 1; }
            return Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
        }
        finally { image.UnlockBits(bits); }
    }
}

// ============================================================================
// M HUB 风格 UI 组件库（WinForms 自绘）
// 设计参考：E:\迈从驱动\M HUB（浅色圆角卡片 + 蓝色高亮块 + 胶囊按钮 + 开关/滑条）
// 说明：本文件拼在 01_shell_a.cs 之后，using 已在文件顶部统一声明。
// ============================================================================

static class Mh
{
    public static readonly Color Text = Color.FromArgb(21, 21, 21);
    public static readonly Color Text2 = Color.FromArgb(64, 68, 76);
    public static readonly Color Muted = Color.FromArgb(128, 134, 146);
    public static readonly Color Faint = Color.FromArgb(166, 172, 183);
    public static readonly Color Bg = Color.FromArgb(230, 231, 237);
    public static readonly Color Surface = Color.FromArgb(242, 243, 247);
    public static readonly Color SurfaceHover = Color.FromArgb(229, 233, 240);
    public static readonly Color Line = Color.FromArgb(215, 222, 227);
    public static readonly Color LineSoft = Color.FromArgb(233, 236, 241);
    public static readonly Color Blue = Color.FromArgb(0, 83, 226);
    public static readonly Color Blue2 = Color.FromArgb(46, 134, 245);
    public static readonly Color BlueSoft = Color.FromArgb(232, 240, 253);
    public static readonly Color Red = Color.FromArgb(234, 94, 86);
    public static readonly Color RedDark = Color.FromArgb(196, 64, 58);
    public static readonly Color RedSoft = Color.FromArgb(253, 236, 235);
    public static readonly Color Green = Color.FromArgb(50, 170, 112);
    public static readonly Color GreenSoft = Color.FromArgb(232, 245, 238);
    public static readonly Color Amber = Color.FromArgb(245, 156, 37);
    public static readonly Color AmberSoft = Color.FromArgb(254, 244, 231);
    public static readonly Color Dark = Color.FromArgb(21, 21, 21);
    public static readonly Color DarkHover = Color.FromArgb(54, 56, 60);

    // Segoe MDL2 Assets 图标码
    public const int GPlay = 0xE768, GStop = 0xE71A, GPause = 0xE769, GAdd = 0xE710, GEdit = 0xE70F, GDelete = 0xE74D,
        GMore = 0xE712, GGear = 0xE713, GRefresh = 0xE72C, GCheck = 0xE73E, GCancel = 0xE711, GDown = 0xE70D,
        GRight = 0xE76C, GFolderOpen = 0xE838, GDoc = 0xE8A5, GPage = 0xE7C3, GLibrary = 0xE8F1, GExpand = 0xE740,
        GTarget = 0xE81D, GCheckCircle = 0xE930, GPulse = 0xE9D9, GGrid = 0xE8A9, GVolume = 0xE767, GMute = 0xE74F,
        GMonitor = 0xE7F4, GFileApp = 0xE9F9, GChart = 0xE9D2, GWarn = 0xE7BA, GInfo = 0xE783, GOpen = 0xE8A7,
        GCopy = 0xE8C8, GShield = 0xE8C7, GSync = 0xE895, GDownload = 0xE896, GHelp = 0xE897, GGame = 0xE7FC,
        GPointer = 0xE7C9, GList = 0xE8FD, GEye = 0xE7B3, GBox = 0xE7B8, GSave = 0xE74E, GImport = 0xE8B5,
        GBack = 0xE72B, GForward = 0xE72A;

    public static readonly Font F9 = new Font("Microsoft YaHei UI", 9f);
    public static readonly Font F9B = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
    public static readonly Font F10 = new Font("Microsoft YaHei UI", 10f);
    public static readonly Font F10B = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
    public static readonly Font F105 = new Font("Microsoft YaHei UI", 10.5f);
    public static readonly Font F105B = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
    public static readonly Font F11 = new Font("Microsoft YaHei UI", 11f);
    public static readonly Font F11B = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
    public static readonly Font F12 = new Font("Microsoft YaHei UI", 12f);
    public static readonly Font F12B = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
    public static readonly Font F13B = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
    public static readonly Font F15B = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold);
    public static readonly Font F17B = new Font("Microsoft YaHei UI", 17f, FontStyle.Bold);
    public static readonly Font F22B = new Font("Microsoft YaHei UI", 22f, FontStyle.Bold);

    public static readonly Font I9 = new Font("Segoe MDL2 Assets", 9f);
    public static readonly Font I10 = new Font("Segoe MDL2 Assets", 10f);
    public static readonly Font I11 = new Font("Segoe MDL2 Assets", 11f);
    public static readonly Font I12 = new Font("Segoe MDL2 Assets", 12f);
    public static readonly Font I14 = new Font("Segoe MDL2 Assets", 14f);
    public static readonly Font I16 = new Font("Segoe MDL2 Assets", 16f);

    public static string G(int code) { return ((char)code).ToString(); }
    public static Font IconFont(float size) { return size <= 9.5f ? I9 : size <= 10.5f ? I10 : size <= 11.5f ? I11 : size <= 13f ? I12 : size <= 15f ? I14 : I16; }

    public static GraphicsPath Round(RectangleF r, float radius)
    {
        float rx = Math.Max(0.1f, Math.Min(radius, Math.Min(r.Width, r.Height) / 2f));
        float d = rx * 2f;
        GraphicsPath p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static void DrawBlob(Graphics g, RectangleF r, Color c)
    {
        using (GraphicsPath p = new GraphicsPath())
        {
            p.AddEllipse(r);
            using (PathGradientBrush pb = new PathGradientBrush(p))
            {
                pb.CenterColor = c;
                pb.SurroundColors = new Color[] { Color.FromArgb(0, c.R, c.G, c.B) };
                pb.CenterPoint = new PointF(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                g.FillPath(pb, p);
            }
        }
    }
    // 与主窗体一致的浅色渐变 + 柔和色块背景（启动动画与主窗体共用）
    public static void PaintAppBackground(Graphics g, int W, int H)
    {
        W = Math.Max(1, W); H = Math.Max(1, H);
        using (LinearGradientBrush lb = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.FromArgb(237, 239, 244), Color.FromArgb(228, 230, 237), LinearGradientMode.Vertical))
            g.FillRectangle(lb, 0, 0, W, H);
        DrawBlob(g, new RectangleF(-150, -190, 640, 640), Color.FromArgb(70, 190, 205, 240));
        DrawBlob(g, new RectangleF(-230, H - 380, 680, 580), Color.FromArgb(78, 214, 198, 233));
        DrawBlob(g, new RectangleF(W - 520, -260, 760, 560), Color.FromArgb(54, 204, 223, 227));
        DrawBlob(g, new RectangleF(W - 380, H - 300, 560, 500), Color.FromArgb(42, 236, 213, 205));
        using (Pen line = new Pen(Color.FromArgb(70, 205, 211, 221), 1f)) g.DrawLine(line, 289, 0, 289, H);
    }

    static Color GlassA(int a, int r, int g, int b) { return Color.FromArgb(Math.Max(0, Math.Min(255, a)), Math.Max(0, Math.Min(255, r)), Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, b))); }

    // 液态玻璃胶囊 / 圆钮：半透明白玻璃渐变 + 顶部镜面高光 + 亮白描边 + 柔和投影
    public static void GlassCapsule(Graphics g, RectangleF body, float radius)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 3; i >= 0; i--)
        {
            RectangleF sr = new RectangleF(body.X - i * 0.8f + 0.5f, body.Y + 2.2f + i * 0.9f, body.Width + i * 1.6f, body.Height + i * 0.5f);
            using (GraphicsPath sp = Round(sr, radius + i * 0.8f))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(6 + (3 - i) * 4, 26, 40, 78))) g.FillPath(sb, sp);
        }
        using (GraphicsPath p = Round(body, radius))
        {
            using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(body.X, body.Y - 1f, body.Width, body.Height + 2f), Color.White, Color.FromArgb(226, 233, 246), 90f))
            {
                ColorBlend cb = new ColorBlend(4);
                cb.Positions = new float[] { 0f, 0.42f, 0.72f, 1f };
                cb.Colors = new Color[] { Color.FromArgb(198, 255, 255, 255), Color.FromArgb(126, 255, 255, 255), Color.FromArgb(108, 240, 245, 252), Color.FromArgb(142, 222, 230, 243) };
                lb.InterpolationColors = cb;
                g.FillPath(lb, p);
            }
            GraphicsState st = g.Save();
            g.SetClip(p, CombineMode.Intersect);
            RectangleF topR = new RectangleF(body.X, body.Y, body.Width, body.Height * 0.55f);
            using (LinearGradientBrush hl = new LinearGradientBrush(topR, Color.FromArgb(135, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
                g.FillRectangle(hl, topR);
            RectangleF botR = new RectangleF(body.X, body.Bottom - body.Height * 0.35f, body.Width, body.Height * 0.35f + 1f);
            using (LinearGradientBrush sh = new LinearGradientBrush(botR, Color.FromArgb(0, 116, 136, 172), Color.FromArgb(36, 116, 136, 172), 90f))
                g.FillRectangle(sh, botR);
            g.Restore(st);
            using (LinearGradientBrush rb = new LinearGradientBrush(new RectangleF(body.X, body.Y - 1f, body.Width, body.Height + 2f), Color.FromArgb(252, 255, 255, 255), Color.FromArgb(206, 196, 208, 230), 90f))
            using (Pen pen = new Pen(rb, 1.5f)) g.DrawPath(pen, p);
            using (GraphicsPath ip = Round(new RectangleF(body.X + 1.3f, body.Y + 1.3f, body.Width - 2.6f, body.Height - 2.6f), Math.Max(1f, radius - 1.3f)))
            using (Pen ipen = new Pen(Color.FromArgb(95, 255, 255, 255), 1f)) g.DrawPath(ipen, ip);
        }
    }

    public static void GlassCircle(Graphics g, RectangleF body, int state)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        for (int i = 3; i >= 0; i--)
        {
            RectangleF sr = new RectangleF(body.X - i * 0.7f + 0.5f, body.Y + 2f + i * 0.8f, body.Width + i * 1.4f, body.Height + i * 1.4f);
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(6 + (3 - i) * 4, 26, 40, 78))) g.FillEllipse(sb, sr);
        }
        int add = state == 1 ? 26 : state == 2 ? -20 : 0;
        using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(body.X, body.Y - 1f, body.Width, body.Height + 2f), Color.White, Color.FromArgb(226, 233, 246), 90f))
        {
            ColorBlend cb = new ColorBlend(4);
            cb.Positions = new float[] { 0f, 0.42f, 0.72f, 1f };
            cb.Colors = new Color[] { GlassA(200 + add, 255, 255, 255), GlassA(140 + add, 255, 255, 255), GlassA(118 + add, 240, 245, 252), GlassA(154 + add, 220, 229, 243) };
            lb.InterpolationColors = cb;
            g.FillEllipse(lb, body);
        }
        GraphicsState st = g.Save();
        using (GraphicsPath cp = new GraphicsPath()) { cp.AddEllipse(body); g.SetClip(cp, CombineMode.Intersect); }
        RectangleF hl = new RectangleF(body.X + body.Width * 0.12f, body.Y + body.Height * 0.05f, body.Width * 0.62f, body.Height * 0.4f);
        using (LinearGradientBrush hb = new LinearGradientBrush(new RectangleF(body.X, body.Y, body.Width, body.Height * 0.55f), Color.FromArgb(150, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90f))
            g.FillEllipse(hb, hl);
        RectangleF sb2 = new RectangleF(body.X, body.Bottom - body.Height * 0.32f, body.Width, body.Height * 0.4f);
        using (LinearGradientBrush sh = new LinearGradientBrush(sb2, Color.FromArgb(0, 110, 130, 168), Color.FromArgb(34, 110, 130, 168), 90f))
            g.FillEllipse(sh, sb2);
        g.Restore(st);
        using (LinearGradientBrush rb = new LinearGradientBrush(new RectangleF(body.X, body.Y - 1f, body.Width, body.Height + 2f), Color.FromArgb(252, 255, 255, 255), Color.FromArgb(206, 196, 208, 230), 90f))
        using (Pen pen = new Pen(rb, 1.5f)) g.DrawEllipse(pen, body);
        using (Pen ip = new Pen(Color.FromArgb(90, 255, 255, 255), 1f)) g.DrawEllipse(ip, body.X + 1.4f, body.Y + 1.4f, body.Width - 2.8f, body.Height - 2.8f);
    }
    public static void FillRound(Graphics g, RectangleF r, float radius, Color c)
    {
        using (GraphicsPath p = Round(r, radius)) using (SolidBrush b = new SolidBrush(c)) g.FillPath(b, p);
    }
    public static void StrokeRound(Graphics g, RectangleF r, float radius, Color c, float w)
    {
        using (GraphicsPath p = Round(r, radius)) using (Pen pen = new Pen(c, w)) g.DrawPath(pen, p);
    }
    public static void TextCenter(Graphics g, string s, Font f, Rectangle r, Color c)
    {
        TextRenderer.DrawText(g, s ?? "", f, r, c, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
    public static void TextLeft(Graphics g, string s, Font f, Rectangle r, Color c)
    {
        TextRenderer.DrawText(g, s ?? "", f, r, c, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
    public static void TextRight(Graphics g, string s, Font f, Rectangle r, Color c)
    {
        TextRenderer.DrawText(g, s ?? "", f, r, c, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
    }
    public static Color Blend(Color a, Color b, double t)
    {
        return Color.FromArgb((int)Math.Round(a.R + (b.R - a.R) * t), (int)Math.Round(a.G + (b.G - a.G) * t), (int)Math.Round(a.B + (b.B - a.B) * t));
    }
}

enum MhButtonKind { Soft, White, Dark, Blue, Ghost, Danger, DangerSoft, GreenSoft }

class MhButton : Control
{
    public MhButtonKind Kind = MhButtonKind.Soft;
    public string Glyph = "";
    public float GlyphSize = 10f;
    public bool Selected = false;
    bool hover, down;

    public MhButton()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent; Cursor = Cursors.Hand; Font = Mh.F105; TabStop = false;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        float rad = r.Height / 2f;
        Color fill, border = Color.Transparent, fore = Mh.Text;
        switch (Kind)
        {
            case MhButtonKind.Dark: fill = down ? Mh.Dark : hover ? Mh.DarkHover : Mh.Dark; fore = Color.White; break;
            case MhButtonKind.Blue: fill = down ? Color.FromArgb(0, 70, 190) : hover ? Color.FromArgb(10, 95, 239) : Mh.Blue; fore = Color.White; break;
            case MhButtonKind.White: fill = down ? Mh.Surface : Color.White; border = hover ? Mh.Blue : Mh.Line; fore = hover ? Mh.Blue : Mh.Text; break;
            case MhButtonKind.Ghost: fill = down ? Color.FromArgb(224, 228, 235) : hover ? Color.FromArgb(233, 236, 242) : Color.FromArgb(238, 240, 245); fore = Mh.Text; break;
            case MhButtonKind.Danger: fill = down ? Color.FromArgb(180, 56, 50) : hover ? Color.FromArgb(221, 78, 69) : Mh.Red; fore = Color.White; break;
            case MhButtonKind.DangerSoft: fill = down ? Color.FromArgb(249, 221, 218) : hover ? Color.FromArgb(251, 228, 226) : Mh.RedSoft; fore = Mh.RedDark; break;
            case MhButtonKind.GreenSoft: fill = hover ? Color.FromArgb(220, 240, 229) : Mh.GreenSoft; fore = Color.FromArgb(32, 130, 83); break;
            default:
                if (Selected) { fill = hover ? Color.FromArgb(42, 44, 48) : Mh.Dark; fore = Color.White; }
                else { fill = down ? Color.FromArgb(210, 216, 226) : hover ? Color.FromArgb(216, 221, 230) : Color.FromArgb(224, 228, 236); fore = Mh.Text; }
                break;
        }
        if (!Enabled) fore = Color.FromArgb(178, 183, 192);
        using (GraphicsPath path = Mh.Round(r, rad))
        {
            using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
            if (border != Color.Transparent) using (Pen p = new Pen(border, 1f)) g.DrawPath(p, path);
        }
        string text = Text ?? "";
        if (Glyph.Length > 0 && text.Length > 0)
        {
            Size gs = TextRenderer.MeasureText(g, Glyph, Mh.IconFont(GlyphSize), new Size(200, 40), TextFormatFlags.NoPadding);
            Size ts = TextRenderer.MeasureText(g, text, Font, new Size(400, 40), TextFormatFlags.NoPadding);
            int total = gs.Width + 6 + ts.Width;
            int x = Math.Max(4, (Width - total) / 2);
            TextRenderer.DrawText(g, Glyph, Mh.IconFont(GlyphSize), new Rectangle(x, 0, gs.Width + 2, Height), fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, text, Font, new Rectangle(x + gs.Width + 6, 0, Math.Max(10, Width - x - gs.Width - 10), Height), fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
        else if (Glyph.Length > 0)
        {
            TextRenderer.DrawText(g, Glyph, Mh.IconFont(GlyphSize), new Rectangle(0, 0, Width, Height), fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        else
        {
            TextRenderer.DrawText(g, text, Font, new Rectangle(8, 0, Math.Max(8, Width - 16), Height), fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }
    }
}

class MhCircleButton : Control
{
    public string Glyph = "";
    public int WinKind = 0;   // 1 最小化 2 最大化 3 还原 4 关闭
    public Color BaseFill = Color.FromArgb(237, 239, 244);
    public Color HoverFill = Color.FromArgb(223, 227, 235);
    public Color IconColor = Mh.Text;
    public float GlyphSize = 11f;
    public bool ShowFill = true;
    public int GlassStyle = 0;   // 0 旧实心圆；1 胶囊内工具按钮（悬停玻璃泡）；2 独立玻璃圆钮
    public Bitmap Image;         // 玻璃圆内显示的图形（应用图标）
    bool hover, down;

    public MhCircleButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand; TabStop = false;
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

    void DrawWinGlyph(Graphics g, float cx, float cy, Color ink)
    {
        if (WinKind == 1)
        {
            using (Pen p = new Pen(ink, 1.7f)) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawLine(p, cx - 6.2f, cy, cx + 6.2f, cy); }
        }
        else if (WinKind == 2)
        {
            using (GraphicsPath sp = Mh.Round(new RectangleF(cx - 5.6f, cy - 5.6f, 11.2f, 11.2f), 2.2f))
            using (Pen p = new Pen(ink, 1.55f)) g.DrawPath(p, sp);
        }
        else if (WinKind == 3)
        {
            using (GraphicsPath sp = Mh.Round(new RectangleF(cx - 6.2f, cy - 2.6f, 9f, 9f), 2f))
            using (Pen p = new Pen(ink, 1.5f)) g.DrawPath(p, sp);
            using (Pen p = new Pen(ink, 1.5f))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                g.DrawLines(p, new PointF[] { new PointF(cx - 3.6f, cy - 2.6f), new PointF(cx - 3.6f, cy - 5.4f), new PointF(cx + 4.2f, cy - 5.4f), new PointF(cx + 4.2f, cy + 2.2f), new PointF(cx + 2.8f, cy + 2.2f) });
            }
        }
        else if (WinKind == 4)
        {
            using (Pen p = new Pen(ink, 1.6f)) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawLine(p, cx - 5.4f, cy - 5.4f, cx + 5.4f, cy + 5.4f); g.DrawLine(p, cx + 5.4f, cy - 5.4f, cx - 5.4f, cy + 5.4f); }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (GlassStyle == 2)
        {
            float d = Math.Min(Width - 2f, Height - 5f);
            RectangleF body = new RectangleF((Width - d) / 2f, 1f, d, d);
            Mh.GlassCircle(g, body, down ? 2 : hover ? 1 : 0);
            if (WinKind == 4 && (hover || down))
            {
                using (GraphicsPath cp = new GraphicsPath())
                {
                    cp.AddEllipse(body.X + 1f, body.Y + 1f, body.Width - 2f, body.Height - 2f);
                    using (SolidBrush rb = new SolidBrush(Color.FromArgb(down ? 195 : 150, 250, 88, 76))) g.FillPath(rb, cp);
                }
            }
            Color ink = (WinKind == 4 && (hover || down)) ? Color.White : IconColor;
            float cx = body.X + body.Width / 2f, cy = body.Y + body.Height / 2f;
            if (Image != null)
            {
                float isz = body.Width * 0.68f;
                RectangleF ir = new RectangleF(body.X + (body.Width - isz) / 2f, body.Y + (body.Height - isz) / 2f, isz, isz);
                InterpolationMode oldIm = g.InterpolationMode; PixelOffsetMode oldPo = g.PixelOffsetMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(Image, ir);
                g.InterpolationMode = oldIm; g.PixelOffsetMode = oldPo;
            }
            else if (WinKind != 0) DrawWinGlyph(g, cx, cy, ink);
            else
                TextRenderer.DrawText(g, Glyph, Mh.IconFont(GlyphSize), new Rectangle((int)body.X, (int)body.Y, (int)body.Width, (int)body.Height), ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return;
        }
        if (GlassStyle == 1)
        {
            if (hover || down)
            {
                RectangleF body = new RectangleF(2f, 1.2f, Width - 4f, Width - 4f);
                Mh.GlassCircle(g, body, down ? 2 : 1);
            }
            Color ink = down ? Color.FromArgb(20, 24, 30) : hover ? Color.FromArgb(18, 22, 28) : IconColor;
            TextRenderer.DrawText(g, Glyph, Mh.IconFont(GlyphSize), new Rectangle(0, 0, Width, Height), ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            return;
        }
        Color fill = down ? (WinKind == 4 ? Color.FromArgb(200, 62, 54) : HoverFill) : hover ? (WinKind == 4 ? Mh.Red : HoverFill) : BaseFill;
        using (SolidBrush b = new SolidBrush(fill)) g.FillEllipse(b, 0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color ink2 = (hover && (WinKind == 4)) ? Color.White : IconColor;
        float cx2 = Width / 2f, cy2 = Height / 2f;
        if (WinKind != 0) DrawWinGlyph(g, cx2, cy2, ink2);
        else TextRenderer.DrawText(g, Glyph, Mh.IconFont(GlyphSize), new Rectangle(0, 0, Width, Height), ink2, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
    }
}

class MhCard : Panel
{
    public string Title = "";
    public string Note = "";
    public MhCard()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }
    public void SetTitle(string title, string note = "")
    {
        Title = title ?? ""; Note = note ?? ""; Invalidate();
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        // 底部柔和阴影
        using (GraphicsPath sp = Mh.Round(new RectangleF(1f, 2.5f, Width - 2f, Height - 2.5f), 18f))
        using (SolidBrush sb = new SolidBrush(Color.FromArgb(18, 60, 70, 95))) e.Graphics.FillPath(sb, sp);
        using (GraphicsPath p = Mh.Round(r, 18f)) using (SolidBrush b = new SolidBrush(Color.White)) e.Graphics.FillPath(b, p);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using (GraphicsPath p = Mh.Round(r, 18f)) using (Pen pen = new Pen(Color.FromArgb(16, 30, 45, 80), 1f)) e.Graphics.DrawPath(pen, p);
        if (Title.Length > 0)
            Mh.TextLeft(e.Graphics, Title, Mh.F12B, new Rectangle(26, 16, Math.Max(60, Width - 52 - (Note.Length > 0 ? 130 : 0)), 28), Mh.Text);
        if (Note.Length > 0)
            Mh.TextRight(e.Graphics, Note, Mh.F9, new Rectangle(Width - 26 - 140, 18, 140, 24), Mh.Muted);
    }
}

class MhToggleRow : Control
{
    public string Title = "", Desc = "", Glyph = "";
    public bool Checked = false;
    public bool ShowGlyph = true;
    public Color Surface = Color.White;
    bool hover;
    public event EventHandler CheckedChanged;

    public MhToggleRow()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Cursor = Cursors.Hand; Height = 60;
    }
    public void SetChecked(bool v, bool raise)
    {
        if (Checked == v) return;
        Checked = v; Invalidate();
        if (raise && CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Enabled) { Checked = !Checked; Invalidate(); if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); }
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush b = new SolidBrush(hover ? Color.FromArgb(250, 251, 253) : Surface)) g.FillRectangle(b, ClientRectangle);
        int tx = 0;
        if (ShowGlyph)
        {
            Mh.FillRound(g, new RectangleF(2, (Height - 36) / 2f, 36, 36), 10f, Mh.Surface);
            Mh.TextCenter(g, Mh.G(Glyph.Length > 0 ? Glyph[0] : (char)Mh.GGear), Mh.I11, new Rectangle(2, (Height - 36) / 2, 36, 36), Mh.Text);
            tx = 48;
        }
        Mh.TextLeft(g, Title, Mh.F105B, new Rectangle(tx, Height / 2 - 19, Width - tx - 64, 20), Enabled ? Mh.Text : Mh.Faint);
        Mh.TextLeft(g, Desc, Mh.F9, new Rectangle(tx, Height / 2 + 1, Width - tx - 64, 18), Mh.Muted);
        // 开关
        int sw = 46, sh = 26;
        int sx = Width - sw - 2, sy = (Height - sh) / 2;
        RectangleF track = new RectangleF(sx, sy, sw, sh);
        Color trackColor = Checked ? (hover ? Color.FromArgb(40, 42, 46) : Mh.Dark) : (hover ? Color.FromArgb(196, 202, 212) : Color.FromArgb(207, 213, 222));
        using (SolidBrush b = new SolidBrush(trackColor)) using (GraphicsPath p = Mh.Round(track, sh / 2f)) g.FillPath(b, p);
        float kx = Checked ? sx + sw - sh + 2 : sx + 2;
        using (SolidBrush shb = new SolidBrush(Color.FromArgb(26, 20, 30, 50))) g.FillEllipse(shb, kx, sy + 3.5f, sh - 4, sh - 4);
        using (SolidBrush kb = new SolidBrush(Color.White)) g.FillEllipse(kb, kx, sy + 2, sh - 4, sh - 4);
    }
}

class MhSliderRow : Control
{
    public string Title = "", Desc = "", Suffix = "", ZeroLabel = "";
    public int Min = 0, Max = 100, Step = 1, Value = 0;
    public bool ShowValue = true;
    bool dragging, hover, dragChanged;
    public event EventHandler ValueChanged;
    public event EventHandler ValueCommitted;

    public MhSliderRow()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Color.White; Height = 62; TabStop = false;
        Cursor = Cursors.Hand;
    }
    public void SetValue(int v, bool raise)
    {
        v = Math.Max(Min, Math.Min(Max, v));
        if (Step > 1) v = (int)Math.Round((double)(v - Min) / Step) * Step + Min;
        v = Math.Max(Min, Math.Min(Max, v));
        if (Value == v) return;
        Value = v; Invalidate();
        if (raise && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
    }
    RectangleF TrackRect()
    {
        float right = ShowValue ? 74f : 6f;
        return new RectangleF(2f, Height - 18f, Math.Max(40f, Width - right - 4f), 8f);
    }
    int ValueAt(int x)
    {
        RectangleF t = TrackRect();
        double ratio = (x - t.X) / Math.Max(1f, t.Width);
        ratio = Math.Max(0, Math.Min(1, ratio));
        int v = Min + (int)Math.Round((Max - Min) * ratio);
        if (Step > 1) v = (int)Math.Round((double)(v - Min) / Step) * Step + Min;
        return Math.Max(Min, Math.Min(Max, v));
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    void RaiseCommitted()
    {
        if (ValueCommitted != null) ValueCommitted(this, EventArgs.Empty);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Enabled)
        {
            Focus(); dragging = true; dragChanged = false; Capture = true;
            int before = Value;
            SetValue(ValueAt(e.X), true);
            dragChanged = Value != before;
        }
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (dragging)
        {
            int before = Value;
            SetValue(ValueAt(e.X), true);
            if (Value != before) dragChanged = true;
        }
        base.OnMouseMove(e);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool committed = dragChanged;
        dragging = false; dragChanged = false; Capture = false;
        if (committed) RaiseCommitted();
        base.OnMouseUp(e);
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int mult = (ModifierKeys & Keys.Shift) != 0 ? 10 : 1;
        int before = Value;
        SetValue(Value + (e.Delta > 0 ? Step : -Step) * mult, true);
        if (Value != before) RaiseCommitted();
        base.OnMouseWheel(e);
    }
    protected override bool IsInputKey(Keys keyData) { return keyData == Keys.Left || keyData == Keys.Right || base.IsInputKey(keyData); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int mult = e.Shift ? 10 : 1;
        int before = Value;
        if (e.KeyCode == Keys.Left) { SetValue(Value - Step * mult, true); e.Handled = true; }
        else if (e.KeyCode == Keys.Right) { SetValue(Value + Step * mult, true); e.Handled = true; }
        if (Value != before) RaiseCommitted();
        base.OnKeyDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush bg = new SolidBrush(Color.White)) g.FillRectangle(bg, ClientRectangle);
        bool hasDesc = Desc.Length > 0;
        Mh.TextLeft(g, Title, Mh.F105B, new Rectangle(0, hasDesc ? 0 : 2, Width - 4, 22), Enabled ? Mh.Text : Mh.Faint);
        if (hasDesc) Mh.TextLeft(g, Desc, Mh.F9, new Rectangle(0, 20, Width - 4, 18), Mh.Muted);
        RectangleF t = TrackRect();
        using (GraphicsPath p = Mh.Round(t, 4f)) using (SolidBrush b = new SolidBrush(Color.FromArgb(229, 233, 240))) g.FillPath(b, p);
        double ratio = (double)(Value - Min) / Math.Max(1, Max - Min);
        float fx = t.X + (float)(t.Width * ratio);
        if (fx > t.X + 0.5f)
        {
            RectangleF fill = new RectangleF(t.X, t.Y, Math.Max(8f, fx - t.X), t.Height);
            using (GraphicsPath p = Mh.Round(fill, 4f))
            using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(t.X - 1, t.Y - 1, Math.Max(10f, fx - t.X + 2), t.Height + 2), Color.FromArgb(148, 154, 164), Color.FromArgb(21, 21, 21), LinearGradientMode.Horizontal))
                g.FillPath(lb, p);
        }
        float kr = 9f;
        float kx = Math.Max(t.X + kr, Math.Min(t.X + t.Width - kr, fx));
        float ky = t.Y + t.Height / 2f;
        using (SolidBrush shb = new SolidBrush(Color.FromArgb(30, 0, 0, 0))) g.FillEllipse(shb, kx - kr + 0.5f, ky - kr + 1.5f, kr * 2, kr * 2);
        using (SolidBrush wb = new SolidBrush(Color.White)) g.FillEllipse(wb, kx - kr - 2.5f, ky - kr - 2.5f, kr * 2 + 5, kr * 2 + 5);
        using (SolidBrush kb = new SolidBrush(Enabled ? (hover || dragging ? Color.FromArgb(45, 48, 54) : Mh.Dark) : Color.FromArgb(176, 182, 192))) g.FillEllipse(kb, kx - kr, ky - kr, kr * 2, kr * 2);
        if (ShowValue)
        {
            Rectangle vr = new Rectangle(Width - 74, Height - 34, 72, 30);
            string vs = (Value == 0 && !string.IsNullOrEmpty(ZeroLabel))
                ? ZeroLabel
                : Value + (Suffix.Length > 0 ? " " + Suffix : "");
            Mh.TextRight(g, vs, Mh.F11B, vr, Enabled ? Mh.Text : Mh.Faint);
        }
    }
}

class MhStepper : Control
{
    public string Title = "", Suffix = "";
    public int Min = 0, Max = 100, Step = 1, Value = 0;
    public int LabelWidth = 84;
    bool hoverMinus, hoverPlus, downMinus, downPlus;
    public event EventHandler ValueChanged;

    public MhStepper()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Height = 40; TabStop = false;
    }
    public void SetValue(int v, bool raise)
    {
        v = Math.Max(Min, Math.Min(Max, v));
        if (Step > 1) v = (int)Math.Round((double)(v - Min) / Step) * Step + Min;
        v = Math.Max(Min, Math.Min(Max, v));
        if (Value == v) return;
        Value = v; Invalidate();
        if (raise && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
    }
    void Buttons(out Rectangle minus, out Rectangle plus, out Rectangle value)
    {
        int bw = 26;
        plus = new Rectangle(Width - bw - 2, (Height - bw) / 2, bw, bw);
        minus = new Rectangle(LabelWidth, (Height - bw) / 2, bw, bw);
        value = new Rectangle(minus.Right, 0, Math.Max(30, plus.Left - minus.Right), Height);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        Rectangle m, p, v; Buttons(out m, out p, out v);
        bool hm = m.Contains(e.Location), hp = p.Contains(e.Location);
        if (hm != hoverMinus || hp != hoverPlus) { hoverMinus = hm; hoverPlus = hp; Invalidate(); Cursor = (hm || hp) ? Cursors.Hand : Cursors.Default; }
        base.OnMouseMove(e);
    }
    protected override void OnMouseLeave(EventArgs e) { hoverMinus = hoverPlus = downMinus = downPlus = false; Cursor = Cursors.Default; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            Rectangle m, p, v; Buttons(out m, out p, out v);
            if (m.Contains(e.Location)) { downMinus = true; SetValue(Value - Step, true); Invalidate(); }
            else if (p.Contains(e.Location)) { downPlus = true; SetValue(Value + Step, true); Invalidate(); }
        }
        base.OnMouseDown(e);
    }
    protected override void OnMouseUp(MouseEventArgs e) { downMinus = downPlus = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int mult = (ModifierKeys & Keys.Shift) != 0 ? 10 : 1;
        SetValue(Value + (e.Delta > 0 ? Step : -Step) * mult, true);
        base.OnMouseWheel(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush bg = new SolidBrush(Color.White)) g.FillRectangle(bg, ClientRectangle);
        Mh.TextLeft(g, Title, Mh.F105, new Rectangle(0, 0, LabelWidth - 6, Height), Enabled ? Mh.Text2 : Mh.Faint);
        Rectangle m, p, v; Buttons(out m, out p, out v);
        for (int i = 0; i < 2; i++)
        {
            Rectangle r = i == 0 ? m : p;
            bool disabled = i == 0 ? Value <= Min : Value >= Max;
            bool hov = i == 0 ? hoverMinus : hoverPlus;
            bool dnw = i == 0 ? downMinus : downPlus;
            Color fill = disabled ? Color.FromArgb(246, 247, 249) : dnw ? Color.FromArgb(206, 212, 222) : hov ? Color.FromArgb(222, 227, 235) : Mh.Surface;
            using (SolidBrush b = new SolidBrush(fill)) g.FillEllipse(b, r.X, r.Y, r.Width - 1, r.Height - 1);
            Color ink = disabled ? Color.FromArgb(190, 195, 203) : Mh.Text;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            using (Pen pen = new Pen(ink, 1.5f))
            {
                g.DrawLine(pen, cx - 4.5f, cy, cx + 4.5f, cy);
                if (i == 1) g.DrawLine(pen, cx, cy - 4.5f, cx, cy + 4.5f);
            }
        }
        string vs = Value + (Suffix.Length > 0 ? Suffix : "");
        Mh.TextCenter(g, vs, Mh.F10B, v, Enabled ? Mh.Text : Mh.Faint);
    }
}

class MhSegmented : Control
{
    public string[] Options = new string[0];
    public int SelectedIndex = 0;
    int hoverIndex = -1;
    public event EventHandler SelectedIndexChanged;

    public MhSegmented()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Height = 40; Cursor = Cursors.Hand;
    }
    public void SetSelected(int idx, bool raise)
    {
        idx = Math.Max(-1, Math.Min(Options.Length - 1, idx));
        if (SelectedIndex == idx) return;
        SelectedIndex = idx; Invalidate();
        if (raise && SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
    }
    int IndexAt(int x)
    {
        if (Options.Length == 0) return -1;
        float itemW = (Width - 8f) / Options.Length;
        int idx = (int)((x - 4f) / itemW);
        return Math.Max(0, Math.Min(Options.Length - 1, idx));
    }
    protected override void OnMouseMove(MouseEventArgs e) { int h = IndexAt(e.X); if (h != hoverIndex) { hoverIndex = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hoverIndex = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) SetSelected(IndexAt(e.X), true);
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush bg = new SolidBrush(Color.White)) g.FillRectangle(bg, ClientRectangle);
        Mh.FillRound(g, new RectangleF(0, 0, Width, Height - 1), (Height - 1) / 2f, Mh.Surface);
        if (Options.Length == 0) return;
        float itemW = (Width - 8f) / Options.Length;
        for (int i = 0; i < Options.Length; i++)
        {
            RectangleF r = new RectangleF(4f + i * itemW, 4f, itemW, Height - 9f);
            if (i == SelectedIndex)
            {
                using (GraphicsPath sp = Mh.Round(new RectangleF(r.X, r.Y + 1.5f, r.Width, r.Height), r.Height / 2f)) using (SolidBrush sb = new SolidBrush(Color.FromArgb(24, 40, 60, 100))) g.FillPath(sb, sp);
                Mh.FillRound(g, r, r.Height / 2f, Color.White);
                Mh.StrokeRound(g, r, r.Height / 2f, Color.FromArgb(228, 232, 238), 1f);
                Mh.TextCenter(g, Options[i], Mh.F105B, new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height), Mh.Text);
            }
            else
            {
                if (i == hoverIndex) Mh.FillRound(g, r, r.Height / 2f, Color.FromArgb(235, 238, 243));
                Mh.TextCenter(g, Options[i], Mh.F10, new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height), Mh.Text2);
            }
        }
    }
}

class MhModeTiles : Control
{
    public string[] Titles = new string[0];
    public string[] Descs = new string[0];
    public int SelectedIndex = 0;
    int hoverIndex = -1;
    public event EventHandler SelectedIndexChanged;

    public MhModeTiles()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Height = 140; Cursor = Cursors.Hand;
    }
    public void SetSelected(int idx, bool raise)
    {
        idx = Math.Max(-1, Math.Min(Titles.Length - 1, idx));
        if (SelectedIndex == idx) return;
        SelectedIndex = idx; Invalidate();
        if (raise && SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
    }
    int IndexAt(int x)
    {
        int n = Titles.Length; if (n == 0) return -1;
        float pad = 6f, gap = 4f; float itemW = (Width - pad * 2 - gap * (n - 1)) / n;
        int idx = (int)((x - pad) / (itemW + gap));
        return Math.Max(0, Math.Min(n - 1, idx));
    }
    protected override void OnMouseMove(MouseEventArgs e) { int h = IndexAt(e.X); if (h != hoverIndex) { hoverIndex = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hoverIndex = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) SetSelected(IndexAt(e.X), true);
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush bg = new SolidBrush(Color.White)) g.FillRectangle(bg, ClientRectangle);
        Mh.FillRound(g, new RectangleF(0, 0, Width, Height - 1), 14f, Color.FromArgb(242, 243, 247));
        int n = Titles.Length; if (n == 0) return;
        float pad = 6f, gap = 4f; float itemW = (Width - pad * 2 - gap * (n - 1)) / n;
        for (int i = 0; i < n; i++)
        {
            RectangleF r = new RectangleF(pad + i * (itemW + gap), pad, itemW, Height - 2 * pad - 1);
            if (i == SelectedIndex)
            {
                using (GraphicsPath sp = Mh.Round(new RectangleF(r.X, r.Y + 2f, r.Width, r.Height), 10f)) using (SolidBrush sb = new SolidBrush(Color.FromArgb(36, 20, 40, 90))) g.FillPath(sb, sp);
                using (GraphicsPath p = Mh.Round(r, 10f))
                using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4), Color.FromArgb(18, 66, 196), Color.FromArgb(62, 146, 250), LinearGradientMode.ForwardDiagonal))
                    g.FillPath(lb, p);
                Mh.TextLeft(g, Titles[i], Mh.F105B, new Rectangle((int)r.X + 14, (int)r.Y + 10, (int)r.Width - 24, 22), Color.White);
                string[] lines = (Descs.Length > i ? Descs[i] : "").Split('\n');
                for (int k = 0; k < lines.Length && k < 3; k++)
                    Mh.TextLeft(g, lines[k], Mh.F9, new Rectangle((int)r.X + 14, (int)r.Y + 34 + k * 17, (int)r.Width - 24, 18), Color.FromArgb(226, 236, 255));
            }
            else
            {
                if (i == hoverIndex) Mh.FillRound(g, r, 10f, Color.FromArgb(233, 236, 242));
                Mh.TextLeft(g, Titles[i], Mh.F105B, new Rectangle((int)r.X + 14, (int)r.Y + 10, (int)r.Width - 24, 22), Mh.Text);
                string[] lines = (Descs.Length > i ? Descs[i] : "").Split('\n');
                for (int k = 0; k < lines.Length && k < 3; k++)
                    Mh.TextLeft(g, lines[k], Mh.F9, new Rectangle((int)r.X + 14, (int)r.Y + 34 + k * 17, (int)r.Width - 24, 18), Mh.Muted);
            }
        }
    }
}

class MhFileField : Control
{
    public string FilePath = "";
    public string Placeholder = "点击选择音效文件";
    bool hover;
    public event EventHandler BrowseRequested;

    public MhFileField()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Height = 46; Cursor = Cursors.Hand;
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && BrowseRequested != null) BrowseRequested(this, EventArgs.Empty);
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush bg = new SolidBrush(Color.White)) g.FillRectangle(bg, ClientRectangle);
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Mh.FillRound(g, r, 12f, hover ? Color.FromArgb(235, 239, 245) : Mh.Surface);
        Mh.TextCenter(g, Mh.G(Mh.GDoc), Mh.I12, new Rectangle(8, 0, 28, Height), hover ? Mh.Blue : Mh.Text2);
        string name = "", dir = "";
        if (!string.IsNullOrEmpty(FilePath))
        {
            try { name = System.IO.Path.GetFileName(FilePath); dir = System.IO.Path.GetDirectoryName(FilePath); } catch { name = FilePath; dir = ""; }
        }
        if (name.Length == 0)
        {
            Mh.TextLeft(g, Placeholder, Mh.F10, new Rectangle(38, 0, Width - 70, Height), Mh.Faint);
        }
        else
        {
            Mh.TextLeft(g, name, Mh.F105B, new Rectangle(38, 5, Width - 70, 20), hover ? Mh.Blue : Mh.Text);
            Mh.TextLeft(g, dir, Mh.F9, new Rectangle(38, 23, Width - 70, 18), Mh.Muted);
        }
        Mh.TextCenter(g, Mh.G(Mh.GRight), Mh.I9, new Rectangle(Width - 28, 0, 24, Height), Mh.Faint);
    }
}

class MhInfoRow : Control
{
    public string Glyph = "", Title = "", Value = "";
    public Color ValueColor = Mh.Text;
    public bool Dot = false;
    public Color DotColor = Mh.Green;

    public MhInfoRow()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Height = 48;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush bg = new SolidBrush(Color.White)) g.FillRectangle(bg, ClientRectangle);
        Mh.FillRound(g, new RectangleF(0, (Height - 32) / 2f, 32, 32), 9f, Mh.Surface);
        Mh.TextCenter(g, Mh.G(Glyph.Length > 0 ? Glyph[0] : (char)Mh.GInfo), Mh.I10, new Rectangle(0, (Height - 32) / 2, 32, 32), Mh.Text2);
        int tx = 44;
        Mh.TextLeft(g, Title, Mh.F9, new Rectangle(tx, 4, Math.Max(40, Width - tx - 4), 18), Mh.Muted);
        int vx = tx;
        if (Dot)
        {
            using (SolidBrush b = new SolidBrush(DotColor)) g.FillEllipse(b, tx, Height - 22, 8, 8);
            vx = tx + 14;
        }
        Mh.TextLeft(g, Value, Mh.F105, new Rectangle(vx, 21, Math.Max(40, Width - vx - 4), 22), ValueColor);
    }
}

class MhHLine : Control
{
    public Color LineColor = Mh.LineSoft;
    public MhHLine()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Height = 1;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        using (SolidBrush b = new SolidBrush(LineColor)) e.Graphics.FillRectangle(b, 0, 0, Width, 1);
    }
}

class MhSchemeItem : Control
{
    public string SchemeName = "", Sub = "";
    public bool Active = false;
    bool hover, menuHover;
    public event EventHandler Activate, MenuClick;

    public MhSchemeItem()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent; Height = 48; Cursor = Cursors.Hand;
    }
    Rectangle MenuRect() { return new Rectangle(Width - 36, (Height - 30) / 2, 30, 30); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool mh = MenuRect().Contains(e.Location);
        if (mh != menuHover) { menuHover = mh; Invalidate(); }
        base.OnMouseMove(e);
    }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; menuHover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            if (MenuRect().Contains(e.Location)) { if (MenuClick != null) MenuClick(this, EventArgs.Empty); }
            else if (Activate != null) Activate(this, EventArgs.Empty);
        }
        base.OnMouseDown(e);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        if (Active)
        {
            using (GraphicsPath sp = Mh.Round(new RectangleF(1f, 2f, Width - 2f, Height - 2f), 14f)) using (SolidBrush sb = new SolidBrush(Color.FromArgb(26, 40, 60, 100))) g.FillPath(sb, sp);
            using (GraphicsPath p = Mh.Round(r, 14f)) using (SolidBrush b = new SolidBrush(Color.White)) g.FillPath(b, p);
            Mh.StrokeRound(g, r, 14f, Color.FromArgb(212, 220, 232), 1f);
        }
        else
        {
            Mh.FillRound(g, r, 14f, hover ? Color.FromArgb(238, 240, 245) : Color.FromArgb(228, 232, 239));
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Mh.TextCenter(g, Mh.G(Mh.GLibrary), Active ? Mh.I11 : Mh.I10, new Rectangle(12, 0, 28, Height), Active ? Mh.Blue : Mh.Text2);
        Mh.TextLeft(g, SchemeName, Active ? Mh.F105B : Mh.F105, new Rectangle(42, 0, Width - 42 - 40, Height), Mh.Text);
        Rectangle mr = MenuRect();
        if (menuHover) Mh.FillRound(g, new RectangleF(mr.X, mr.Y, mr.Width, mr.Height), 15f, Color.FromArgb(232, 235, 241));
        Mh.TextCenter(g, Mh.G(Mh.GMore), Mh.I9, mr, Mh.Muted);
    }
}

// 顶部浮动提示气泡（M HUB 的“检测到最新版”同款）
class MhPackTile : Control
{
    public string GameName = "";
    public bool Active = false;
    public object Pack;
    bool hover;
    public event EventHandler Activate;

    public MhPackTile()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Cursor = Cursors.Hand; Height = 44; TabStop = false;
    }
    public void SetActive(bool v) { if (Active == v) return; Active = v; Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Activate != null) Activate(this, EventArgs.Empty);
        base.OnMouseDown(e);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Color fill = Active ? (hover ? Color.FromArgb(10, 95, 239) : Mh.Blue)
                            : (hover ? Color.FromArgb(225, 230, 240) : Color.FromArgb(241, 243, 247));
        using (GraphicsPath path = Mh.Round(r, 12f))
        using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Mh.TextCenter(g, GameName, Active ? Mh.F10B : Mh.F10, new Rectangle(8, 0, Math.Max(10, Width - 16), Height), Active ? Color.White : Mh.Text);
    }
}

class MhNameItem : Control
{
    public string SoundName = "";
    public bool Active = false;
    bool hover;
    public event EventHandler Activate;

    public MhNameItem()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.White; Cursor = Cursors.Hand; Height = 34; TabStop = false;
    }
    public void SetActive(bool v) { if (Active == v) return; Active = v; Invalidate(); }
    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && Activate != null) Activate(this, EventArgs.Empty);
        base.OnMouseDown(e);
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        Color fill = Active ? (hover ? Color.FromArgb(10, 95, 239) : Mh.Blue)
                            : (hover ? Color.FromArgb(226, 231, 240) : Color.FromArgb(242, 243, 247));
        using (GraphicsPath path = Mh.Round(r, 10f))
        using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, path);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Mh.TextLeft(g, SoundName, Active ? Mh.F9B : Mh.F9, new Rectangle(12, 0, Math.Max(10, Width - 22), Height), Active ? Color.White : Mh.Text);
    }
}

class MhToast : Form
{
    string text = "";
    int glyph = 0;
    System.Windows.Forms.Timer timer;
    const int WS_EX_TOOLWINDOW = 0x00000080, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOPMOST = 0x00000008, WS_EX_TRANSPARENT = 0x00000020;
    public MhToast()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        BackColor = Color.White; DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
        timer = new System.Windows.Forms.Timer(); timer.Interval = 1900;
        timer.Tick += delegate { timer.Stop(); Hide(); };
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams
    {
        get { CreateParams cp = base.CreateParams; cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST | WS_EX_TRANSPARENT; return cp; }
    }
    public void ShowToast(IWin32Window owner, string message, int glyphCode, Point anchor)
    {
        text = message ?? ""; glyph = glyphCode;
        Size ts = TextRenderer.MeasureText(text, Mh.F105B, new Size(800, 40), TextFormatFlags.NoPadding);
        int w = Math.Max(96, ts.Width + (glyph != 0 ? 52 : 32));
        int h = 44;
        Bounds = new Rectangle(anchor.X - w / 2, anchor.Y, w, h);
        using (GraphicsPath p = Mh.Round(new RectangleF(0, 0, w, h), h / 2f)) Region = new Region(p);
        if (!Visible) Show(owner); else Invalidate();
        timer.Stop(); timer.Start();
    }
    public void HideNow() { timer.Stop(); Hide(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.White);
        int tx = Width / 2;
        if (glyph != 0)
        {
            Mh.TextCenter(g, Mh.G(glyph), Mh.I11, new Rectangle(12, 0, 26, Height), Mh.Text);
            tx += 10;
        }
        Mh.TextCenter(g, text, Mh.F105B, new Rectangle(glyph != 0 ? 38 : 10, 0, Width - (glyph != 0 ? 48 : 20), Height), Mh.Text);
        using (GraphicsPath p = Mh.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Height / 2f)) using (Pen pen = new Pen(Color.FromArgb(30, 30, 45, 70), 1f)) g.DrawPath(pen, p);
    }
    protected override void Dispose(bool disposing) { if (disposing && timer != null) timer.Dispose(); base.Dispose(disposing); }
}

// 无边框输入对话框（新建 / 重命名方案）
class MhInputDialog : Form
{
    readonly TextBox box;
    public string ResultText = "";
    bool dragging; Point dragStart;
    public MhInputDialog(string title, string hint, string initial, string okText)
    {
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false;
        ClientSize = new Size(400, 208); BackColor = Color.White; DoubleBuffered = true; KeyPreview = true;
        using (GraphicsPath p = Mh.Round(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), 18f)) Region = new Region(p);
        Label lblTitle = new Label(); lblTitle.Text = title; lblTitle.Font = Mh.F12B; lblTitle.ForeColor = Mh.Text; lblTitle.BackColor = Color.White; lblTitle.SetBounds(26, 20, 348, 28); Controls.Add(lblTitle);
        Label lblHint = new Label(); lblHint.Text = hint; lblHint.Font = Mh.F9; lblHint.ForeColor = Mh.Muted; lblHint.BackColor = Color.White; lblHint.SetBounds(26, 50, 348, 20); Controls.Add(lblHint);
        Panel field = new Panel(); field.BackColor = Mh.Surface; field.SetBounds(24, 82, 352, 44); Controls.Add(field);
        box = new TextBox(); box.BorderStyle = BorderStyle.None; box.Font = Mh.F11; box.ForeColor = Mh.Text; box.BackColor = Mh.Surface; box.SetBounds(14, 11, 324, 24); box.Text = initial ?? "";
        field.Controls.Add(box);
        MhButton cancel = new MhButton(); cancel.Kind = MhButtonKind.Soft; cancel.Text = "取消"; cancel.SetBounds(200, 148, 84, 38); cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); }; Controls.Add(cancel);
        MhButton ok = new MhButton(); ok.Kind = MhButtonKind.Dark; ok.Text = okText ?? "确定"; ok.SetBounds(294, 148, 84, 38); ok.Click += delegate { Confirm(); }; Controls.Add(ok);
        MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) { dragging = true; dragStart = e.Location; } };
        MouseMove += delegate(object s, MouseEventArgs e) { if (dragging) { Location = new Point(Left + e.X - dragStart.X, Top + e.Y - dragStart.Y); } };
        MouseUp += delegate { dragging = false; };
        Shown += delegate { box.Focus(); box.SelectAll(); };
        KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { Confirm(); e.Handled = true; } else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); e.Handled = true; } };
    }
    void Confirm()
    {
        string t = box.Text.Trim();
        if (t.Length == 0) { box.Focus(); return; }
        ResultText = t; DialogResult = DialogResult.OK; Close();
    }
}

// 无边框确认对话框
class MhConfirmDialog : Form
{
    bool dragging; Point dragStart;
    public MhConfirmDialog(string title, string message, string okText, bool danger)
    {
        FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; ShowInTaskbar = false;
        Size msgSize = TextRenderer.MeasureText(message ?? "", Mh.F10, new Size(368, 600), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        int msgH = Math.Max(40, msgSize.Height + 6);
        int btnY = 54 + msgH + 20;
        ClientSize = new Size(420, btnY + 58); BackColor = Color.White; DoubleBuffered = true; KeyPreview = true;
        using (GraphicsPath p = Mh.Round(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), 18f)) Region = new Region(p);
        Label lblTitle = new Label(); lblTitle.Text = title; lblTitle.Font = Mh.F12B; lblTitle.ForeColor = Mh.Text; lblTitle.BackColor = Color.White; lblTitle.SetBounds(26, 20, 368, 28); Controls.Add(lblTitle);
        Label lblMsg = new Label(); lblMsg.Text = message; lblMsg.Font = Mh.F10; lblMsg.ForeColor = Mh.Muted; lblMsg.BackColor = Color.White; lblMsg.SetBounds(26, 54, 368, msgH); Controls.Add(lblMsg);
        MhButton cancel = new MhButton(); cancel.Kind = MhButtonKind.Soft; cancel.Text = "取消"; cancel.SetBounds(220, btnY, 84, 38); cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); }; Controls.Add(cancel);
        MhButton ok = new MhButton(); ok.Kind = danger ? MhButtonKind.Danger : MhButtonKind.Dark; ok.Text = okText ?? "确定"; ok.SetBounds(314, btnY, 84, 38); ok.Click += delegate { DialogResult = DialogResult.OK; Close(); }; Controls.Add(ok);
        MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) { dragging = true; dragStart = e.Location; } };
        MouseMove += delegate(object s, MouseEventArgs e) { if (dragging) Location = new Point(Left + e.X - dragStart.X, Top + e.Y - dragStart.Y); };
        MouseUp += delegate { dragging = false; };
        KeyDown += delegate(object s, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); e.Handled = true; }
        };
    }
}

// 页签栏（图标 + 文字 + 底部下划线）
class MhTabBar : Control
{
    public string[] Titles = new string[0];
    public int[] Glyphs = new int[0];
    public int SelectedIndex = 0;
    int hoverIndex = -1;
    public event EventHandler SelectedIndexChanged;
    public MhTabBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(230, 231, 237); Height = 44; Cursor = Cursors.Hand;
    }
    public void SetSelected(int idx, bool raise)
    {
        idx = Math.Max(0, Math.Min(Titles.Length - 1, idx));
        if (SelectedIndex == idx) return;
        SelectedIndex = idx; Invalidate();
        if (raise && SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
    }
    Rectangle ItemRect(int i)
    {
        int x = 4;
        for (int k = 0; k < i; k++)
        {
            Size ts = TextRenderer.MeasureText(Titles[k], Mh.F11, new Size(400, 30), TextFormatFlags.NoPadding);
            x += ts.Width + 34 + 30;
        }
        Size s = TextRenderer.MeasureText(Titles[i], Mh.F11, new Size(400, 30), TextFormatFlags.NoPadding);
        return new Rectangle(x, 0, s.Width + 34, Height);
    }
    int IndexAt(int x)
    {
        for (int i = 0; i < Titles.Length; i++) if (ItemRect(i).Contains(x, 10)) return i;
        return -1;
    }
    protected override void OnMouseMove(MouseEventArgs e) { int h = IndexAt(e.X); if (h != hoverIndex) { hoverIndex = h; Invalidate(); } base.OnMouseMove(e); }
    protected override void OnMouseLeave(EventArgs e) { hoverIndex = -1; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { int idx = IndexAt(e.X); if (idx >= 0) SetSelected(idx, true); }
        base.OnMouseDown(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
        for (int i = 0; i < Titles.Length; i++)
        {
            Rectangle r = ItemRect(i);
            bool sel = i == SelectedIndex;
            Color ink = sel ? Mh.Text : (i == hoverIndex ? Mh.Text2 : Mh.Muted);
            Mh.TextCenter(g, Mh.G(Glyphs.Length > i ? Glyphs[i] : Mh.GGear), Mh.I11, new Rectangle(r.X, 0, 26, r.Height - 3), ink);
            Mh.TextLeft(g, Titles[i], sel ? Mh.F11B : Mh.F11, new Rectangle(r.X + 30, 0, r.Width - 30, r.Height - 3), ink);
            if (sel) Mh.FillRound(g, new RectangleF(r.X + 28, r.Height - 5, r.Width - 34, 3f), 1.5f, Mh.Text);
        }
    }
}

// 顶部工具栏胶囊底板
class MhPillBar : Panel
{
    public Color Fill = Color.FromArgb(237, 239, 244);
    public int Radius = 26;
    public MhPillBar()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        RectangleF body = new RectangleF(1f, 1f, Width - 2f, Height - 5f);
        Mh.GlassCapsule(e.Graphics, body, body.Height / 2f);
    }
}

// 上下文菜单配色（白底扁平）
class MhColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground { get { return Color.White; } }
    public override Color ImageMarginGradientBegin { get { return Color.White; } }
    public override Color ImageMarginGradientMiddle { get { return Color.White; } }
    public override Color ImageMarginGradientEnd { get { return Color.White; } }
    public override Color MenuBorder { get { return Color.FromArgb(224, 228, 235); } }
    public override Color MenuItemBorder { get { return Color.Transparent; } }
    public override Color MenuItemSelected { get { return Color.FromArgb(242, 243, 247); } }
    public override Color MenuItemSelectedGradientBegin { get { return Color.FromArgb(242, 243, 247); } }
    public override Color MenuItemSelectedGradientEnd { get { return Color.FromArgb(242, 243, 247); } }
    public override Color SeparatorDark { get { return Color.FromArgb(233, 236, 241); } }
    public override Color SeparatorLight { get { return Color.White; } }
}
class MhMenuRenderer : ToolStripProfessionalRenderer
{
    public MhMenuRenderer() : base(new MhColorTable()) { RoundedEdges = false; }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected) { base.OnRenderMenuItemBackground(e); return; }
        Rectangle r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Mh.FillRound(e.Graphics, r, 8f, Color.FromArgb(242, 243, 247));
    }
}

// ============================================================================
// 启动 / 打开动画层（商业级 60fps：字节级合成 + 预渲染图层 + 独立帧时钟 + 直绘窗口）
// - 帧时钟线程以 62Hz 投递 WM_ANIMFRAME；WndProc 内同步合成 N 帧并直接上屏
// - 底图 / UI 快照 / 图标 / 光晕 / 标题字组 预渲染为 32bpp，每帧只做内存合成 + 小尺寸精灵
// - UI 以纯 Alpha 交叉淡入（不缩放不位移 → 无文字重采样闪烁）；动感来自图标弹性登场与弧线归位
// ============================================================================
class LaunchOverlay : Control
{
    public Bitmap Ui;
    public Bitmap Logo;
    public bool Compact;
    public PointF Target;
    public float TargetSize = 31.3f;
    public Size BaseSize;
    public event EventHandler Finished;

    byte[] BgBytes, UiBytes, FrameBuf;
    GCHandle FramePin;
    Bitmap Frame, LogoP, Glow, Lockup;
    int FrameW, FrameH, Pixels;
    int LockupW = 600, LockupH = 84;

    const int WM_ANIMFRAME = 0x8000 + 0x51;
    Thread clock;
    IntPtr clockHwnd;
    volatile bool running;
    int pending;
    long startTick, lastPaintTick;
    int frames;
    double paintSum, paintMax, maxGap, baseSum, fxSum, blitSum;
    bool finished;

    public LaunchOverlay()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Mh.Bg; Cursor = Cursors.Default; TabStop = false;
    }

    public double Duration { get { return Compact ? 320.0 : 720.0; } }
    double ElapsedMs() { return (System.Diagnostics.Stopwatch.GetTimestamp() - startTick) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }

    static void CopyBitmapBytes(Bitmap b, byte[] dst)
    {
        System.Drawing.Imaging.BitmapData bd = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = b.Width * 4, stride = bd.Stride;
            for (int y = 0; y < b.Height; y++) Marshal.Copy(IntPtr.Add(bd.Scan0, y * stride), dst, y * rowBytes, rowBytes);
        }
        finally { b.UnlockBits(bd); }
    }

    // 预渲染静态图层（UI 线程调用一次）
    public void Prepare()
    {
        BaseSize = ClientSize;
        FrameW = Math.Max(1, Width); FrameH = Math.Max(1, Height);
        Pixels = FrameW * FrameH;
        // 底图字节
        BgBytes = new byte[Pixels * 4];
        using (Bitmap b = new Bitmap(FrameW, FrameH, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        {
            using (Graphics g = Graphics.FromImage(b)) Mh.PaintAppBackground(g, FrameW, FrameH);
            CopyBitmapBytes(b, BgBytes);
        }
        // UI 快照字节
        if (Ui != null)
        {
            if (Ui.Width == FrameW && Ui.Height == FrameH)
            {
                UiBytes = new byte[Pixels * 4];
                using (Bitmap b = new Bitmap(FrameW, FrameH, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(b))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.DrawImage(Ui, new Rectangle(0, 0, FrameW, FrameH), 0, 0, FrameW, FrameH, GraphicsUnit.Pixel);
                    }
                    CopyBitmapBytes(b, UiBytes);
                }
            }
            try { Ui.Dispose(); } catch { }
            Ui = null;
        }
        // 可绘制帧缓冲：托管 byte[] + 固定 + 外部内存 Bitmap（GDI+ 直接写入）
        FrameBuf = new byte[Pixels * 4];
        FramePin = GCHandle.Alloc(FrameBuf, GCHandleType.Pinned);
        Frame = new Bitmap(FrameW, FrameH, FrameW * 4, System.Drawing.Imaging.PixelFormat.Format32bppArgb, FramePin.AddrOfPinnedObject());
        // 图标副本
        if (Logo != null)
        {
            LogoP = new Bitmap(Logo.Width, Logo.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(LogoP))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.DrawImage(Logo, new Rectangle(0, 0, Logo.Width, Logo.Height), 0, 0, Logo.Width, Logo.Height, GraphicsUnit.Pixel);
            }
        }
        // 柔光晕（径向渐变烘焙）
        Glow = new Bitmap(256, 256, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(Glow))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath gp = new GraphicsPath())
            {
                gp.AddEllipse(2, 2, 252, 252);
                using (PathGradientBrush pb = new PathGradientBrush(gp))
                {
                    pb.CenterColor = Color.FromArgb(118, 140, 174, 255);
                    pb.SurroundColors = new Color[] { Color.FromArgb(0, 140, 174, 255) };
                    pb.CenterPoint = new PointF(128, 128);
                    g.FillPath(pb, gp);
                }
            }
        }
        // 标题字组（预排版，避免逐帧重排文字）
        if (!Compact)
        {
            Lockup = new Bitmap(LockupW, LockupH, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(Lockup))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    using (SolidBrush tb = new SolidBrush(Mh.Text)) g.DrawString("CODM 音效助手", Mh.F17B, tb, new PointF(LockupW / 2f, 22), sf);
                    using (SolidBrush sb = new SolidBrush(Mh.Muted)) g.DrawString("击杀 / 爆头音效 · 低延迟常驻", Mh.F10, sb, new PointF(LockupW / 2f, 58), sf);
                }
            }
        }
    }

    public void Start(IntPtr hwnd)
    {
        clockHwnd = hwnd;
        startTick = System.Diagnostics.Stopwatch.GetTimestamp();
        lastPaintTick = startTick;
        running = true;
        clock = new Thread(ClockLoop);
        clock.IsBackground = true;
        clock.Name = "LiquidGlassOpenAnim";
        try { clock.Priority = ThreadPriority.Highest; } catch { }
        clock.Start();
    }

    // 独立帧时钟：62Hz 目标，一帧只投一条消息，渲染未完成不堆积
    void ClockLoop()
    {
        const double interval = 1000.0 / 62.0;
        double next = 0;
        System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        while (running)
        {
            double now = sw.Elapsed.TotalMilliseconds;
            if (now < next)
            {
                double rem = next - now;
                if (rem > 1.6) { Thread.Sleep(1); continue; }
                Thread.SpinWait(160);
                continue;
            }
            if (Interlocked.CompareExchange(ref pending, 1, 0) != 0) { Thread.Sleep(1); continue; }
            if (!PostMessage(clockHwnd, WM_ANIMFRAME, IntPtr.Zero, IntPtr.Zero)) { Interlocked.Exchange(ref pending, 0); break; }
            next += interval;
            if (now - next > interval * 3.0) next = now + interval * 0.5;
        }
    }
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr w, IntPtr l);

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_ANIMFRAME)
        {
            if (!running) { Interlocked.Exchange(ref pending, 0); return; }
            long p0 = System.Diagnostics.Stopwatch.GetTimestamp();
            RenderFrame();
            long pb0 = System.Diagnostics.Stopwatch.GetTimestamp();
            Invalidate();
            Update();
            long p1 = System.Diagnostics.Stopwatch.GetTimestamp();
            blitSum += (p1 - pb0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Interlocked.Exchange(ref pending, 0);
            double ms = (p1 - p0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            frames++;
            paintSum += ms;
            if (ms > paintMax) paintMax = ms;
            if (frames > 1)
            {
                double gap = (p0 - lastPaintTick) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (gap > maxGap) maxGap = gap;
            }
            lastPaintTick = p1;
            if (ElapsedMs() >= Duration) FinishAsync();
            return;
        }
        base.WndProc(ref m);
    }

    void FinishAsync()
    {
        if (finished) return;
        finished = true;
        running = false;
        try { BeginInvoke((MethodInvoker)delegate { EventHandler h = Finished; if (h != null) h(this, EventArgs.Empty); }); }
        catch { try { EventHandler h = Finished; if (h != null) h(this, EventArgs.Empty); } catch { } }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) FinishAsync();
    }

    public string Stats()
    {
        double dur = Math.Max(1, ElapsedMs());
        double fps = frames * 1000.0 / dur;
        double n = Math.Max(1, frames);
        return "帧数=" + frames + " 实测=" + fps.ToString("0.0") + "fps 平均=" + (paintSum / n).ToString("0.00")
            + "ms 峰值=" + paintMax.ToString("0.00") + "ms 间隔峰=" + maxGap.ToString("0.0")
            + "ms [底图 " + (baseSum / n).ToString("0.00") + " / 特效 " + (fxSum / n).ToString("0.00") + " / 上屏 " + (blitSum / n).ToString("0.00") + "]";
    }

    static double Clamp01(double x) { return x < 0 ? 0 : x > 1 ? 1 : x; }
    static double EaseOutCubic(double x) { x = 1 - Clamp01(x); return 1 - x * x * x; }
    static double EaseOutQuart(double x) { x = 1 - Clamp01(x); return 1 - x * x * x * x; }
    static double EaseInOutCubic(double x) { x = Clamp01(x); return x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2; }
    static double EaseOutBack(double x, double c1) { x = Clamp01(x); double c3 = c1 + 1; double y = x - 1; return 1 + c3 * y * y * y + c1 * y * y; }
    static double Lerp(double a, double b, double t) { return a + (b - a) * t; }

    // 字节级整幅 Alpha 合成（32bpp ARGB，均不透明源；每像素 2 次乘法完成 R/B 与 G）
    static unsafe void BlendOver(byte[] dst, byte[] src, int pixels, int a)
    {
        int ia = 256 - a;
        fixed (byte* dp = dst)
        fixed (byte* sp = src)
        {
            uint* d = (uint*)dp;
            uint* s = (uint*)sp;
            uint ua = (uint)a, uia = (uint)ia;
            for (int i = 0; i < pixels; i++)
            {
                uint sv = s[i], dv = d[i];
                uint rb = (((sv & 0x00FF00FFu) * ua) + ((dv & 0x00FF00FFu) * uia)) >> 8;
                uint g = (((sv & 0x0000FF00u) * ua) + ((dv & 0x0000FF00u) * uia)) >> 8;
                d[i] = 0xFF000000u | (rb & 0x00FF00FFu) | (g & 0x0000FF00u);
            }
        }
    }

    void DrawSprite(Graphics g, Bitmap bmp, double cx, double cy, double w, double h, double alpha, bool bicubic = false)
    {
        if (bmp == null || alpha <= 0.001 || w <= 0.01 || h <= 0.01) return;
        GraphicsState st = g.Save();
        if (bicubic) g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TranslateTransform((float)cx, (float)cy);
        g.ScaleTransform((float)(w / bmp.Width), (float)(h / bmp.Height));
        g.TranslateTransform(-bmp.Width / 2f, -bmp.Height / 2f);
        if (alpha < 0.999)
        {
            System.Drawing.Imaging.ColorMatrix cm = new System.Drawing.Imaging.ColorMatrix();
            cm.Matrix33 = (float)Math.Max(0, Math.Min(1, alpha));
            using (System.Drawing.Imaging.ImageAttributes ia = new System.Drawing.Imaging.ImageAttributes())
            {
                ia.SetColorMatrix(cm);
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
            }
        }
        else g.DrawImage(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel);
        g.Restore(st);
    }

    void DrawBar(Graphics g, double cx0, double cy0, double alpha, double t)
    {
        if (alpha <= 0.01) return;
        double ba = EaseOutCubic(Clamp01((t - 150) / 160.0)) * alpha;
        if (ba <= 0.01) return;
        RectangleF tr = new RectangleF((float)(cx0 - 64), (float)(cy0 + 146), 128f, 5f);
        Mh.FillRound(g, tr, 2.5f, Color.FromArgb((int)(90 * ba), 208, 216, 230));
        GraphicsState st = g.Save();
        using (GraphicsPath cp = Mh.Round(tr, 2.5f)) g.SetClip(cp, CombineMode.Intersect);
        double p = Clamp01((t - 150) / 520.0);
        float bx = (float)(tr.X - 46 + (tr.Width + 46) * EaseInOutCubic(p));
        using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(bx, tr.Y, 46, tr.Height), Color.FromArgb(0, 255, 255, 255), Color.FromArgb((int)(235 * ba), 255, 255, 255), 0f))
            g.FillRectangle(lb, bx, tr.Y, 46, tr.Height);
        g.Restore(st);
    }

    // 完整动画的特效层：柔光 / 光波环 / 标题字组 / 玻璃加载条 / 图标（弹性登场 + 弧线归位）
    void DrawFx(Graphics g, double t)
    {
        int W = FrameW, H = FrameH;
        double cx0 = W / 2.0, cy0 = H * 0.415;
        const double dockStart = 300.0, dockDur = 420.0;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (t < dockStart)
        {
            double u = Clamp01(t / 300.0);
            double sc = Lerp(0.52, 1.0, EaseOutBack(u, 1.55));
            double a = EaseOutCubic(Clamp01(t / 140.0));
            DrawSprite(g, Glow, cx0, cy0, 330 * sc, 330 * sc, 0.85 * a);
            for (int i = 0; i < 2; i++)
            {
                double rt = (t - i * 120.0) / 560.0;
                if (rt <= 0 || rt >= 1) continue;
                double rp = EaseOutCubic(rt);
                float rr = (float)(60 + 120 * rp);
                using (Pen pen = new Pen(Color.FromArgb((int)(105 * (1 - rp)), 255, 255, 255), 1.6f))
                    g.DrawEllipse(pen, (float)cx0 - rr, (float)cy0 - rr, rr * 2, rr * 2);
            }
            double wa = EaseOutCubic(Clamp01((t - 120) / 210.0));
            double wdy = 14.0 * (1.0 - EaseOutCubic(Clamp01((t - 120) / 340.0)));
            DrawSprite(g, Lockup, cx0, cy0 + 99 + wdy, LockupW, LockupH, wa);
            DrawBar(g, cx0, cy0, 1.0, t);
            DrawSprite(g, LogoP, cx0, cy0, 96 * sc, 96 * sc, a, true);
        }
        else
        {
            double du = Clamp01((t - dockStart) / dockDur);
            double eu = EaseInOutCubic(du);
            double x = Lerp(cx0, Target.X, eu);
            double y = Lerp(cy0, Target.Y, eu) - Math.Sin(Math.PI * eu) * 34.0;
            double size = Lerp(96.0, TargetSize, eu);
            double outA = 1.0 - EaseOutCubic(Clamp01((t - dockStart) / 140.0));
            if (outA > 0.01)
            {
                double outY = -10.0 * EaseOutCubic(Clamp01((t - dockStart) / 160.0));
                DrawSprite(g, Lockup, cx0, cy0 + 99 + outY, LockupW, LockupH, outA);
                DrawBar(g, cx0, cy0, outA, t);
            }
            double gs = 300 * (0.55 + 0.45 * (1 - eu));
            DrawSprite(g, Glow, x, y, gs, gs, 0.75 * (1 - eu * 0.65));
            DrawSprite(g, LogoP, x, y, size, size, 1.0, true);
        }
    }

    void RenderFrame()
    {
        double t = ElapsedMs();
        long a0 = System.Diagnostics.Stopwatch.GetTimestamp();
        int a = -1;
        if (Compact) a = (int)Math.Round(255 * EaseOutCubic(t / 260.0));
        else if (t >= 200) a = (int)Math.Round(255 * EaseOutCubic((t - 200) / 300.0));
        if (a > 0 && UiBytes != null && UiBytes.Length == FrameBuf.Length)
        {
            if (a >= 255) Buffer.BlockCopy(UiBytes, 0, FrameBuf, 0, FrameBuf.Length);
            else
            {
                Buffer.BlockCopy(BgBytes, 0, FrameBuf, 0, FrameBuf.Length);
                BlendOver(FrameBuf, UiBytes, Pixels, a);
            }
        }
        else Buffer.BlockCopy(BgBytes, 0, FrameBuf, 0, FrameBuf.Length);
        long a1 = System.Diagnostics.Stopwatch.GetTimestamp();
        baseSum += (a1 - a0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        if (!Compact)
        {
            using (Graphics g = Graphics.FromImage(Frame)) DrawFx(g, t);
        }
        long a2 = System.Diagnostics.Stopwatch.GetTimestamp();
        fxSum += (a2 - a1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
    }


    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Frame != null)
        {
            e.Graphics.CompositingMode = CompositingMode.SourceCopy;
            e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
            e.Graphics.DrawImageUnscaled(Frame, 0, 0);
        }
        else if (Ui != null) e.Graphics.DrawImageUnscaled(Ui, 0, 0);
    }

    protected override void Dispose(bool disposing)
    {
        running = false;
        if (disposing)
        {
            try { if (clock != null) clock.Join(150); } catch { }
            try { if (Frame != null) Frame.Dispose(); } catch { }
            try { if (FramePin.IsAllocated) FramePin.Free(); } catch { }
            try { if (Ui != null) Ui.Dispose(); } catch { }
            try { if (LogoP != null) LogoP.Dispose(); } catch { }
            try { if (Glow != null) Glow.Dispose(); } catch { }
            try { if (Lockup != null) Lockup.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}

sealed class SoundScheme
{
    public string Name = "", KillSound = "", HeadshotSound = "";
    public int KillVol = 100, HeadshotVol = 100;
    public SoundScheme Clone(string newName)
    {
        return new SoundScheme { Name = newName, KillSound = KillSound, KillVol = KillVol, HeadshotSound = HeadshotSound, HeadshotVol = HeadshotVol };
    }
}

sealed class SoundPack
{
    public string Game = "", Dir = "";
    public string[] KillFiles = new string[0], HeadFiles = new string[0];
    public bool IsCustom = false;
    public bool HasKill { get { return KillFiles != null && KillFiles.Length > 0; } }
    public bool HasHead { get { return HeadFiles != null && HeadFiles.Length > 0; } }
}

sealed partial class KillSoundApp : Form
{
    // ==================== Win32 ====================
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hWnd, ref POINT p);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern void SHChangeNotify(int eventId, uint flags, string item1, IntPtr item2);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySound(string pszSound, IntPtr hmod, uint fdwSound);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int mciSendString(string cmd, StringBuilder ret, int retLen, IntPtr hwnd);
    delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    const uint SND_ASYNC = 0x0001, SND_FILENAME = 0x00020000, SND_NODEFAULT = 0x00000002;
    const int MOD_ALT = 0x0001, MOD_CONTROL = 0x0002, MOD_SHIFT = 0x0004, WM_HOTKEY = 0x0312;

    // ==================== 路径与配置 ====================
    readonly string cfgPath, outDir, calibrationPath, schemesPath, helpPath;
    readonly string[] startupArgs;
    bool cfgReloading;
    string[] cfgInputLines;
    string captureBackendMode = "auto";
    DateTime cfgWriteTime = DateTime.MinValue;
    long cfgWriteLen = -1;
    string cfgPendingStamp = "";
    readonly object cfgIoLock = new object();
    System.Windows.Forms.Timer cfgWatch;

    // ==================== 两个音效 ====================
    string killSound = "", headshotSound = "";
    int killVol = 100, headshotVol = 100;
    bool soundEnabled = true;
    string warmSoundSignature = "";
    readonly object mpAudioConfigLock = new object();
    LatencyAudio mpKillPlayer;
    int eventAudioGeneration, wpfSfxCheckAt;
    string wpfSfxCheckLabel = "", wpfSfxLastFile = "";
    System.Windows.Media.MediaPlayer wpfSfx;
    readonly List<string> mciAliases = new List<string>();
    readonly List<int> mciTimes = new List<int>();
    readonly WavCache wavCache = new WavCache();
    int lastPlayPeak = -1;
    string mpLastAudioRoute = "WinMM";
    int mpAudioFallbackAt;
    string engineModeText = "正在初始化常驻音频通道…";
    string engineSubmitText = "尚无播放提交";
    volatile string lastPlayText = "尚未播放";
    string enginePreloadText = "等待预载";

    // ==================== 内置音效库（支持用户把自定义包按同格式放入） / 波形裁剪显示 ====================
    readonly List<SoundPack> soundPacks = new List<SoundPack>();
    string soundLibraryError = "";
    SoundPack selectedPack;
    int selectedKillIdx = 0, selectedHeadIdx = 0;
    SoundLibraryMonitor libraryMonitor;
    string libraryFingerprint = null, libraryMonitorPendingFp = null;
    bool libraryRefreshing = false;
    struct SoundTrimInfo { public string Stamp; public bool Ok; public int LeadMs, TailMs, OrigMs, TrimmedMs; }
    readonly Dictionary<string, SoundTrimInfo> trimInfoCache = new Dictionary<string, SoundTrimInfo>(StringComparer.OrdinalIgnoreCase);
    static readonly string[] SoundAudioExts = { ".wav", ".mp3", ".m4a", ".wma", ".aac", ".flac", ".ogg" };
    static readonly string[] PreferredPackOrder = { "COD_MW3", "COD_先锋", "COD_战区", "COD_战区2", "COD_现代战争2019", "COD_黑色行动6", "COD_黑色行动7", "COD_黑色行动冷战", "三角洲行动", "守望先锋", "战地1", "战地2042", "战地5", "战地6", "穿越火线CF", "终极角逐" };

    // ==================== 识别参数（2560x1440 参考坐标） ====================
    int killMethod = 0;                 // 0 准星击杀标记 / 1 击杀栏 / 2 两者都用
    int feedX = 36, feedW = 297, rowH = 34, slotCount = 3;
    readonly int[] rowY = { 496, 556, 602 };
    int sampleMs = 20, enterConfirm = 3, triggerCd = 500, armMs = 200;
    int nameZoneW = 56, leftGoldEnter = 45, leftGoldExit = 15;
    int goldEnter = 250, goldExit = 120;
    int markOffX = 0, markOffY = 0, markW = 120, markH = 120;
    int markArmMin = 40, markCenterMax = 30, markConfirm = 1, markRearmMs = 120;
    const int MARKER_DUP_GUARD_MS = 280; // v1.8：特效枪红叉/白闪残留持续约 0.23s，保护窗 280ms；仍低于实测最短真连杀 333ms
    int markSampleMs = 6, markPairMs = 600, dualPairMs = 500, dualCooldownMs = 150;
    readonly CaptureCadence cadence = new CaptureCadence();
    bool adaptiveCapture = true;
    int captureNormalMs = 16, captureIdleMs = 33, captureHoldMs = 700;
    bool mpForegroundOnly = true;
    bool shiftDetectEnabled = false;
    int victimX = 340, victimW = 300, victimMinPx = 60;
    double victimChangeRatio = 0.20;
    const int MARK_MULTI_WINDOW_MS = 5000;
    const int MIN_GOLD_SPAN = 120;
    const double SHIFT_TOP_RATIO = 0.9;
    // 精准识别 v1.1：击杀栏旧金色 ID 延迟出现 / HUD 淡入误报防护
    bool feedHadContent;
    int feedAbsorbUntil, feedTopHistNext, feedTopHistCount, lastFeedGuardLogAt;
    readonly int[,] feedTopHist = new int[24, VICTIM_BINS];
    // 疑似旧的自己击杀行（HUD 重新出现/滚动/移动）识别：红色被害者字形列掩码
    readonly ulong[] slotRedMaskUp = new ulong[3];
    readonly ulong[] slotRedMaskDown = new ulong[3];
    readonly ulong[] feedSeenUp = new ulong[512];
    readonly ulong[] feedSeenDown = new ulong[512];
    readonly int[] feedSeenAt = new int[512];
    int feedSeenNext, feedSeenCount;
    readonly object dualFeedLock = new object();
    System.Windows.Forms.Timer dualFeedTimer;
    Bitmap dualFeedSnap;
    string dualFeedWhy = "", dualFeedDetail = "";
    int dualFeedObserved, dualFeedGen, lastFeedFallbackAt, lastDualFeedIgnoreLog;
    const int EXIT_CONFIRM = 1;
    const int REF_W = 2560, REF_H = 1440;
    internal static readonly RectangleF MpHudFeedRegion = new RectangleF(0, 369f / 1080f, 535f / 1920f, 60f / 1080f);
    internal static readonly RectangleF MpHudScoreRegion = new RectangleF(1084f / 1920f, 396f / 1080f, 136f / 1920f, 72f / 1080f);

    // ==================== 运行状态 ====================
    volatile bool enabled = true;
    bool testMode = false, showBoxOnStart = false;
    int testModeSeconds = 10;
    System.Windows.Forms.Timer timer;
    NotifyIcon tray;
    OverlayForm overlay;
    readonly object mpStateLock = new object(), pairStateLock = new object(), mpBindingLock = new object(), bufLock = new object();
    AsyncLogWriter appLog;
    DateTime lastLogFlush = DateTime.Now;
    bool debugLogEnabled = false;
    bool uiReady = false, uiSyncing = false;
    int lastUiPaint = 0, frameCount = 0;
    DateTime started = DateTime.Now;
    volatile string lastReason = "-";
    string hotkeyFail = "";
    readonly CalibrationViewport mpViewport = new CalibrationViewport();
    volatile CalibrationProfile calibrationProfile = new CalibrationProfile();
    Rectangle mpBounds = Rectangle.Empty;
    IntPtr mpWindow = IntPtr.Zero;
    int mpBindAt = 0, mpGeneration = 0;
    bool mpWasActive = false;
    volatile bool mpNeedsBaseline = true;
    volatile bool captureGateActive = false;
    ulong lastFrameHash = 0; int lastFrameHashW = 0, lastFrameHashH = 0;
    Rectangle lastFrameHashRect = Rectangle.Empty; bool lastFrameHashValid = false;
    int mpCaptureWarnAt = 0;

    // ---- 准星 / 击杀栏运行时 ----
    ScreenCaptureService capture;
    GdiScreenCapture aimHudGdi;
    Bitmap markBuf;
    // v1.5 双尺度红叉：高射速武器击杀红叉更大（约 180px@1080p），单独抓 240 基准像素大框归一化到 120×120
    const int LARGE_MARK_REF = 240;
    Bitmap markLargeBuf;
    Bitmap mergeBuf;
    Bitmap feedBuf;
    Bitmap aimHudBuf, aimHudRawBuf;
    bool aimHudRawValid;
    Rectangle aimHudRawRect = Rectangle.Empty;
    readonly int[] markArmPx = new int[4];
    readonly int[] markerMeasuredScratch = new int[4], largeArmScratch = new int[4], largeAimScratch = new int[4];
    int markCenterPx = 0, lastKillAtMs = 0, lastMarkFireAt = 0, lastFeedFireAt = 0;
    bool markShown = false;
    readonly MpMarkerLatch mpMarkerLatch = new MpMarkerLatch();
    readonly MpHudKillLatch mpHudKillLatch = new MpHudKillLatch();
    readonly ReticlePriority reticlePriority = new ReticlePriority();
    bool mpHudShared;
    Rectangle mpHudFeedRect, mpHudScoreRect;
    // 精准识别 v1：红叉形状评分 + 新帧确认（防同帧/红光误判）；淡金色 ID 行检测走 CountSlots
    bool precisionEnabled = true;
    bool redEnhanceEnabled = false; // v1.21 A/B：红度曲线增强（仅准星扫描）
    Bitmap markEnhBuf, markEnhLargeBuf;
    bool precisePending, precisePendingLarge;
    ulong precisePendingHash;
    int precisePendingAt, mpPrecisionLogAt;
    // v1.7 独立大框红叉：候选出现的第一帧必须已有近 450ms 金色ID行佐证；红叉持续期间后到的金色信号不解锁
    bool standaloneEpisodeActive, standaloneEpisodeGoldOk;
    int standaloneEpisodeLastAt, lastStandaloneBlockLog;
    int lastGoldRowSignalAt, lastCooldownLogAt, lastGoldFireAt; // 金色 ID 行佐证 / 触发冷却日志节流 / 已确认金行 fire 时间（v1.7 独立大框佐证）
    int lastFeedOccupiedAt; // 击杀栏最近有行占用的时间（旧）
    int lastPinkScopeAt; // v1.13：最近一次检测到粉色瞄准镜环的时间（粉镜双通道）
    int lastLargeHitAt; // v1.22：最近一次大框高分红叉时间（判断新高射速击杀片段）
    int lastFeedVictimAt; // v1.7：最近一次击杀栏出现“红色被害者字”的时间——真实对局有红字行，靶场蓝墙不算
    Rectangle mergeRect = Rectangle.Empty;
    volatile int mergeSeq = 0;
    int mergeSeqPublished = 0, lastFeedSeq = 0, lastMergeMs = 0, lastFeedMs = 0, feedFrameCount = 0;
    readonly object uiStateLock = new object();
    DetectionUiState uiState;

    DetectionUiState ReadUiState()
    {
        lock (uiStateLock) return uiState;
    }

    void PublishUiState()
    {
        DetectionUiState s = new DetectionUiState();
        s.GoldSlotsPrev = goldSlotsPrev; s.MaxGoldSlots = maxGoldSlots; s.TriggerBySignal = triggerBySignal;
        s.LastAvgMs = (int)Math.Round(lastAvgMs); s.LastCapMs = lastCapMs; s.LastFeedMs = lastFeedMs;
        s.Occ0 = slotOccupied[0]; s.Occ1 = slotOccupied[1]; s.Occ2 = slotOccupied[2];
        s.Gold0 = slotGold[0]; s.Gold1 = slotGold[1]; s.Gold2 = slotGold[2];
        s.GoldPx0 = slotGoldPx[0]; s.GoldPx1 = slotGoldPx[1]; s.GoldPx2 = slotGoldPx[2];
        s.BluePx0 = slotBluePx[0]; s.BluePx1 = slotBluePx[1]; s.BluePx2 = slotBluePx[2];
        s.RedPx0 = slotRedPx[0]; s.RedPx1 = slotRedPx[1]; s.RedPx2 = slotRedPx[2];
        s.Arm0 = markArmPx[0]; s.Arm1 = markArmPx[1]; s.Arm2 = markArmPx[2]; s.Arm3 = markArmPx[3];
        s.MarkCenterPx = markCenterPx;
        YoloMarkerPipeline p = yoloPipeline;
        s.MarkShownFlag = yoloMarkerMode == 2 ? (p != null && p.LastDetected) : (yoloMarkerMode == 0 && markShown);
        lock (uiStateLock) uiState = s;
    }
    readonly System.Diagnostics.Stopwatch mergeSw = new System.Diagnostics.Stopwatch();
    int mpCandidateSeenAt = 0; long mpCandidateFirst = 0;
    int markStateLogAt = 0, markCyclePrev = 0, markCycleCount = 0;
    int mkGapSum = 0, mkGapN = 0, mkGapMax = 0;
    double markRealMs = 0;
    int lastCapMs = 0;
    volatile int playedAtMs = 0;
    volatile int aimLiveHudAt = 0;
    bool aimHudWasLive;
    int lastAimHudScan = 0;
    System.Threading.Thread markThread;
    volatile bool markThreadRun = false;
    readonly System.Diagnostics.Stopwatch markSw = new System.Diagnostics.Stopwatch();

    // ---- YOLO 红叉识别 ----
    YoloConfig yoloCfg = new YoloConfig();
    readonly object yoloLifecycleLock = new object();
    volatile int yoloMarkerMode = 0;        // 0=legacy/已回退, 1=初始化中(暂停红叉通道), 2=YOLO生效
    volatile YoloMarkerPipeline yoloPipeline;
    volatile string yoloBackendLabel = "";
    volatile int yoloEpoch = 0;
    long yoloCaptureTicks = 0;
    int yoloLastWarnAt = 0;
    int yoloLastGameActiveAt = 0;
    System.Threading.Timer yoloMemoryTimer;
    int yoloMaintenanceBusy = 0;
    const int UiTickIntervalMs = 33;

    // 击杀栏状态机
    readonly bool[] slotGold = new bool[3], slotOccupied = new bool[3];
    readonly int[] slotEmptyFrames = new int[3], slotEnterFrames = new int[3], slotExitFrames = new int[3], slotNonGoldFrames = new int[3];
    readonly int[] slotGoldPx = new int[3], slotBluePx = new int[3], slotRedPx = new int[3];
    readonly int[] slotLeftGoldPx = new int[3], slotRightGoldPx = new int[3], slotLeftRedPx = new int[3];
    readonly int[] slotGoldMinX = new int[3], slotGoldMaxX = new int[3];
    int goldSlotsPrev = 0, patPrev = 0, lastTrigger = -99999;
    volatile int killCount = 0, headshotCount = 0;
    int triggerBySignal = 0, maxGoldSlots = 0;
    double meanFeed = 0, lastAvgMs = 0, frameMsSum = 0;
    int frameMsCount = 0;
    int blackWarnAt = 0, lastCoolLog = 0, lastCoolLog2 = 0, lastCoolLog3 = 0, lastPatLog = 0;
    int shiftLockUntil = 0, shiftFireCount = 0;
    const int VICTIM_BINS = 6;
    readonly int[,] victimBin = new int[3, VICTIM_BINS];
    readonly int[,] victimBinPrev = new int[3, VICTIM_BINS];
    int supMarkCount = 0, supFeedCount = 0, sigMarkCount = 0, sigFeedCount = 0, pairCount = 0;
    readonly List<int> feedWait = new List<int>(), markWait = new List<int>();
    string slotDesc = "";

    // ---- 屏幕检测框 / 小状态条 ----
    bool calBoxesShown = false;
    int calOverlayAt = 0;
    readonly Dictionary<string, RegionBoxForm> calBoxes = new Dictionary<string, RegionBoxForm>();
    bool nudgeMarkTarget = false;
    int lastNudge = 0, lastNudgeLog = 0;

    // ==================== 方案（音效预设） ====================
    readonly List<SoundScheme> schemes = new List<SoundScheme>();
    string activeScheme = "";

    // ==================== 界面控件（M HUB 风格） ====================
    MhToast toast;
    ToolTip tip;
    Bitmap appLogoBitmap;
    LaunchOverlay launchOverlay;
    bool everShown = false;
    int curTab = 0;
    const int TopH = 86, SideW = 290;
    // 顶栏
    Label lblTopTitle, lblTopDot, lblTopStatus;
    MhCircleButton btnAppIcon, btnToolTest, btnToolBox, btnToolLog, btnToolHelp, btnToolGear, btnWinMin, btnWinMax, btnWinClose;
    MhPillBar pnlToolbar;
    MhButton btnToggle;
    MhTabBar tabBar;
    Panel pnlPages;
    Panel[] pagePanels = new Panel[4];
    // 侧栏
    MhButton btnSideNew;
    Label lblSideSchemes;
    Panel pnlSchemes;
    // 页 0 音效库（一级菜单）
    MhCard cardLibGames, cardLibKills, cardLibHeads;
    MhPackTile[] packTiles;
    MhNameItem[] libKillChips, libHeadChips;
    MhButton btnCustomOpen, btnCustomApply, btnLibKillPreview, btnLibHeadPreview;
    MhSliderRow sldKill, sldHead;
    Label lblLibTitle, lblLibHint, lblLibEmpty, lblLibKillEmpty, lblLibHeadEmpty;
    Panel pnlPackScroll, pnlLibKillChips, pnlLibHeadChips;
    SoundPack libChipsPack;
    bool libChipsDirty = true;
    // 页 1 识别
    MhCard cardSwitches, cardResp;
    MhToggleRow rowSwitchSound, rowSwitchBoxes, rowSwitchOverlay, rowForeground, rowDebugLog, rowNudgeMark;
    MhSliderRow sldCaptureRate;
    MhButton btnFpsUnlimited, btnFps30, btnFps60, btnFps120;
    MhSegmented segSample, segModel;
    MhButton btnResetState;
    Label lblPresetTitle;
    MhCard cardYoloInfo;
    Label lblYoloInfo;
    // 页 2 校准（YOLO 检测区域）
    Panel calSimplePage, calAdvancedPage;
    MhCard cardCalMode, cardCalAdv;
    MhModeTiles tilesCalMode;
    Label lblCalModeDetail, lblCalAdvDesc, lblCalAdvHint, lblAdvTitle, lblAdvHint;
    MhButton btnCalAdvanced, btnCalBack;
    MhStepper stRoiW, stRoiH, stRoiOffX, stRoiOffY;
    Label lblRoiInfo;
    MhCard cardMarkBox, cardFeedBox, cardFeedExtra;
    MhStepper stMarkX, stMarkY, stMarkW, stMarkH;
    MhStepper stFeedX, stFeedW, stRow1, stRow2, stRow3, stRowH, stSlots, stNameZone, stSampleMs, stEnterConfirm;
    MhStepper stLeftGold, stLeftGoldExit, stGoldEnter, stGoldExit, stTriggerCd, stArmMs;
    MhStepper stVictimX, stVictimW, stVictimPct, stVictimMin;
    MhSliderRow sldArm, sldCenter;
    MhButton btnCalShow, btnCalHide, btnClearCal, btnResetCalibrate;
    Label lblMarkDesc, lblFeedDesc, lblFeedHint, lblMarkHint, lblFeedExtraHint;
    // 页 3 其他
    MhCard cardRunState, cardData, cardStartup, cardAbout;
    Label lblBigState, lblAboutName, lblAboutVer, lblAboutHint;
    MhToggleRow rowStartup;
    MhInfoRow rowStatKill, rowStatEvent;
    MhButton btnResetCount, btnOpenConfig, btnOpenLog, btnOpenHelp, btnResetDefaults, btnExit;

    // 启动/版本
    readonly StartupRegistration startupRegistration = new StartupRegistration(Application.StartupPath);
    bool syncingStartup = false;

    // ==================== 构造 ====================
    public KillSoundApp(string[] args)
    {
        startupArgs = args ?? new string[0];
        testMode = Array.IndexOf(startupArgs, "--test") >= 0;
        for (int ai = 0; ai < startupArgs.Length; ai++)
        {
            if (startupArgs[ai] == null || !startupArgs[ai].StartsWith("--test-seconds=", StringComparison.Ordinal)) continue;
            int ts;
            if (int.TryParse(startupArgs[ai].Substring("--test-seconds=".Length), out ts)) testModeSeconds = Math.Max(1, Math.Min(3600, ts));
        }
        showBoxOnStart = Array.IndexOf(startupArgs, "--box") >= 0;
        cfgPath = Path.Combine(Application.StartupPath, "config.ini");
        schemesPath = Path.Combine(Application.StartupPath, "方案.ini");
        calibrationPath = Path.Combine(Application.StartupPath, "本机校准.ini");
        helpPath = Path.Combine(Application.StartupPath, "文档", "使用说明.md");
        outDir = Path.Combine(Application.StartupPath, "运行记录");
        Directory.CreateDirectory(outDir);
        appLog = new AsyncLogWriter(outDir, "运行日志.txt", 8L * 1024 * 1024, 2);
        try { Application.ApplicationExit += delegate { ShutdownLog(); }; } catch { }
        LoadConfig();
        capture = new ScreenCaptureService(captureBackendMode, Log);
        aimHudGdi = new GdiScreenCapture();
        LoadCalibration();
        LoadSchemes();
        LoadSoundLibrary();
        ResolveMissingBuiltInSounds();
        WriteConfig();
        WriteSchemes();
        BuildUi();
        SetupTray();
        RefreshShellIcon();
        RepairNotifyIconAumidCache();
        SyncUiFromConfig();
        uiReady = true;
        libraryFingerprint = ComputeLibraryFingerprint();
        libraryMonitor = new SoundLibraryMonitor(SoundLibraryRoot, libraryFingerprint, OnLibraryMonitorChanged);
        libraryMonitor.Start();
        if (Array.IndexOf(startupArgs, "--advanced") >= 0) ShowTab(2);
        for (int ai = 0; ai < startupArgs.Length; ai++)
            if (startupArgs[ai].StartsWith("--tab=", StringComparison.Ordinal))
            { int tv; if (int.TryParse(startupArgs[ai].Substring(6), out tv)) ShowTab(tv); }
        if (Array.IndexOf(startupArgs, "--library") >= 0) ShowTab(0);
        UpdateStatusUi(true);
        StartCfgWatch();
        HandleCreated += delegate
        {
            try { int pref = 2; DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { }
            ApplyWindowRegion();
        };
        if (IsHandleCreated)
        {
            try { int pref2 = 2; DwmSetWindowAttribute(Handle, 33, ref pref2, 4); } catch { }
            ApplyWindowRegion();
        }

        timer = new System.Windows.Forms.Timer();
        timer.Interval = UiTickIntervalMs;
        timer.Tick += OnTick;
        timer.Start();
        yoloMemoryTimer = new System.Threading.Timer(delegate
        {
            if (System.Threading.Interlocked.Exchange(ref yoloMaintenanceBusy, 1) != 0) return;
            try { if (!IsDisposed) YoloMemoryMaintenance(); }
            catch { }
            finally { System.Threading.Interlocked.Exchange(ref yoloMaintenanceBusy, 0); }
        }, null, 400, 400);
        ConfigureYoloRuntime();
        StartMarkerThread();
        StartNudgePoll();
        MaybeWarmSounds();
        if (showBoxOnStart) SetBoxes(true);
        if (Array.IndexOf(startupArgs, StartupRegistration.LaunchArgument) >= 0 || Array.IndexOf(startupArgs, "--tray") >= 0)
        {
            Hide();
        }
        if (Array.IndexOf(startupArgs, "--toasttest") >= 0)
        {
            System.Windows.Forms.Timer tt = new System.Windows.Forms.Timer();
            tt.Interval = 1300;
            tt.Tick += delegate
            {
                tt.Stop(); tt.Dispose();
                HideToTray();
                System.Windows.Forms.Timer tq = new System.Windows.Forms.Timer();
                tq.Interval = 1100;
                tq.Tick += delegate { tq.Stop(); tq.Dispose(); Log("toasttest 完成"); FlushLog(); Quit(); };
                tq.Start();
            };
            tt.Start();
        }
        Log("==== CODM 击杀音效助手（M HUB 风格版）启动 ====");
        Log("击杀音效：" + ShowPath(killSound) + "  音量=" + killVol + "%");
        Log("爆头音效：" + ShowPath(headshotSound) + "  音量=" + headshotVol + "%");
        if (yoloCfg == null || !yoloCfg.IsYolo)
        {
            Log("判定方式：" + MethodName(killMethod) + "  红叉采样=" + markSampleMs + "ms  进入确认=" + enterConfirm + "帧  冷却=" + triggerCd + "ms");
            Log("精准识别：" + (precisionEnabled ? "已启用" : "关闭") + "（红叉形状评分 + 新帧确认；金色 ID 行使用淡金阈值）");
            Rectangle mr = MarkRect();
            Log("标记框：(" + mr.X + "," + mr.Y + ") " + mr.Width + "×" + mr.Height + "  臂阈值≥" + markArmMin + "  中心≤" + markCenterMax);
            Log("击杀栏框：左区X=" + feedX + " 宽=" + feedW + " 行1Y=" + rowY[0] + " 行2Y=" + rowY[1] + " 行3Y=" + rowY[2] + " 行高=" + rowH + " 行数=" + slotCount);
        }
        Log("音效方案：" + activeScheme + "（共 " + schemes.Count + " 个）");
        LogYoloStartupConfig();
        FlushLog();
    }

    // ==================== 配置 ====================
    static string DefaultHeadshotSound()
    {
        const string path = @"D:\游戏音效合集\COD_黑色行动冷战\02_爆头击杀\k_bocw_headshot-01.wav";
        return File.Exists(path) ? path : "";
    }

    static string MethodName(int m) { return m == 0 ? "准星击杀标记" : m == 1 ? "左侧击杀栏" : "两者都用"; }
    static string ShowPath(string p) { return string.IsNullOrEmpty(p) ? "(未设置)" : p; }

    void ResetConfigDefaults()
    {
        killSound = ""; headshotSound = DefaultHeadshotSound(); killVol = 100; headshotVol = 100; soundEnabled = true;
        killMethod = 0; feedX = 36; feedW = 297; rowH = 34; slotCount = 3;
        rowY[0] = 496; rowY[1] = 556; rowY[2] = 602;
        sampleMs = 20; enterConfirm = 3; triggerCd = 500; armMs = 200;
        nameZoneW = 56; leftGoldEnter = 45; leftGoldExit = 15; goldEnter = 250; goldExit = 120;
        markOffX = 0; markOffY = 0; markW = 120; markH = 120;
        markArmMin = 40; markCenterMax = 30; markConfirm = 1; markRearmMs = 120; precisionEnabled = true; precisePending = false; redEnhanceEnabled = false;
        yoloCfg = new YoloConfig();
        markSampleMs = 6; markPairMs = 600; dualPairMs = 500; dualCooldownMs = 150;
        mpForegroundOnly = true; shiftDetectEnabled = false;
        victimX = 340; victimW = 300; victimMinPx = 60; victimChangeRatio = 0.20;
        debugLogEnabled = false;
        captureBackendMode = "auto";
        adaptiveCapture = true; captureNormalMs = 16; captureIdleMs = 33; captureHoldMs = 700;
        nudgeMarkTarget = false;
    }

    void LoadConfig()
    {
        ResetConfigDefaults();
        if (!File.Exists(cfgPath)) { SyncCadenceConfig(); return; }
        bool newHeadFile = false, newHeadVol = false;
        string legacyHeadFile = null; int legacyHeadVol = -1;
        string[] inputLines = cfgInputLines ?? File.ReadAllLines(cfgPath, Encoding.UTF8);
        foreach (string raw in inputLines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';' || line[0] == '[') continue;
            int i = line.IndexOf('=');
            if (i <= 0) continue;
            string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
            int hash = v.IndexOf(" #"); if (hash < 0) hash = v.IndexOf("\t#");
            if (hash > 0) v = v.Substring(0, hash).Trim();
            else if (v.StartsWith("#")) v = "";
            int iv; double dv;
            switch (k)
            {
                case "击杀音效": killSound = v; break;
                case "击杀音效音量": if (int.TryParse(v, out iv)) killVol = Math.Max(0, Math.Min(100, iv)); break;
                case "爆头音效": headshotSound = v; newHeadFile = true; break;
                case "爆头音量": if (int.TryParse(v, out iv)) { headshotVol = Math.Max(0, Math.Min(100, iv)); newHeadVol = true; } break;
                case "多人爆头音效": legacyHeadFile = v; break;
                case "多人爆头音量": if (int.TryParse(v, out iv)) legacyHeadVol = Math.Max(0, Math.Min(100, iv)); break;
                case "启用声音": soundEnabled = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase)); break;
                case "判定方式": killMethod = v.IndexOf("栏") >= 0 ? 1 : (v.IndexOf("两者") >= 0 || v.IndexOf("都") >= 0) ? 2 : (v == "1" ? 1 : 0); break;
                case "采样间隔毫秒": if (int.TryParse(v, out iv)) sampleMs = Math.Max(10, Math.Min(200, iv)); break;
                case "进入确认帧数": if (int.TryParse(v, out iv)) enterConfirm = Math.Max(1, Math.Min(60, iv)); break;
                case "触发冷却毫秒": if (int.TryParse(v, out iv)) triggerCd = Math.Max(100, Math.Min(5000, iv)); break;
                case "再次武装毫秒": if (int.TryParse(v, out iv)) armMs = Math.Max(0, Math.Min(3000, iv)); break;
                case "多人仅游戏前台": mpForegroundOnly = v != "0"; break;
                case "左区X": if (int.TryParse(v, out iv)) feedX = Math.Max(0, Math.Min(2500, iv)); break;
                case "左区宽": if (int.TryParse(v, out iv)) feedW = Math.Max(20, Math.Min(1200, iv)); break;
                case "行1Y": if (int.TryParse(v, out iv)) rowY[0] = Math.Max(0, Math.Min(1430, iv)); break;
                case "行2Y": if (int.TryParse(v, out iv)) rowY[1] = Math.Max(0, Math.Min(1430, iv)); break;
                case "行3Y": if (int.TryParse(v, out iv)) rowY[2] = Math.Max(0, Math.Min(1430, iv)); break;
                case "行高": if (int.TryParse(v, out iv)) rowH = Math.Max(10, Math.Min(200, iv)); break;
                case "行数": if (int.TryParse(v, out iv)) slotCount = Math.Max(1, Math.Min(3, iv)); break;
                case "名字区宽": if (int.TryParse(v, out iv)) nameZoneW = Math.Max(10, Math.Min(280, iv)); break;
                case "行首金阈值": if (int.TryParse(v, out iv)) leftGoldEnter = Math.Max(5, Math.Min(2000, iv)); break;
                case "行首金退出阈值": if (int.TryParse(v, out iv)) leftGoldExit = Math.Max(1, Math.Min(2000, iv)); break;
                case "金色进入阈值": if (int.TryParse(v, out iv)) goldEnter = Math.Max(40, Math.Min(5000, iv)); break;
                case "金色退出阈值": if (int.TryParse(v, out iv)) goldExit = Math.Max(10, Math.Min(5000, iv)); break;
                case "满列换行检测": shiftDetectEnabled = v == "1" || v.ToLower() == "true" || v.IndexOf("开") >= 0; break;
                case "受害区X": if (int.TryParse(v, out iv)) victimX = Math.Max(0, Math.Min(2500, iv)); break;
                case "受害区宽": if (int.TryParse(v, out iv)) victimW = Math.Max(60, Math.Min(1200, iv)); break;
                case "红字变化阈值": if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dv)) victimChangeRatio = Math.Max(0.05, Math.Min(0.90, dv)); break;
                case "红字最小像素": if (int.TryParse(v, out iv)) victimMinPx = Math.Max(20, Math.Min(5000, iv)); break;
                case "标记X偏移": if (int.TryParse(v, out iv)) markOffX = Math.Max(-1000, Math.Min(1000, iv)); break;
                case "标记Y偏移": if (int.TryParse(v, out iv)) markOffY = Math.Max(-1000, Math.Min(1000, iv)); break;
                case "标记框宽": if (int.TryParse(v, out iv)) markW = Math.Max(60, Math.Min(600, iv)); break;
                case "标记框高": if (int.TryParse(v, out iv)) markH = Math.Max(60, Math.Min(600, iv)); break;
                case "标记臂阈值": if (int.TryParse(v, out iv)) markArmMin = Math.Max(8, Math.Min(500, iv)); break;
                case "标记中心上限": if (int.TryParse(v, out iv)) markCenterMax = Math.Max(0, Math.Min(500, iv)); break;
                case "标记确认帧数": if (int.TryParse(v, out iv)) markConfirm = Math.Max(1, Math.Min(10, iv)); break;
                case "红叉采样毫秒": if (int.TryParse(v, out iv)) markSampleMs = Math.Max(4, Math.Min(200, iv)); break;
                case "双通道配对毫秒": if (int.TryParse(v, out iv)) markPairMs = Math.Max(100, Math.Min(2000, iv)); break;
                case "同一击杀窗口毫秒": if (int.TryParse(v, out iv)) dualPairMs = Math.Max(0, Math.Min(2000, iv)); break;
                case "双通道冷却毫秒": if (int.TryParse(v, out iv)) dualCooldownMs = Math.Max(30, Math.Min(2000, iv)); break;
                case "精准识别": precisionEnabled = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase)); break;
                case "红度增强": redEnhanceEnabled = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase)); break;
                case "调试日志": debugLogEnabled = v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.IndexOf("开", StringComparison.Ordinal) >= 0; break;
                case "抓屏后端":
                    v = v.ToLowerInvariant();
                    if (v == "dxgi" || v == "gdi") captureBackendMode = v; else captureBackendMode = "auto";
                    break;
                case "自适应采样": adaptiveCapture = !(v == "0" || v.Equals("false", StringComparison.OrdinalIgnoreCase)); break;
                case "正常采样毫秒": if (int.TryParse(v, out iv)) captureNormalMs = Math.Max(8, Math.Min(200, iv)); break;
                case "无游戏采样毫秒": if (int.TryParse(v, out iv)) captureIdleMs = Math.Max(10, Math.Min(500, iv)); break;
                case "候选保持毫秒": if (int.TryParse(v, out iv)) captureHoldMs = Math.Max(100, Math.Min(5000, iv)); break;
            }
        }
        if (!newHeadFile && legacyHeadFile != null) headshotSound = legacyHeadFile;
        if (!newHeadVol && legacyHeadVol >= 0) headshotVol = legacyHeadVol;
        if (appLog != null) appLog.DebugEnabled = debugLogEnabled;
        yoloCfg = YoloConfig.Parse(inputLines);
        // YOLO only recognizes the center red-X marker; the legacy judgment-mode
        // selector is no longer exposed. Keep legacy config usable only when
        // the engine is actually switched to legacy.
        if (yoloCfg.IsYolo) killMethod = 0;
        SyncCadenceConfig();
    }

    void SyncCadenceConfig()
    {
        cadence.Adaptive = adaptiveCapture;
        cadence.FastMs = Math.Max(4, Math.Min(200, markSampleMs));
        cadence.NormalMs = Math.Max(8, Math.Min(200, captureNormalMs));
        cadence.IdleMs = Math.Max(10, Math.Min(500, captureIdleMs));
        cadence.HoldMs = Math.Max(100, Math.Min(5000, captureHoldMs));
    }

    void WriteConfig()
    {
        if (cfgReloading) return;
        try
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# ===== CODM 击杀音效助手（M HUB 风格版）配置文件 =====");
            sb.AppendLine("# 界面里改会自动保存；也可以直接改这个文件，程序会自动重新载入生效。");
            sb.AppendLine("# 音效方案另存于 方案.ini。");
            sb.AppendLine("[声音]");
            sb.AppendLine("击杀音效=" + killSound);
            sb.AppendLine("击杀音效音量=" + killVol);
            sb.AppendLine("爆头音效=" + headshotSound);
            sb.AppendLine("爆头音量=" + headshotVol);
            sb.AppendLine("启用声音=" + (soundEnabled ? "1" : "0"));
            sb.AppendLine();
            sb.AppendLine("[检测]");
            sb.AppendLine("# 判定方式：准星击杀标记 / 击杀栏 / 两者都用");
            sb.AppendLine("判定方式=" + MethodName(killMethod));
            sb.AppendLine("采样间隔毫秒=" + sampleMs);
            sb.AppendLine("进入确认帧数=" + enterConfirm);
            sb.AppendLine("触发冷却毫秒=" + triggerCd);
            sb.AppendLine("再次武装毫秒=" + armMs);
            sb.AppendLine("多人仅游戏前台=" + (mpForegroundOnly ? "1" : "0"));
            sb.AppendLine("# ---- 击杀栏框（2560x1440 参考坐标，按游戏窗口等比缩放）----");
            sb.AppendLine("左区X=" + feedX);
            sb.AppendLine("左区宽=" + feedW);
            sb.AppendLine("行1Y=" + rowY[0]);
            sb.AppendLine("行2Y=" + rowY[1]);
            sb.AppendLine("行3Y=" + rowY[2]);
            sb.AppendLine("行高=" + rowH);
            sb.AppendLine("行数=" + slotCount);
            sb.AppendLine("名字区宽=" + nameZoneW);
            sb.AppendLine("行首金阈值=" + leftGoldEnter);
            sb.AppendLine("行首金退出阈值=" + leftGoldExit);
            sb.AppendLine("金色进入阈值=" + goldEnter);
            sb.AppendLine("金色退出阈值=" + goldExit);
            sb.AppendLine("# 满列换行检测：击杀栏三行全是我时，用右侧被杀者红字变化认新击杀（默认关）");
            sb.AppendLine("满列换行检测=" + (shiftDetectEnabled ? "1" : "0"));
            sb.AppendLine("受害区X=" + victimX);
            sb.AppendLine("受害区宽=" + victimW);
            sb.AppendLine("红字变化阈值=" + victimChangeRatio.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            sb.AppendLine("红字最小像素=" + victimMinPx);
            sb.AppendLine("# ---- 准星击杀标记框（以屏幕正中为基准，2560x1440 参考坐标）----");
            sb.AppendLine("标记X偏移=" + markOffX);
            sb.AppendLine("标记Y偏移=" + markOffY);
            sb.AppendLine("标记框宽=" + markW);
            sb.AppendLine("标记框高=" + markH);
            sb.AppendLine("标记臂阈值=" + markArmMin);
            sb.AppendLine("标记中心上限=" + markCenterMax);
            sb.AppendLine("标记确认帧数=" + markConfirm);
            sb.AppendLine("红叉采样毫秒=" + markSampleMs);
            sb.AppendLine("双通道配对毫秒=" + markPairMs);
            sb.AppendLine("# 两者都用时：另一个通道在多少毫秒内响过就不重复响（0=关闭配对）");
            sb.AppendLine("同一击杀窗口毫秒=" + dualPairMs);
            sb.AppendLine("双通道冷却毫秒=" + dualCooldownMs);
            sb.AppendLine("精准识别=" + (precisionEnabled ? "1" : "0"));
                sb.AppendLine("红度增强=" + (redEnhanceEnabled ? "1" : "0"));
            sb.AppendLine("调试日志=" + (debugLogEnabled ? "1" : "0"));
            sb.AppendLine("抓屏后端=" + captureBackendMode);
            sb.AppendLine("自适应采样=" + (adaptiveCapture ? "1" : "0"));
            sb.AppendLine("正常采样毫秒=" + captureNormalMs);
            sb.AppendLine("无游戏采样毫秒=" + captureIdleMs);
            sb.AppendLine("候选保持毫秒=" + captureHoldMs);
            if (yoloCfg == null) yoloCfg = new YoloConfig();
            yoloCfg.AppendConfig(sb);
            AtomicConfigWrite(sb.ToString());
            try { cfgWriteTime = File.GetLastWriteTimeUtc(cfgPath); cfgWriteLen = new FileInfo(cfgPath).Length; } catch { }
        }
        catch (Exception ex) { Log("写配置失败：" + ex.Message); }
    }

    void AtomicConfigWrite(string content)
    {
        lock (cfgIoLock)
        {
            string temp = cfgPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, content, new UTF8Encoding(false));
                if (File.Exists(cfgPath)) File.Replace(temp, cfgPath, null); else File.Move(temp, cfgPath);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    void LoadCalibration()
    {
        if (!File.Exists(calibrationPath)) return;
        try { calibrationProfile = CalibrationProfile.Parse(File.ReadAllText(calibrationPath, Encoding.UTF8)); }
        catch (Exception ex) { Log("本机校准未加载，保留原坐标：" + ex.Message); }
    }

    // ==================== 音效方案 ====================
    void LoadSchemes()
    {
        schemes.Clear();
        activeScheme = "";
        if (File.Exists(schemesPath))
        {
            StringBuilder pending = null; string curName = "";
            foreach (string raw in File.ReadAllLines(schemesPath, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    FlushSchemeSection(curName, pending);
                    string head = line.Substring(1, line.Length - 2).Trim();
                    if (head.StartsWith("方案:")) { curName = head.Substring(3).Trim(); pending = new StringBuilder(); }
                    else { curName = ""; pending = null; }
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                if (curName.Length == 0)
                {
                    if (k == "方案") activeScheme = v;
                }
                else if (pending != null) pending.AppendLine(k + "=" + v);
            }
            FlushSchemeSection(curName, pending);
        }
        // 去重命名
        HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < schemes.Count; i++)
        {
            string baseName = schemes[i].Name.Length > 0 ? schemes[i].Name : "方案 " + (i + 1);
            string name = baseName; int n = 2;
            while (!seen.Add(name)) name = baseName + " (" + n++ + ")";
            schemes[i].Name = name;
            if (schemes[i].KillVol < 0 || schemes[i].KillVol > 100) schemes[i].KillVol = 100;
            if (schemes[i].HeadshotVol < 0 || schemes[i].HeadshotVol > 100) schemes[i].HeadshotVol = 100;
        }
        if (schemes.Count == 0)
        {
            SoundScheme s = new SoundScheme { Name = "默认方案", KillSound = killSound, KillVol = killVol, HeadshotSound = headshotSound, HeadshotVol = headshotVol };
            schemes.Add(s);
            activeScheme = s.Name;
            return;
        }
        SoundScheme active = FindScheme(activeScheme);
        if (active == null) { active = schemes[0]; activeScheme = active.Name; }
        // config.ini 里的声音设置优先：启动时用它刷新当前方案
        active.KillSound = killSound; active.KillVol = killVol; active.HeadshotSound = headshotSound; active.HeadshotVol = headshotVol;
    }

    void FlushSchemeSection(string name, StringBuilder body)
    {
        if (string.IsNullOrEmpty(name) || body == null) return;
        for (int i = 0; i < schemes.Count; i++) if (string.Equals(schemes[i].Name, name, StringComparison.OrdinalIgnoreCase)) return;
        SoundScheme s = new SoundScheme { Name = name };
        bool any = false;
        foreach (string raw in body.ToString().Split('\n'))
        {
            string line = raw.Trim(); if (line.Length == 0) continue;
            int eq = line.IndexOf('='); if (eq <= 0) continue;
            string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim(); int iv;
            if (k == "击杀音效") { s.KillSound = v; any = true; }
            else if (k == "击杀音效音量") { if (int.TryParse(v, out iv)) s.KillVol = Math.Max(0, Math.Min(100, iv)); any = true; }
            else if (k == "爆头音效") { s.HeadshotSound = v; any = true; }
            else if (k == "爆头音量") { if (int.TryParse(v, out iv)) s.HeadshotVol = Math.Max(0, Math.Min(100, iv)); any = true; }
        }
        if (any) schemes.Add(s);
    }

    SoundScheme FindScheme(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        for (int i = 0; i < schemes.Count; i++) if (string.Equals(schemes[i].Name, name, StringComparison.OrdinalIgnoreCase)) return schemes[i];
        return null;
    }

    void SyncActiveSchemeFromFields()
    {
        SoundScheme s = FindScheme(activeScheme);
        if (s == null) return;
        s.KillSound = killSound; s.KillVol = killVol; s.HeadshotSound = headshotSound; s.HeadshotVol = headshotVol;
    }

    void WriteSchemes()
    {
        try
        {
            SyncActiveSchemeFromFields();
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# ===== CODM 击杀音效助手 · 音效方案 =====");
            sb.AppendLine("# 每个方案保存一组「击杀音效 / 爆头音效 + 音量」；界面切换方案会立即应用。");
            sb.AppendLine("[当前]");
            sb.AppendLine("方案=" + activeScheme);
            foreach (SoundScheme s in schemes)
            {
                sb.AppendLine();
                sb.AppendLine("[方案:" + s.Name + "]");
                sb.AppendLine("击杀音效=" + s.KillSound);
                sb.AppendLine("击杀音效音量=" + s.KillVol);
                sb.AppendLine("爆头音效=" + s.HeadshotSound);
                sb.AppendLine("爆头音量=" + s.HeadshotVol);
            }
            string temp = schemesPath + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(schemesPath)) File.Replace(temp, schemesPath, null); else File.Move(temp, schemesPath);
        }
        catch (Exception ex) { Log("写方案失败：" + ex.Message); }
    }

    void SaveCurrentToScheme()
    {
        SyncActiveSchemeFromFields();
        WriteSchemes();
    }

    void ActivateScheme(string name)
    {
        if (string.Equals(name, activeScheme, StringComparison.OrdinalIgnoreCase)) return;
        SoundScheme target = FindScheme(name);
        if (target == null) return;
        SyncActiveSchemeFromFields();
        activeScheme = target.Name;
        killSound = target.KillSound; killVol = target.KillVol; headshotSound = target.HeadshotSound; headshotVol = target.HeadshotVol;
        WriteConfig();
        WriteSchemes();
        MaybeWarmSounds();
        SyncUiFromConfig();
        Log("已切换音效方案：" + activeScheme);
        FlushLog();
        ShowToast("已切换方案：" + activeScheme, Mh.GCheckCircle);
    }

    string UniqueSchemeName(string baseName)
    {
        string name = baseName; int n = 2;
        while (FindScheme(name) != null) name = baseName + " " + n++;
        return name;
    }

    void NewScheme()
    {
        int n = schemes.Count + 1;
        string def = UniqueSchemeName("方案 " + n);
        using (MhInputDialog dlg = new MhInputDialog("新建音效方案", "将以当前击杀 / 爆头音效设置创建新方案并立即启用。", def, "创建"))
        {
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(Left + (Width - dlg.Width) / 2, Top + (Height - dlg.Height) / 2);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            string name = dlg.ResultText;
            if (FindScheme(name) != null) { ShowToast("方案名称已存在：" + name, Mh.GInfo); return; }
            SyncActiveSchemeFromFields();
            SoundScheme s = new SoundScheme { Name = name, KillSound = killSound, KillVol = killVol, HeadshotSound = headshotSound, HeadshotVol = headshotVol };
            schemes.Add(s);
            activeScheme = name;
            WriteSchemes();
            RebuildSchemeList();
            Log("已新建并启用音效方案：" + name);
            FlushLog();
            ShowToast("已新建方案：" + name, Mh.GCheck);
        }
    }

    void RenameScheme(string name)
    {
        SoundScheme s = FindScheme(name);
        if (s == null) return;
        using (MhInputDialog dlg = new MhInputDialog("重命名音效方案", "输入新的方案名称。", s.Name, "保存"))
        {
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(Left + (Width - dlg.Width) / 2, Top + (Height - dlg.Height) / 2);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            string next = dlg.ResultText;
            if (string.Equals(next, s.Name, StringComparison.OrdinalIgnoreCase)) return;
            if (FindScheme(next) != null) { ShowToast("方案名称已存在：" + next, Mh.GInfo); return; }
            bool wasActive = string.Equals(s.Name, activeScheme, StringComparison.OrdinalIgnoreCase);
            s.Name = next;
            if (wasActive) activeScheme = next;
            WriteSchemes();
            RebuildSchemeList();
            Log("已重命名方案：" + name + " → " + next);
            FlushLog();
            ShowToast("已重命名：" + next, Mh.GEdit);
        }
    }

    void DuplicateScheme(string name)
    {
        SoundScheme src = FindScheme(name);
        if (src == null) return;
        string copyName = UniqueSchemeName(src.Name + " 副本");
        SyncActiveSchemeFromFields();
        schemes.Add(src.Clone(copyName));
        activeScheme = copyName;
        SoundScheme now = FindScheme(copyName);
        killSound = now.KillSound; killVol = now.KillVol; headshotSound = now.HeadshotSound; headshotVol = now.HeadshotVol;
        WriteConfig(); WriteSchemes(); MaybeWarmSounds(); SyncUiFromConfig();
        Log("已复制方案：" + name + " → " + copyName);
        FlushLog();
        ShowToast("已复制并启用：" + copyName, Mh.GCopy);
    }

    void DeleteScheme(string name)
    {
        if (schemes.Count <= 1) { ShowToast("至少保留一个音效方案", Mh.GInfo); return; }
        using (MhConfirmDialog dlg = new MhConfirmDialog("删除音效方案", "确定删除方案「" + name + "」吗？此操作只删除方案记录，不会删除音效文件。", "删除", true))
        {
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(Left + (Width - dlg.Width) / 2, Top + (Height - dlg.Height) / 2);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            SoundScheme s = FindScheme(name);
            if (s == null) return;
            bool wasActive = string.Equals(s.Name, activeScheme, StringComparison.OrdinalIgnoreCase);
            schemes.Remove(s);
            Log("已删除音效方案：" + name);
            if (wasActive)
            {
                SoundScheme next = schemes[0];
                activeScheme = next.Name;
                killSound = next.KillSound; killVol = next.KillVol; headshotSound = next.HeadshotSound; headshotVol = next.HeadshotVol;
                WriteConfig(); MaybeWarmSounds();
            }
            WriteSchemes(); SyncUiFromConfig();
            FlushLog();
            ShowToast("已删除方案：" + name, Mh.GDelete);
        }
    }

    void ShowSchemeMenu(string name, Control anchor)
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Renderer = new MhMenuRenderer();
        menu.ShowImageMargin = false; menu.Font = Mh.F10; menu.BackColor = Color.White;
        menu.Items.Add("重命名…", null, delegate { menu.Close(); RenameScheme(name); });
        menu.Items.Add("复制一份", null, delegate { menu.Close(); DuplicateScheme(name); });
        menu.Items.Add("删除方案", null, delegate { menu.Close(); DeleteScheme(name); });
        menu.Show(anchor, new Point(Math.Max(0, anchor.Width - 170), anchor.Height + 2));
    }

    // ==================== 音效文件 / 音量 ====================
    void SetSoundPath(bool headshot, string path)
    {
        if (headshot) { if (headshotSound == path) return; headshotSound = path; }
        else { if (killSound == path) return; killSound = path; }
        Log((headshot ? "爆头音效" : "击杀音效") + "=" + ShowPath(path));
        WriteConfig();
        SaveCurrentToScheme();
        MaybeWarmSounds();
        UpdateSoundUi();
    }

    void SetSoundVolume(bool headshot, int vol)
    {
        vol = Math.Max(0, Math.Min(100, vol));
        if (headshot) { if (headshotVol == vol) return; headshotVol = vol; }
        else { if (killVol == vol) return; killVol = vol; }
        WriteConfig();
        SaveCurrentToScheme();
        MaybeWarmSounds();
        UpdateSoundUi();
    }

    // ==================== 内置音效库 / 自定义音效文件夹 ====================
    string SoundLibraryRoot { get { return Path.Combine(Application.StartupPath, "音效库"); } }

    static bool IsBuiltInGameName(string game)
    {
        for (int i = 0; i < PreferredPackOrder.Length; i++)
            if (string.Equals(PreferredPackOrder[i], game, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static string PackDisplayName(SoundPack p)
    {
        return p == null ? "" : ((p.IsCustom ? "自定义 · " : "") + p.Game);
    }

    static bool IsSupportedAudioFile(string path)
    {
        string ext = Path.GetExtension(path);
        if (string.IsNullOrEmpty(ext)) return false;
        for (int i = 0; i < SoundAudioExts.Length; i++)
            if (string.Equals(ext, SoundAudioExts[i], StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool SameSoundPath(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    static bool IsUnderDir(string path, string dir)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(dir)) return false;
        try
        {
            string p = Path.GetFullPath(path), d = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
            return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static int NaturalCompare(string a, string b)
    {
        if (a == null) a = ""; if (b == null) b = "";
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                long va = 0, vb = 0;
                long.TryParse(a.Substring(si, i - si), out va);
                long.TryParse(b.Substring(sj, j - sj), out vb);
                if (va != vb) return va < vb ? -1 : 1;
                if ((i - si) != (j - sj)) return (i - si) < (j - sj) ? -1 : 1;
                continue;
            }
            char ca = char.ToLowerInvariant(a[i]), cb = char.ToLowerInvariant(b[j]);
            if (ca != cb) return ca < cb ? -1 : 1;
            i++; j++;
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    int PackOrderKey(string game)
    {
        for (int i = 0; i < PreferredPackOrder.Length; i++) if (string.Equals(PreferredPackOrder[i], game, StringComparison.OrdinalIgnoreCase)) return i;
        return 500;
    }

    void LoadSoundLibrary()
    {
        soundPacks.Clear(); soundLibraryError = "";
        string root = SoundLibraryRoot;
        if (!Directory.Exists(root)) { soundLibraryError = "未找到 音效库 文件夹"; return; }
        string[] dirs;
        try { dirs = Directory.GetDirectories(root); }
        catch (Exception ex) { soundLibraryError = "读取音效库失败"; Log("读取音效库失败：" + ex.Message); return; }
        List<SoundPack> all = new List<SoundPack>();
        foreach (string dir in dirs)
        {
            string game = Path.GetFileName(dir);
            string kd = FindCategoryDir(dir, "01_", "普通击杀");
            string hd = FindCategoryDir(dir, "02_", "爆头击杀");
            string[] kf = ListLibraryAudioFiles(kd), hf = ListLibraryAudioFiles(hd);
            if (kf.Length == 0 && hf.Length == 0) continue;
            all.Add(new SoundPack { Game = game, Dir = dir, KillFiles = kf, HeadFiles = hf, IsCustom = !IsBuiltInGameName(game) });
        }
        all.Sort(delegate(SoundPack a, SoundPack b)
        {
            // 排序：自定义完整包 → 自定义单侧包 → 内置完整包 → 内置单侧包（自定义包排最前，放进去即第一屏可见）
            int ra = (a.IsCustom ? 0 : 2) + ((a.HasKill && a.HasHead) ? 0 : 1);
            int rb = (b.IsCustom ? 0 : 2) + ((b.HasKill && b.HasHead) ? 0 : 1);
            if (ra != rb) return ra.CompareTo(rb);
            if (!a.IsCustom && !b.IsCustom)
            {
                int ka = PackOrderKey(a.Game), kb = PackOrderKey(b.Game);
                if (ka != kb) return ka.CompareTo(kb);
            }
            int nc = NaturalCompare(a.Game, b.Game);
            if (nc != 0) return nc;
            return StringComparer.OrdinalIgnoreCase.Compare(a.Game, b.Game);
        });
        soundPacks.AddRange(all);
        if (soundPacks.Count == 0) soundLibraryError = "音效库为空或未复制完整";
    }

    static string FindCategoryDir(string gameDir, string prefix, string keyword)
    {
        try
        {
            foreach (string d in Directory.GetDirectories(gameDir))
            {
                string n = Path.GetFileName(d);
                if (n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return d;
            }
            foreach (string d in Directory.GetDirectories(gameDir))
            {
                string n = Path.GetFileName(d);
                if (n.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return d;
            }
        }
        catch { }
        return null;
    }

    static string[] ListLibraryAudioFiles(string dir)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return new string[0];
        List<string> list = new List<string>();
        try
        {
            foreach (string f in Directory.GetFiles(dir)) if (IsSupportedAudioFile(f)) list.Add(f);
        }
        catch { }
        list.Sort(delegate(string a, string b)
        {
            int c = NaturalCompare(Path.GetFileName(a), Path.GetFileName(b));
            return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a, b);
        });
        return list.ToArray();
    }

    string ResolveBundledPath(string path)
    {
        if (string.IsNullOrEmpty(path) || File.Exists(path)) return null;
        string name;
        try { name = Path.GetFileName(path); } catch { return null; }
        if (string.IsNullOrEmpty(name)) return null;
        foreach (SoundPack p in soundPacks)
        {
            foreach (string f in p.KillFiles) if (string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase)) return f;
            foreach (string f in p.HeadFiles) if (string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase)) return f;
        }
        return null;
    }

    void ResolveMissingBuiltInSounds()
    {
        string k = ResolveBundledPath(killSound);
        if (k != null) { Log("击杀音效路径已解析到内置音效库：" + k); killSound = k; }
        string h = ResolveBundledPath(headshotSound);
        if (h != null) { Log("爆头音效路径已解析到内置音效库：" + h); headshotSound = h; }
    }

    SoundPack FindPackOfSound(string path, out int index)
    {
        index = -1;
        if (string.IsNullOrEmpty(path)) return null;
        foreach (SoundPack p in soundPacks)
        {
            for (int i = 0; i < p.KillFiles.Length; i++) if (SameSoundPath(p.KillFiles[i], path)) { index = i; return p; }
            for (int i = 0; i < p.HeadFiles.Length; i++) if (SameSoundPath(p.HeadFiles[i], path)) { index = i; return p; }
        }
        return null;
    }

    void DetectLibrarySelection()
    {
        int ki, hi;
        SoundPack kp = FindPackOfSound(killSound, out ki);
        SoundPack hp = FindPackOfSound(headshotSound, out hi);
        if (kp != null && hp != null)
        {
            if (ReferenceEquals(kp, hp)) { selectedPack = kp; selectedKillIdx = ki; selectedHeadIdx = hi; }
            else if (selectedPack == kp) { selectedKillIdx = ki; selectedHeadIdx = 0; }
            else if (selectedPack == hp) { selectedKillIdx = 0; selectedHeadIdx = hi; }
            else { selectedPack = kp; selectedKillIdx = ki; selectedHeadIdx = 0; }   // 两侧来自不同包：沿用击杀侧包做当前包
        }
        else if (kp != null) { selectedPack = kp; selectedKillIdx = ki; selectedHeadIdx = 0; }
        else if (hp != null) { selectedPack = hp; selectedKillIdx = 0; selectedHeadIdx = hi; }
        else selectedPack = null;
    }

    bool ApplySoundPair(string newKill, string newHead, bool setKill, bool setHead, string logText)
    {
        bool changed = false;
        if (setKill && !string.IsNullOrEmpty(newKill) && !SameSoundPath(killSound, newKill)) { killSound = newKill; changed = true; }
        if (setHead && !string.IsNullOrEmpty(newHead) && !SameSoundPath(headshotSound, newHead)) { headshotSound = newHead; changed = true; }
        if (!string.IsNullOrEmpty(logText)) Log(logText);
        if (changed)
        {
            WriteConfig();
            SaveCurrentToScheme();
            MaybeWarmSounds();
        }
        UpdateSoundUi();
        return changed;
    }

    void ApplyLibrarySelection(SoundPack pack, int killIdx, int headIdx)
    {
        if (pack == null) return;
        bool setK = pack.HasKill, setH = pack.HasHead;
        int ki = pack.HasKill ? Math.Max(0, Math.Min(pack.KillFiles.Length - 1, killIdx)) : 0;
        int hi = pack.HasHead ? Math.Max(0, Math.Min(pack.HeadFiles.Length - 1, headIdx)) : 0;
        string kPath = setK ? pack.KillFiles[ki] : null;
        string hPath = setH ? pack.HeadFiles[hi] : null;
        string reason = "应用音效包：" + (pack.IsCustom ? "自定义 · " : "") + pack.Game
            + (setK ? "  普通击杀=版本" + (ki + 1) + "（" + Path.GetFileName(kPath) + "）" : "  普通击杀=（该包无）")
            + (setH ? "  爆头=版本" + (hi + 1) + "（" + Path.GetFileName(hPath) + "）" : "  爆头=（该包无）");
        ApplySoundPair(kPath, hPath, setK, setH, reason);
        selectedPack = pack; selectedKillIdx = ki; selectedHeadIdx = hi;
        UpdateSoundUi();
        string note = "";
        if (!setH) note = "（该包无爆头击杀，保留原爆头音效）";
        else if (!setK) note = "（该包无普通击杀，保留原击杀音效）";
        ShowToast("已应用：" + PackDisplayName(pack) + " · " + (setK && setH ? "普通击杀 + 爆头音效" : setK ? "普通击杀" : "爆头音效") + note, Mh.GCheck);
        if (IsHandleCreated && curTab == 0 && pnlPages != null && pnlPages.ClientSize.Width > 100) LayoutAll();
    }

    void OnPackTileActivate(SoundPack pack)
    {
        if (pack == null) return;
        bool same = ReferenceEquals(selectedPack, pack);
        int ki = same ? selectedKillIdx : 0;
        int hi = same ? selectedHeadIdx : 0;
        ApplyLibrarySelection(pack, ki, hi);
    }

    void OnLibraryVariantClick(bool head, int idx)
    {
        if (selectedPack == null) return;
        SoundPack pack = selectedPack;
        string path = null;
        if (head && pack.HasHead && idx >= 0 && idx < pack.HeadFiles.Length) path = pack.HeadFiles[idx];
        if (!head && pack.HasKill && idx >= 0 && idx < pack.KillFiles.Length) path = pack.KillFiles[idx];
        if (path == null) return;
        string reason = "应用音效包（" + (head ? "爆头" : "普通击杀") + "版本" + (idx + 1) + "）：" + pack.Game + "  " + Path.GetFileName(path);
        ApplySoundPair(path, path, !head, head, reason);
        if (head) selectedHeadIdx = idx; else selectedKillIdx = idx;
        UpdateSoundUi();
        ShowToast("已切换：" + PackDisplayName(pack) + " · " + (head ? "爆头" : "普通击杀") + " 版本" + (idx + 1), Mh.GCheck);
        if (IsHandleCreated && curTab == 0 && pnlPages != null && pnlPages.ClientSize.Width > 100) LayoutAll();
    }

    void PreviewLibrarySide(bool head)
    {
        if (selectedPack == null) { PreviewSound(head); return; }
        string path = null;
        if (head && selectedPack.HasHead) path = selectedPack.HeadFiles[Math.Min(selectedPack.HeadFiles.Length - 1, Math.Max(0, selectedHeadIdx))];
        if (!head && selectedPack.HasKill) path = selectedPack.KillFiles[Math.Min(selectedPack.KillFiles.Length - 1, Math.Max(0, selectedKillIdx))];
        if (path == null) { ShowToast("该游戏包没有" + (head ? "爆头" : "普通击杀") + "音效文件", Mh.GInfo); return; }
        PlaySoundFile(path, head ? "试听·爆头音效" : "试听·击杀音效", head ? headshotVol : killVol);
        ShowToast("正在试听：" + Path.GetFileName(path), Mh.GPlay);
    }

    void OpenSoundLibraryFolder()
    {
        try { Directory.CreateDirectory(SoundLibraryRoot); } catch { }
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + SoundLibraryRoot + "\"") { UseShellExecute = true });
            ShowToast("已打开音效库文件夹：按默认格式放入自定义游戏目录即可出现在音效库", Mh.GFolderOpen);
        }
        catch (Exception ex)
        {
            Log("打开音效库文件夹失败：" + ex.Message);
            ShowToast("打开音效库文件夹失败：" + ex.Message, Mh.GInfo);
        }
    }

    string ComputeLibraryFingerprint()
    {
        return SoundLibraryMonitor.ComputeFingerprint(SoundLibraryRoot);
    }

    void OnLibraryMonitorChanged(string fp)
    {
        libraryMonitorPendingFp = fp;
        try
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke((MethodInvoker)ApplyLibraryMonitorChange);
        }
        catch { }
    }

    void ApplyLibraryMonitorChange()
    {
        if (libraryRefreshing || IsDisposed) return;
        string fp = libraryMonitorPendingFp;
        if (string.IsNullOrEmpty(fp)) return;
        libraryMonitorPendingFp = null;
        if (fp == libraryFingerprint) return;
        libraryFingerprint = fp;
        RefreshSoundLibraryFromDisk(false);
    }

    void RefreshSoundLibraryFromDisk(bool notify)
    {
        if (libraryRefreshing) return;
        libraryRefreshing = true;
        try
        {
            int oldCount = soundPacks.Count;
            LoadSoundLibrary();
            libraryFingerprint = ComputeLibraryFingerprint();
            libraryMonitorPendingFp = null;
            RebuildPackTiles();
            DetectLibrarySelection();
            UpdateSoundUi();
            if (IsHandleCreated && curTab == 0 && pnlPages != null && pnlPages.ClientSize.Width > 100) LayoutAll();
            int customCount = 0;
            foreach (SoundPack pk in soundPacks) if (pk.IsCustom) customCount++;
            if (notify || soundPacks.Count != oldCount) Log("音效库已重新载入：" + soundPacks.Count + " 个游戏包（自定义 " + customCount + " 个）");
            if (notify) ShowToast("音效库已刷新：" + soundPacks.Count + " 个游戏包（自定义 " + customCount + " 个）", Mh.GLibrary);
            else if (soundPacks.Count != oldCount) ShowToast("音效库已更新：共 " + soundPacks.Count + " 个游戏包", Mh.GLibrary);
        }
        catch (Exception ex) { Log("刷新音效库失败：" + ex.Message); }
        finally
        {
            libraryRefreshing = false;
            if (libraryMonitorPendingFp != null && IsHandleCreated && !IsDisposed)
            {
                try { BeginInvoke((MethodInvoker)ApplyLibraryMonitorChange); } catch { }
            }
        }
    }

    SoundTrimInfo GetTrimInfo(string path)
    {
        SoundTrimInfo ti = new SoundTrimInfo();
        if (string.IsNullOrEmpty(path) || !IsSupportedAudioFile(path)) return ti;
        string stamp;
        try
        {
            FileInfo fi = new FileInfo(path);
            if (!fi.Exists) return ti;
            stamp = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
        }
        catch { return ti; }
        SoundTrimInfo cached;
        if (trimInfoCache.TryGetValue(path, out cached) && cached.Stamp == stamp) return cached;
        ti.Stamp = stamp;
        int l, t, o, m;
        try
        {
            bool ok;
            if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) ok = SilenceTrimmer.AnalyzeWavFile(path, out l, out t, out o, out m);
            else ok = MediaDecoder.TryAnalyze(path, out l, out t, out o, out m);
            if (ok)
            {
                ti.Ok = true; ti.LeadMs = l; ti.TailMs = t; ti.OrigMs = o; ti.TrimmedMs = m;
            }
        }
        catch { }
        trimInfoCache[path] = ti;
        return ti;
    }

    string TrimSuffix(string path)
    {
        SoundTrimInfo t = GetTrimInfo(path);
        if (!t.Ok) return "";
        if (t.LeadMs < 5 && t.TailMs < 5) return " · 无需裁静音";
        string s = " · 已裁";
        if (t.LeadMs >= 5) s += "头 " + t.LeadMs + "ms";
        if (t.TailMs >= 5) s += (t.LeadMs >= 5 ? " / " : "") + "尾 " + t.TailMs + "ms";
        return s;
    }

    string TrimBrief(string path)
    {
        if (string.IsNullOrEmpty(path) || !IsSupportedAudioFile(path)) return "—";
        SoundTrimInfo t = GetTrimInfo(path);
        if (!t.Ok) return "—";
        if (t.LeadMs < 5 && t.TailMs < 5) return "未裁";
        return (t.LeadMs >= 5 ? t.LeadMs + "ms" : "") + (t.TailMs >= 5 ? ((t.LeadMs >= 5 ? " / 尾 " : "尾 ") + t.TailMs + "ms") : "");
    }


    void BrowseSound(bool headshot)
    {
        using (OpenFileDialog dialog = new OpenFileDialog())
        {
            dialog.Title = headshot ? "选择爆头音效" : "选择击杀音效";
            dialog.Filter = "音频文件|*.wav;*.mp3;*.m4a;*.wma;*.aac;*.flac;*.ogg|WAV 音效 (*.wav)|*.wav|所有文件|*.*";
            dialog.CheckFileExists = true;
            string current = headshot ? headshotSound : killSound;
            if (!string.IsNullOrEmpty(current))
            {
                try { string dir = Path.GetDirectoryName(current); if (Directory.Exists(dir)) dialog.InitialDirectory = dir; } catch { }
            }
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            SetSoundPath(headshot, dialog.FileName);
            ShowToast((headshot ? "爆头音效已更新：" : "击杀音效已更新：") + Path.GetFileName(dialog.FileName), Mh.GCheck);
        }
    }

    void PreviewSound(bool headshot)
    {
        string file = headshot ? headshotSound : killSound;
        int vol = headshot ? headshotVol : killVol;
        PlaySoundFile(file, headshot ? "试听·爆头音效" : "试听·击杀音效", vol);
        ShowToast(headshot ? "正在试听：爆头音效" : "正在试听：击杀音效", Mh.GPlay);
    }

    void TestAllSounds()
    {
        PlaySoundFile(killSound, "试听·击杀音效", killVol);
        ShowToast("正在试听：击杀音效 → 爆头音效", Mh.GPlay);
        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
        t.Interval = 1200;
        t.Tick += delegate
        {
            t.Stop(); t.Dispose();
            PlaySoundFile(headshotSound, "试听·爆头音效", headshotVol);
        };
        t.Start();
    }

    void MaybeWarmSounds()
    {
        string sig = killSound + "\n" + killVol + "\n" + headshotSound + "\n" + headshotVol;
        if (sig == warmSoundSignature) return;
        warmSoundSignature = sig;
        WarmKillAudio();
    }

    void WarmKillAudio()
    {
        lock (mpAudioConfigLock)
        {
            if (mpKillPlayer == null) mpKillPlayer = new LatencyAudio(OnEngineLog);
            mpKillPlayer.UpdateBank(new[] { killSound, headshotSound }, new[] { killVol, headshotVol });
        }
        UpdateEnginePreloadText();
    }

    void UpdateEnginePreloadText()
    {
        int wav = 0, total = 0;
        string[] paths = { killSound, headshotSound };
        foreach (string p in paths)
        {
            if (string.IsNullOrEmpty(p)) continue;
            total++;
            if (p.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) wav++;
        }
        enginePreloadText = total + " 个音频：WAV 直读 " + wav + " · 其他格式 MediaFoundation 解码；全部静音裁剪后走常驻通道";
    }

    void OnEngineLog(string line)
    {
        Log(line);
        try
        {
            int i = line.IndexOf("WASAPI");
            if (i >= 0 && line.IndexOf("周期=") >= 0) engineModeText = "WASAPI 低延迟常驻";
            else if (line.IndexOf("设备不可用") >= 0) engineModeText = "输出设备不可用，已回退";
            else if (line.IndexOf("未就绪") >= 0) engineModeText = "常驻通道未就绪，已回退 WinMM";
            else if (line.IndexOf("默认输出设备已变化") >= 0 || line.IndexOf("默认输出设备变化") >= 0) engineModeText = "默认输出设备变化，正在重连…";
            int j = line.IndexOf("请求到送入系统缓冲=");
            if (j >= 0) engineSubmitText = line.Substring(j).Trim();
        }
        catch { }
    }

    bool TryKillAudio(string file, string label, int volume)
    {
        mpLastAudioRoute = "WinMM";
        if (string.IsNullOrEmpty(label) || !IsSupportedAudioFile(file)) return false;
        LatencyAudio player = mpKillPlayer;
        if (player != null && player.TryPlay(file, volume)) { mpLastAudioRoute = "WASAPI常驻"; return true; }
        if (player != null) player.Cancel();
        mpLastAudioRoute = "WinMM兜底";
        int now = Environment.TickCount;
        if (unchecked(now - mpAudioFallbackAt) > 5000)
        {
            mpAudioFallbackAt = now;
            Log("[音效引擎] 常驻播放器未就绪，本次回退 WinMM；文件=" + file);
        }
        return false;
    }

    // ==================== 播放 ====================
    void PlaySoundFile(string file, string label = "", int vol = -1)
    {
        if (!soundEnabled) { Log("（启用声音=0，已跳过播放）"); return; }
        if (vol < 0) vol = 100;
        if (vol > 100) vol = 100;
        if (string.IsNullOrEmpty(file)) { Log("⚠ 没有设置音效" + (label.Length > 0 ? "（" + label + "）" : "") + "，本次不播放"); FlushLog(); return; }
        if (vol == 0) { Log("（音量=0%，本次不播放" + (label.Length > 0 ? " " + label : "") + "）"); return; }
        if (TryKillAudio(file, label, vol)) return;
        try
        {
            if (!File.Exists(file)) { Log("⚠ 音效文件不存在" + (label.Length > 0 ? "（" + label + "）" : "") + ": " + file); FlushLog(); return; }
            if (file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                bool ok = PlayWavWithVolume(file, vol);
                if (!ok) ok = PlaySound(file, IntPtr.Zero, SND_ASYNC | SND_FILENAME | SND_NODEFAULT);
                if (!ok) Log("⚠ WAV播放失败(可能不是标准WAV)：" + file);
                else Log("♪ 播放" + (label.Length > 0 ? " " + label : "") + "：" + file + "   音量=" + vol + "%" + (lastPlayPeak >= 0 ? "（送出采样峰值 " + lastPlayPeak + "/32767）" : ""));
            }
            else
            {
                // 非 WAV（MP3 等）：Windows Media Foundation 解码 → 同一波形静音裁剪 → WinMM 预载缓存播放
                bool decodedOk = false;
                if (MediaDecoder.IsNonWavSupported(file))
                {
                    try { decodedOk = PlayWavWithVolume(file, vol); }
                    catch (Exception dex) { Log("[音效引擎] 非 WAV 解码/裁剪失败，回退 WPF/MCI：" + dex.Message); decodedOk = false; }
                }
                if (decodedOk)
                {
                    mpLastAudioRoute = "WinMM";
                    Log("♪ 播放" + (label.Length > 0 ? " " + label : "") + "：" + file + "   音量=" + vol + "%（MediaFoundation 解码 + 静音裁剪）" + (lastPlayPeak >= 0 ? "（送出采样峰值 " + lastPlayPeak + "/32767）" : ""));
                }
                else
                {
                    int generation = System.Threading.Interlocked.CompareExchange(ref eventAudioGeneration, 0, 0);
                    mpLastAudioRoute = "WPF/MCI";
                    OnUi(delegate { if (generation == eventAudioGeneration && soundEnabled) PlayMp3OnUi(file, label, vol); });
                }
            }
        }
        catch (Exception ex) { Log("播放失败: " + ex.Message); }
    }

    bool PlayWavWithVolume(string file, int vol)
    {
        try { int peak; bool played = wavCache.Play(file, vol, out peak); lastPlayPeak = peak; return played; }
        catch (Exception ex) { Log("[WAV缓存] " + ex.Message); return false; }
    }

    void PlayMp3OnUi(string file, string label, int vol)
    {
        try
        {
            PlayWithWpf(file, label, vol);
            wpfSfxCheckAt = Environment.TickCount + 1500;
            wpfSfxCheckLabel = label;
            wpfSfxLastFile = file;
        }
        catch (Exception wex)
        {
            Log("⚠ WPF播放失败，改用MCI: " + wex.Message);
            PlayWithMci(file, label);
        }
    }

    void PlayWithWpf(string file, string label, int vol)
    {
        System.Windows.Media.MediaPlayer mp = wpfSfx;
        if (mp == null)
        {
            mp = new System.Windows.Media.MediaPlayer();
            wpfSfx = mp;
            string failFile = file;
            mp.MediaFailed += (object o, System.Windows.Media.ExceptionEventArgs e) =>
                Log("⚠ WPF解码失败(音效): " + failFile + " → " + e.ErrorException.Message);
        }
        try { mp.Stop(); } catch { }
        try { mp.Close(); } catch { }
        mp.Open(new Uri(file));
        mp.Volume = Math.Max(0.0, Math.Min(1.0, vol / 100.0));
        mp.Play();
        Log("♪ 播放" + (label.Length > 0 ? " " + label : "") + "：" + file + "   音量=" + vol + "%（WPF）");
    }

    void PlayWithMci(string file, string label)
    {
        try
        {
            string alias = "xq" + (Environment.TickCount % 1000000);
            int r1 = mciSendString("open \"" + file + "\" alias " + alias, null, 0, IntPtr.Zero);
            if (r1 != 0) { Log("⚠ MCI打开失败(返回码" + r1 + ")：" + file); return; }
            int r2 = mciSendString("play " + alias, null, 0, IntPtr.Zero);
            if (r2 != 0) { Log("⚠ MCI播放失败(返回码" + r2 + ")：" + file); try { mciSendString("close " + alias, null, 0, IntPtr.Zero); } catch { } return; }
            mciAliases.Add(alias); mciTimes.Add(Environment.TickCount);
            Log("♪ 播放" + (label.Length > 0 ? " " + label : "") + "：" + file + "（MCI兜底，不支持调音量）");
        }
        catch (Exception ex) { Log("⚠ MCI异常: " + ex.Message); }
    }

    void CleanupMci()
    {
        for (int i = mciAliases.Count - 1; i >= 0; i--)
        {
            if (Environment.TickCount - mciTimes[i] > 15000)
            {
                try { mciSendString("close " + mciAliases[i], null, 0, IntPtr.Zero); } catch { }
                mciAliases.RemoveAt(i); mciTimes.RemoveAt(i);
            }
        }
    }

    void CancelEventAudio()
    {
        System.Threading.Interlocked.Increment(ref eventAudioGeneration);
        wpfSfxCheckAt = 0;
        if (mpKillPlayer != null) mpKillPlayer.Cancel();
        OnUi(delegate
        {
            try { if (wpfSfx != null) { wpfSfx.Stop(); wpfSfx.Close(); wpfSfx = null; } } catch { }
            try { PlaySound(null, IntPtr.Zero, 0); } catch { }
            for (int i = mciAliases.Count - 1; i >= 0; i--) { try { mciSendString("stop " + mciAliases[i], null, 0, IntPtr.Zero); mciSendString("close " + mciAliases[i], null, 0, IntPtr.Zero); } catch { } }
            mciAliases.Clear(); mciTimes.Clear();
        });
    }

    // ==================== 日志 ====================
    internal void Log(string msg)
    {
        AsyncLogWriter w = appLog;
        if (w != null) w.Write(msg, false);
    }

    internal bool DebugLogEnabled
    {
        get { AsyncLogWriter w = appLog; return w != null && w.DebugEnabled; }
    }

    internal void LogDebug(string msg)
    {
        AsyncLogWriter w = appLog;
        if (w != null) w.Write(msg, true);
    }

    internal void FlushLog()
    {
        AsyncLogWriter w = appLog;
        if (w != null) w.RequestFlush();
        lastLogFlush = DateTime.Now;
    }

    void ShutdownLog()
    {
        AsyncLogWriter w = appLog;
        appLog = null;
        if (w == null) return;
        try { w.Shutdown(); } catch { }
        try { w.Dispose(); } catch { }
    }

    void OnUi(Action action)
    {
        if (action == null) return;
        try
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { try { action(); } catch { } });
        }
        catch { }
    }

    // ==================== 托盘 / 窗口控制 ====================
    Icon LoadAppIcon(bool small)
    {
        // 优先读取内嵌的 应用图标.ico（/resource:应用图标.ico,app.ico），不依赖系统图标缓存
        try
        {
            using (Stream s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            {
                if (s != null)
                {
                    if (small)
                    {
                        int sz = Math.Max(16, SystemInformation.SmallIconSize.Width);
                        return new Icon(s, sz, sz);
                    }
                    return new Icon(s, 48, 48);
                }
            }
        }
        catch { }
        try
        {
            Icon assoc = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (assoc != null)
            {
                if (!small) return assoc;
                using (assoc) return new Icon(assoc, SystemInformation.SmallIconSize.Width, SystemInformation.SmallIconSize.Height);
            }
        }
        catch { }
        return MakeIcon();
    }

    // 兜底手绘：新图标（浅色圆角底 + 蓝色渐变块 + 白色声波 + 珊瑚红点）
    Icon MakeIcon()
    {
        try
        {
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    using (GraphicsPath outer = Mh.Round(new RectangleF(1, 1, 30, 30), 8f))
                    using (LinearGradientBrush ob = new LinearGradientBrush(new RectangleF(0, 0, 32, 32), Color.FromArgb(250, 251, 254), Color.FromArgb(219, 226, 239), 90f))
                        g.FillPath(ob, outer);
                    using (GraphicsPath tile = Mh.Round(new RectangleF(6f, 6f, 20f, 20f), 6f))
                    using (LinearGradientBrush tb = new LinearGradientBrush(new RectangleF(6, 6, 22, 22), Color.FromArgb(24, 64, 192), Color.FromArgb(88, 164, 255), 45f))
                        g.FillPath(tb, tile);
                    using (SolidBrush wb = new SolidBrush(Color.White))
                    {
                        g.FillRectangle(wb, 10.6f, 13f, 3f, 8f);
                        g.FillRectangle(wb, 14.5f, 10f, 3f, 13.5f);
                        g.FillRectangle(wb, 18.4f, 13f, 3f, 8f);
                    }
                    using (SolidBrush rb = new SolidBrush(Color.FromArgb(255, 94, 80)))
                        g.FillEllipse(rb, 21.2f, 8.2f, 4.6f, 4.6f);
                }
                IntPtr h = bmp.GetHicon();
                using (Icon tmp = Icon.FromHandle(h)) return (Icon)tmp.Clone();
            }
        }
        catch { return null; }
    }

    // 通知/任务栏/资源管理器若缓存了旧图标：通知 Shell 刷新本程序图标
    void RefreshShellIcon()
    {
        try { SHChangeNotify(0x00002000, 0x0005, Application.ExecutablePath, IntPtr.Zero); }
        catch { }
    }

    static bool ColorSignature(Bitmap bmp, out double r, out double g, out double b, out double blueFrac)
    {
        r = g = b = blueFrac = 0;
        int n = 0, blue = 0;
        int step = Math.Max(1, Math.Min(bmp.Width, bmp.Height) / 24);
        for (int y = 0; y < bmp.Height; y += step)
            for (int x = 0; x < bmp.Width; x += step)
            {
                Color c = bmp.GetPixel(x, y);
                if (c.A < 160) continue;
                r += c.R; g += c.G; b += c.B; n++;
                if (c.B > 150 && c.B - c.R > 25) blue++;
            }
        if (n < 4) return false;
        r /= n; g /= n; b /= n; blueFrac = (double)blue / n;
        return true;
    }

    // Windows 会为托盘气泡通知自动生成 NotifyIconGeneratedAumid_*（图标 PNG 缓存在 %TEMP%）。
    // 旧版本运行过的电脑会残留旧图标缓存：这里与内嵌新图标比对签名，过期则删除键与 PNG，下次通知由系统用当前图标重新生成。
    void RepairNotifyIconAumidCache()
    {
        try
        {
            Bitmap reference = appLogoBitmap;
            if (reference == null) return;
            double rr, rg, rb, rf;
            if (!ColorSignature(reference, out rr, out rg, out rb, out rf)) return;
            string exeName = Path.GetFileName(Application.ExecutablePath);
            string hostName = StartupRegistration.HostProcessName + ".exe";
            using (Microsoft.Win32.RegistryKey root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\AppUserModelId", true))
            {
                if (root == null) return;
                string[] names = root.GetSubKeyNames();
                foreach (string name in names)
                {
                    if (!name.StartsWith("NotifyIconGeneratedAumid_", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        using (Microsoft.Win32.RegistryKey key = root.OpenSubKey(name, false))
                        {
                            if (key == null) continue;
                            string display = key.GetValue("DisplayName") as string;
                            if (!string.Equals(display, exeName, StringComparison.OrdinalIgnoreCase) && !string.Equals(display, hostName, StringComparison.OrdinalIgnoreCase)) continue;
                            string iconUri = key.GetValue("IconUri") as string;
                            bool stale = true;
                            if (!string.IsNullOrEmpty(iconUri) && File.Exists(iconUri))
                            {
                                try
                                {
                                    using (Bitmap png = new Bitmap(iconUri))
                                    {
                                        double pr, pg, pb, pf;
                                        if (ColorSignature(png, out pr, out pg, out pb, out pf))
                                        {
                                            double dist = Math.Sqrt((pr - rr) * (pr - rr) + (pg - rg) * (pg - rg) + (pb - rb) * (pb - rb));
                                            if (dist < 70.0 && Math.Abs(pf - rf) < 0.25) stale = false;
                                        }
                                    }
                                }
                                catch { stale = true; }
                            }
                            if (!stale) continue;
                            try { if (!string.IsNullOrEmpty(iconUri) && File.Exists(iconUri)) File.Delete(iconUri); } catch { }
                            root.DeleteSubKeyTree(name, false);
                            Log("已清除旧的托盘通知图标缓存：" + name + "（" + (display ?? "") + "）");
                        }
                    }
                    catch (Exception exSub) { Log("清理通知图标缓存项失败：" + name + "：" + exSub.Message); }
                }
            }
        }
        catch (Exception ex) { Log("检查通知图标缓存失败：" + ex.Message); }
    }

    void SetupTray()
    {
        try
        {
            tray = new NotifyIcon();
            tray.Icon = LoadAppIcon(true);
            tray.Text = "击杀音效助手 - 运行中";
            tray.Visible = true;
            ContextMenu menu = new ContextMenu();
            menu.MenuItems.Add("打开主窗口", delegate { ShowMain(); });
            menu.MenuItems.Add("开始 / 停止检测", delegate { ToggleEnabled(); });
            menu.MenuItems.Add("显示 / 隐藏检测框", delegate { ToggleBox(); });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("试听击杀音效", delegate { PlaySoundFile(killSound, "试听·击杀音效", killVol); });
            menu.MenuItems.Add("试听爆头音效", delegate { PlaySoundFile(headshotSound, "试听·爆头音效", headshotVol); });
            menu.MenuItems.Add("打开日志文件夹", delegate { try { System.Diagnostics.Process.Start(outDir); } catch { } });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("退出程序", delegate { Quit(); });
            tray.ContextMenu = menu;
            tray.DoubleClick += delegate { ShowMain(); };
        }
        catch (Exception ex) { Log("托盘初始化失败：" + ex.Message); }
    }

    void HideToTray()
    {
        if (launchOverlay != null) EndLaunchAnimation();
        Hide();
        RepairNotifyIconAumidCache();
        if (tray != null)
        {
            tray.Visible = true;
            try { tray.ShowBalloonTip(1600, "CODM 击杀音效助手", "已缩到托盘继续检测。双击托盘图标可重新打开窗口。", ToolTipIcon.None); } catch { }
        }
        ShowToast("已缩到托盘，检测继续运行", Mh.GInfo);
    }

    void ShowMain()
    {
        bool wasLoaded = everShown;
        Show();
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        Activate(); BringToFront(); LayoutAll();
        if (launchOverlay != null) return;   // 首次显示已由 OnLoad 启动完整动画
        if (!wasLoaded) { everShown = true; StartLaunchAnimation(false); }
        else StartLaunchAnimation(true);
    }

    // ==================== 启动 / 打开动画（非线性） ====================
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (everShown) return;
        everShown = true;
        StartLaunchAnimation(false);
    }

    Bitmap LoadAppLogoBitmap()
    {
        try
        {
            using (Stream s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
            {
                if (s != null)
                {
                    using (Icon ic = new Icon(s, 256, 256)) return ic.ToBitmap();
                }
            }
        }
        catch { }
        try
        {
            Icon ic = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (ic != null) using (ic) return new Bitmap(ic.ToBitmap(), 256, 256);
        }
        catch { }
        try
        {
            Icon fb = MakeIcon();
            if (fb != null) using (fb) return new Bitmap(fb.ToBitmap(), 256, 256);
        }
        catch { }
        return null;
    }

    void StartLaunchAnimation(bool compact)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated || WindowState == FormWindowState.Minimized || ClientSize.Width < 200 || ClientSize.Height < 200) return;
            if (launchOverlay != null) EndLaunchAnimation();
            LayoutAll();
            Bitmap snap = null;
            try
            {
                snap = new Bitmap(ClientSize.Width, ClientSize.Height);
                DrawToBitmap(snap, new Rectangle(0, 0, snap.Width, snap.Height));
            }
            catch
            {
                if (snap != null) { try { snap.Dispose(); } catch { } snap = null; }
            }
            if (snap == null) return;
            float d = Math.Min(btnAppIcon.Width - 2f, btnAppIcon.Height - 5f);
            PointF target = new PointF(btnAppIcon.Left + (btnAppIcon.Width - d) / 2f + d / 2f, btnAppIcon.Top + 1f + d / 2f);
            LaunchOverlay overlay = new LaunchOverlay();
            overlay.Ui = snap;
            overlay.Logo = compact ? null : appLogoBitmap;
            overlay.Compact = compact;
            overlay.Target = target;
            overlay.TargetSize = d * 0.68f;
            overlay.Dock = DockStyle.Fill;
            overlay.Finished += delegate { EndLaunchAnimation(); };
            launchOverlay = overlay;
            Controls.Add(overlay);
            overlay.BringToFront();
            overlay.Prepare();
            overlay.Start(overlay.Handle);
            Log("[界面] 打开动画：" + (compact ? "托盘轻量" : "完整启动") + " " + (int)overlay.Duration + "ms（62Hz 帧时钟）");
        }
        catch { }
    }

    void EndLaunchAnimation()
    {
        LaunchOverlay ov = launchOverlay;
        launchOverlay = null;
        if (ov != null)
        {
            try { Log("[界面] 打开动画完成：" + ov.Stats()); FlushLog(); } catch { }
            try { Controls.Remove(ov); } catch { }
            try { ov.Dispose(); } catch { }
        }
        if (IsHandleCreated && !IsDisposed)
        {
            try { Invalidate(true); } catch { }
            try { UpdateStatusUi(true); } catch { }
        }
    }

    void ToggleEnabled()
    {
        enabled = !enabled;
        if (!enabled) CancelEventAudio();
        ResetDetectionState();
        UpdateToggleButton();
        if (tray != null) tray.Text = "击杀音效助手 - " + (enabled ? "运行中" : "已停止");
        Log("检测" + (enabled ? "已启动" : "已停止"));
        UpdateStatusUi(true);
        ShowToast(enabled ? "检测已启动" : "检测已停止", enabled ? Mh.GPlay : Mh.GStop);
        FlushLog();
    }

    void UpdateToggleButton()
    {
        if (btnToggle == null) return;
        btnToggle.Kind = enabled ? MhButtonKind.Dark : MhButtonKind.Blue;
        btnToggle.Glyph = Mh.G(enabled ? Mh.GStop : Mh.GPlay);
        btnToggle.Text = enabled ? "停止检测" : "开始检测";
        btnToggle.Invalidate();
    }

    void Quit()
    {
        enabled = false;
        markThreadRun = false;
        try
        {
            YoloMarkerPipeline yp = yoloPipeline;
            yoloPipeline = null;
            yoloMarkerMode = 0;
            if (yp != null) yp.Stop();
        }
        catch { }
        if (toast != null) { try { toast.HideNow(); toast.Dispose(); } catch { } toast = null; }
        if (mpKillPlayer != null) { try { mpKillPlayer.Dispose(); } catch { } mpKillPlayer = null; }
        try { if (libraryMonitor != null) { libraryMonitor.Dispose(); libraryMonitor = null; } } catch { }
        try { if (yoloMemoryTimer != null) { yoloMemoryTimer.Dispose(); yoloMemoryTimer = null; } } catch { }
        try { wavCache.Dispose(); } catch { }
        Log("退出程序  本次共判定击杀 " + killCount + " 次（其中爆头 " + headshotCount + " 次）");
        FlushLog();
        if (tray != null) tray.Visible = false;
        try { SetBoxes(false); } catch { }
        if (overlay != null) { try { overlay.Close(); } catch { } }
        try { if (capture != null) capture.Dispose(); } catch { }
        try { PlaySound(null, IntPtr.Zero, 0); } catch { }
        ShutdownLog();
        Application.Exit();
    }

    void SetOverlay(bool show)
    {
        try
        {
            if (show)
            {
                if (overlay == null || overlay.IsDisposed) overlay = new OverlayForm();
                overlay.SetStatus(enabled, killCount, headshotCount, lastAvgMs);
                overlay.Show(); overlay.BringToFront();
            }
            else if (overlay != null) overlay.Hide();
            UpdateBoxChecks();
        }
        catch { }
    }

    // ==================== 提示 / 窗口外壳 ====================
    void ShowToast(string text) { ShowToast(text, 0); }

    void ShowToast(string text, int glyph)
    {
        if (toast == null || toast.IsDisposed) return;
        if (!Visible || WindowState == FormWindowState.Minimized) return;
        try
        {
            Point anchor;
            if (pnlToolbar != null && pnlToolbar.Width > 0)
            {
                Point p = pnlToolbar.PointToScreen(new Point(pnlToolbar.Width / 2, 0));
                anchor = new Point(p.X, Top + 84);
            }
            else anchor = new Point(Left + Width / 2, Top + 84);
            toast.ShowToast(this, text, glyph, anchor);
        }
        catch { }
    }

    void ApplyWindowRegion()
    {
        try
        {
            if (WindowState == FormWindowState.Maximized) { Region = null; return; }
            using (GraphicsPath p = Mh.Round(new RectangleF(0, 0, Width, Height), 18f)) Region = new Region(p);
        }
        catch { }
    }

    void ToggleMaximize()
    {
        if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
        else
        {
            try { MaximizedBounds = Screen.FromControl(this).WorkingArea; } catch { }
            WindowState = FormWindowState.Maximized;
        }
    }

    void BeginWindowDrag()
    {
        try
        {
            if (WindowState == FormWindowState.Maximized)
            {
                Point cursor = Cursor.Position;
                double rx = (cursor.X - Left) / (double)Math.Max(1, Width);
                WindowState = FormWindowState.Normal;
                Left = cursor.X - (int)(Width * rx);
                Top = Math.Max(0, cursor.Y - 28);
            }
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
        }
        catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; HideToTray(); return; }
        base.OnFormClosing(e);
    }

    // ==================== 开机自启动 ====================
    void ReadStartupAtLogin()
    {
        if (rowStartup == null) return;
        syncingStartup = true;
        try
        {
            StartupState state = startupRegistration.Read();
            rowStartup.SetChecked(state != StartupState.Off, false);
            rowStartup.Enabled = true;
        }
        catch (Exception ex)
        {
            rowStartup.Enabled = false;
            Log("无法读取开机自启动：" + ex.Message);
        }
        finally { syncingStartup = false; }
    }

    void SaveStartupAtLogin(bool want)
    {
        if (syncingStartup) return;
        try { startupRegistration.Set(want); }
        catch (Exception ex)
        {
            Log("无法修改开机自启动：" + ex.Message);
            using (MhConfirmDialog dlg = new MhConfirmDialog("开机自启动", ex.Message, "知道了", false))
            {
                dlg.StartPosition = FormStartPosition.Manual;
                dlg.Location = new Point(Left + (Width - dlg.Width) / 2, Top + (Height - dlg.Height) / 2);
                if (dlg.ShowDialog(this) == DialogResult.OK) { }
            }
        }
        ReadStartupAtLogin();
        ShowToast(rowStartup.Checked ? "已开启开机自启动" : "已关闭开机自启动", Mh.GCheck);
    }

    // ==================== 判定方式 / 校准操作 ====================
    void SetKillMethod(int m)
    {
        if (m < 0 || m > 2) m = 0;
        if (killMethod == m) return;
        killMethod = m;
        ResetDetectionState();
        Log("✔ 判定方式已改为【" + MethodName(m) + "】");
        WriteConfig();
        SyncUiFromConfig();
        ShowToast("判定方式：" + MethodName(m), Mh.GCheckCircle);
        FlushLog();
    }

    void ResetAllSettings()
    {
        using (MhConfirmDialog dlg = new MhConfirmDialog("恢复全部默认设置", "将把音效、识别、校准参数全部恢复为默认值，并清除本机校准（原文件会改名备份为 .bak）。当前方案的音效路径与音量也会回到默认空值。", "恢复默认", true))
        {
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(Left + (Width - dlg.Width) / 2, Top + (Height - dlg.Height) / 2);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
        }
        ResetConfigDefaults();
        SyncCadenceConfig();
        if (appLog != null) appLog.DebugEnabled = debugLogEnabled;
        if (File.Exists(calibrationPath))
        {
            try { File.Move(calibrationPath, calibrationPath + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); }
            catch (Exception ex) { Log("本机校准备份失败：" + ex.Message); }
        }
        calibrationProfile = new CalibrationProfile();
        SetBoxes(false);
        SetOverlay(false);
        SyncActiveSchemeFromFields();
        WriteConfig();
        WriteSchemes();
        MaybeWarmSounds();
        ResetDetectionState();
        ConfigureYoloRuntime();
        SyncUiFromConfig();
        Log("已恢复全部默认设置");
        FlushLog();
        ShowToast("已恢复全部默认设置", Mh.GRefresh);
    }

    // 校准页「恢复默认」：只重置框位与阈值，并清除本机校准文件
    void ResetCalibrateDefaults()
    {
        using (MhConfirmDialog dlg = new MhConfirmDialog("恢复校准默认设置", "将把准星标记框、击杀栏框与全部阈值恢复为默认坐标，并清除本机校准（原文件会改名备份为 .bak）。不影响音效、判定方式与响应时序。", "恢复默认", false))
        {
            dlg.StartPosition = FormStartPosition.Manual;
            dlg.Location = new Point(Left + (Width - dlg.Width) / 2, Top + (Height - dlg.Height) / 2);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
        }
        markOffX = 0; markOffY = 0; markW = 120; markH = 120; markArmMin = 40; markCenterMax = 30; precisionEnabled = true; precisePending = false; nudgeMarkTarget = false;
        feedX = 36; feedW = 297; rowY[0] = 496; rowY[1] = 556; rowY[2] = 602; rowH = 34; slotCount = 3;
        nameZoneW = 56; sampleMs = 20; enterConfirm = 3;
        leftGoldEnter = 45; leftGoldExit = 15; goldEnter = 250; goldExit = 120;
        triggerCd = 500; armMs = 200;
        victimX = 340; victimW = 300; victimChangeRatio = 0.20; victimMinPx = 60;
        if (File.Exists(calibrationPath))
        {
            try
            {
                string backup = calibrationPath + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(calibrationPath, backup);
                Log("本机校准已备份并清除：" + Path.GetFileName(backup));
            }
            catch (Exception ex) { Log("本机校准备份失败：" + ex.Message); }
        }
        calibrationProfile = new CalibrationProfile();
        ResetDetectionState();
        WriteConfig();
        SyncUiFromConfig();
        Log("校准设置已恢复默认（标记框 120×120，击杀栏 左区X=36 宽=297 行 496/556/602 行高 34）");
        FlushLog();
        ShowToast("校准设置已恢复默认", Mh.GRefresh);
    }

    void ResetYoloRegionDefaults()
    {
        if (yoloCfg == null) yoloCfg = new YoloConfig();
        yoloCfg.RoiWidth = 480;
        yoloCfg.RoiHeight = 480;
        yoloCfg.RoiOffsetX = 0;
        yoloCfg.RoiOffsetY = 0;
        yoloCfg.Normalize();
        WriteConfig();
        SyncUiFromConfig();
        Log("YOLO 检测区域已恢复默认（480×480，偏移 0,0）");
        FlushLog();
        ShowToast("YOLO 检测区域已恢复默认", Mh.GRefresh);
    }

    // ==================== 校准预设模式（一级页按钮） ====================
    struct CalPreset
    {
        public int MarkW, MarkH, MarkArm, MarkCenter, FeedW, RowH, NameZone, SampleMs, EnterConfirm;
        public int LeftGold, LeftGoldExit, GoldEnter, GoldExit, TriggerCd, ArmMs, VictimX, VictimW, VictimPct, VictimMin;
        public CalPreset(int mw, int mh, int ma, int mc, int fw, int rh, int nz, int sm, int ec, int lg, int lgx, int ge, int gx, int cd, int am, int vx, int vw, int vp, int vm)
        {
            MarkW = mw; MarkH = mh; MarkArm = ma; MarkCenter = mc; FeedW = fw; RowH = rh; NameZone = nz; SampleMs = sm; EnterConfirm = ec;
            LeftGold = lg; LeftGoldExit = lgx; GoldEnter = ge; GoldExit = gx; TriggerCd = cd; ArmMs = am;
            VictimX = vx; VictimW = vw; VictimPct = vp; VictimMin = vm;
        }
    }
    // 标准=官方默认；灵敏=框更大/阈值更低（更易触发）；精准=框更小/阈值更高（更少误触发）
    static readonly CalPreset CalStandard = new CalPreset(120, 120, 40, 30, 297, 34, 56, 20, 3, 45, 15, 250, 120, 500, 200, 340, 300, 20, 60);
    static readonly CalPreset CalSensitive = new CalPreset(140, 140, 32, 38, 312, 38, 60, 15, 2, 40, 12, 200, 90, 400, 160, 336, 312, 16, 50);
    static readonly CalPreset CalPrecise = new CalPreset(106, 106, 48, 24, 286, 30, 54, 25, 4, 50, 18, 300, 150, 600, 240, 344, 292, 24, 75);

    static string CalPresetName(int idx) { return idx == 0 ? "标准校准" : idx == 1 ? "灵敏校准" : idx == 2 ? "精准校准" : "自定义校准"; }

    int CurrentCalPreset()
    {
        if (markOffX != 0 || markOffY != 0 || feedX != 36 || rowY[0] != 496 || rowY[1] != 556 || rowY[2] != 602 || slotCount != 3) return -1;
        CalPreset[] ps = { CalStandard, CalSensitive, CalPrecise };
        for (int i = 0; i < 3; i++)
        {
            CalPreset p = ps[i];
            if (markW == p.MarkW && markH == p.MarkH && markArmMin == p.MarkArm && markCenterMax == p.MarkCenter
                && feedW == p.FeedW && rowH == p.RowH && nameZoneW == p.NameZone && sampleMs == p.SampleMs && enterConfirm == p.EnterConfirm
                && leftGoldEnter == p.LeftGold && leftGoldExit == p.LeftGoldExit && goldEnter == p.GoldEnter && goldExit == p.GoldExit
                && triggerCd == p.TriggerCd && armMs == p.ArmMs && victimX == p.VictimX && victimW == p.VictimW
                && Math.Abs(victimChangeRatio - p.VictimPct / 100.0) < 0.0001 && victimMinPx == p.VictimMin) return i;
        }
        return -1;
    }

    void ClearLocalCalOverride()
    {
        if (!File.Exists(calibrationPath)) return;
        try
        {
            string backup = calibrationPath + ".bak";
            if (File.Exists(backup)) File.Delete(backup);
            File.Move(calibrationPath, backup);
            Log("本机校准覆盖已备份为 " + Path.GetFileName(backup) + "（切换校准模式时清除覆盖）");
        }
        catch (Exception ex) { Log("本机校准备份失败：" + ex.Message); }
        calibrationProfile = new CalibrationProfile();
    }

    void ApplyCalPreset(int idx)
    {
        if (idx < 0 || idx > 2) return;
        CalPreset p = idx == 0 ? CalStandard : idx == 1 ? CalSensitive : CalPrecise;
        markOffX = 0; markOffY = 0; feedX = 36; rowY[0] = 496; rowY[1] = 556; rowY[2] = 602; slotCount = 3;
        markW = p.MarkW; markH = p.MarkH; markArmMin = p.MarkArm; markCenterMax = p.MarkCenter;
        feedW = p.FeedW; rowH = p.RowH; nameZoneW = p.NameZone; sampleMs = p.SampleMs; enterConfirm = p.EnterConfirm;
        leftGoldEnter = p.LeftGold; leftGoldExit = p.LeftGoldExit; goldEnter = p.GoldEnter; goldExit = p.GoldExit;
        triggerCd = p.TriggerCd; armMs = p.ArmMs;
        victimX = p.VictimX; victimW = p.VictimW; victimChangeRatio = p.VictimPct / 100.0; victimMinPx = p.VictimMin;
        ClearLocalCalOverride();
        ResetDetectionState();
        WriteConfig();
        SyncUiFromConfig();
        Log("已切换校准模式：" + CalPresetName(idx) + "（标记框 " + p.MarkW + "×" + p.MarkH + " / 臂阈值 " + p.MarkArm + " / 中心 " + p.MarkCenter + " / 金色 " + p.GoldEnter + "/" + p.GoldExit + " / 冷却 " + p.TriggerCd + "ms）");
        FlushLog();
        ShowToast("已切换校准模式：" + CalPresetName(idx), Mh.GCheckCircle);
    }

    void ClearCalibration()
    {
        if (!File.Exists(calibrationPath)) { ShowToast("当前没有本机校准文件", Mh.GInfo); return; }
        try
        {
            string backup = calibrationPath + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
            File.Move(calibrationPath, backup);
            calibrationProfile = new CalibrationProfile();
            ResetDetectionState();
            Log("已清除本机校准（备份为 " + Path.GetFileName(backup) + "），恢复 config.ini 中的坐标。");
            ShowToast("已清除本机校准，恢复默认坐标", Mh.GCheckCircle);
            FlushLog();
            UpdateBoxes();
        }
        catch (Exception ex) { ShowToast("清除失败：" + ex.Message, Mh.GWarn); }
    }
}

partial class KillSoundApp
{
    // ==================== 界面构建（M HUB 风格） ====================
    Label Lbl(Control parent, string text, Color color, Font font, bool wrap = false)
    {
        Label l = new Label();
        l.Text = text; l.ForeColor = color; l.Font = font;
        l.BackColor = parent is MhCard ? Color.White : Color.Transparent;
        l.AutoSize = false; l.AutoEllipsis = !wrap; l.UseMnemonic = false;
        parent.Controls.Add(l);
        return l;
    }

    MhButton Btn(Control parent, string text, int glyph, MhButtonKind kind, EventHandler onClick)
    {
        MhButton b = new MhButton();
        b.Text = text; b.Glyph = glyph != 0 ? Mh.G(glyph) : ""; b.Kind = kind; b.Font = Mh.F105;
        if (onClick != null) b.Click += onClick;
        parent.Controls.Add(b);
        return b;
    }

    MhCard NewCard(Control parent, string title, string note = "")
    {
        MhCard c = new MhCard(); c.Title = title; c.Note = note ?? "";
        parent.Controls.Add(c);
        return c;
    }

    MhInfoRow NewInfo(Control parent, int glyph, string title)
    {
        MhInfoRow r = new MhInfoRow { Glyph = Mh.G(glyph), Title = title, BackColor = Color.White };
        parent.Controls.Add(r);
        return r;
    }

    MhStepper NewStep(Control parent, string title, int min, int max, int step, string suffix)
    {
        MhStepper s = new MhStepper { Title = title, Min = min, Max = max, Step = step, Suffix = suffix, Value = Math.Max(min, Math.Min(max, min)), LabelWidth = 84 };
        s.ValueChanged += delegate { if (uiReady && !uiSyncing) OnAdvancedChanged(); };
        parent.Controls.Add(s);
        return s;
    }

    MhSliderRow NewSlider(Control parent, string title, string desc, int min, int max, int step, string suffix, bool ownEvents)
    {
        MhSliderRow s = new MhSliderRow { Title = title, Desc = desc, Min = min, Max = max, Step = step, Suffix = suffix, Value = Math.Max(min, Math.Min(max, min)) };
        if (ownEvents) s.ValueChanged += delegate { if (uiReady && !uiSyncing) OnAdvancedChanged(); };
        parent.Controls.Add(s);
        return s;
    }

    void AttachDrag(Control c)
    {
        c.MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) BeginWindowDrag(); };
        c.DoubleClick += delegate { ToggleMaximize(); };
    }

    void BuildUi()
    {
        Text = "CODM 击杀音效助手";
        Font = Mh.F10;
        BackColor = Mh.Bg;
        ForeColor = Mh.Text;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1400, 820);
        DoubleBuffered = true;
        KeyPreview = true;
        Icon = LoadAppIcon(false);
        appLogoBitmap = LoadAppLogoBitmap();
        toast = new MhToast();
        tip = new ToolTip { InitialDelay = 350, AutoPopDelay = 6000, ShowAlways = true };

        BuildTopBar();
        BuildSidebar();
        BuildTabsAndPages();

        Resize += delegate
        {
            if (launchOverlay != null && launchOverlay.BaseSize != ClientSize) EndLaunchAnimation();
            if (btnWinMax != null)
            {
                btnWinMax.WinKind = WindowState == FormWindowState.Maximized ? 3 : 2;
                btnWinMax.Invalidate();
            }
            ApplyWindowRegion();
            LayoutAll();
        };
        MouseDown += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left && e.Y <= TopH + 20) BeginWindowDrag(); };
        DoubleClick += delegate(object s, EventArgs e) { if (Cursor.Position.Y - Top <= TopH + 20) ToggleMaximize(); };
        KeyDown += delegate(object s, KeyEventArgs ke)
        {
            if (launchOverlay != null) { EndLaunchAnimation(); ke.Handled = true; return; }
            if (ke.KeyCode == Keys.F8) { ToggleBox(); ke.Handled = true; }
        };

        RebuildSchemeList();
        ReadStartupAtLogin();
        UpdateToggleButton();
        LayoutAll();
    }

    void BuildTopBar()
    {
        Color glassInk = Color.FromArgb(46, 53, 65);
        btnAppIcon = new MhCircleButton { WinKind = 0, GlassStyle = 2, Image = appLogoBitmap, Cursor = Cursors.Default };
        Controls.Add(btnAppIcon);

        lblTopTitle = Lbl(this, "CODM 音效助手", Mh.Text, Mh.F15B);
        lblTopDot = Lbl(this, "●", Mh.Green, Mh.F10);
        lblTopStatus = Lbl(this, "检测运行中 · 检测模型", Mh.Text2, Mh.F105);
        AttachDrag(lblTopTitle); AttachDrag(lblTopDot); AttachDrag(lblTopStatus);
        AttachDrag(btnAppIcon);

        pnlToolbar = new MhPillBar();
        Controls.Add(pnlToolbar);
        btnToolTest = new MhCircleButton { Glyph = Mh.G(Mh.GPlay), GlassStyle = 1, IconColor = glassInk, GlyphSize = 12.5f };
        btnToolBox = new MhCircleButton { Glyph = Mh.G(Mh.GTarget), GlassStyle = 1, IconColor = glassInk, GlyphSize = 12.5f };
        btnToolLog = new MhCircleButton { Glyph = Mh.G(Mh.GFolderOpen), GlassStyle = 1, IconColor = glassInk, GlyphSize = 12.5f };
        btnToolHelp = new MhCircleButton { Glyph = Mh.G(Mh.GHelp), GlassStyle = 1, IconColor = glassInk, GlyphSize = 12.5f };
        btnToolGear = new MhCircleButton { Glyph = Mh.G(Mh.GGear), GlassStyle = 1, IconColor = glassInk, GlyphSize = 12.5f };
        pnlToolbar.Controls.Add(btnToolTest); pnlToolbar.Controls.Add(btnToolBox); pnlToolbar.Controls.Add(btnToolLog); pnlToolbar.Controls.Add(btnToolHelp); pnlToolbar.Controls.Add(btnToolGear);
        btnToolTest.Click += delegate { TestAllSounds(); };
        btnToolBox.Click += delegate { ToggleBox(); ShowToast(calBoxesShown ? "已显示检测框" : "已隐藏检测框", Mh.GTarget); };
        btnToolLog.Click += delegate { OpenPath(outDir, "日志文件夹"); };
        btnToolHelp.Click += delegate { OpenPath(helpPath, "使用说明.md"); };
        btnToolGear.Click += delegate { ShowTab(3); };
        tip.SetToolTip(btnToolTest, "试听全部音效");
        tip.SetToolTip(btnToolBox, "显示 / 隐藏检测框");
        tip.SetToolTip(btnToolLog, "打开日志文件夹");
        tip.SetToolTip(btnToolHelp, "打开使用说明");
        tip.SetToolTip(btnToolGear, "其他设置");

        btnToggle = new MhButton { Kind = MhButtonKind.Dark, Text = "停止检测", Glyph = Mh.G(Mh.GStop), Font = Mh.F11B };
        btnToggle.Click += delegate { ToggleEnabled(); };
        Controls.Add(btnToggle);

        btnWinMin = new MhCircleButton { WinKind = 1, GlassStyle = 2, IconColor = glassInk };
        btnWinMax = new MhCircleButton { WinKind = 2, GlassStyle = 2, IconColor = glassInk };
        btnWinClose = new MhCircleButton { WinKind = 4, GlassStyle = 2, IconColor = glassInk };
        Controls.Add(btnWinMin); Controls.Add(btnWinMax); Controls.Add(btnWinClose);
        btnWinMin.Click += delegate { WindowState = FormWindowState.Minimized; };
        btnWinMax.Click += delegate { ToggleMaximize(); };
        btnWinClose.Click += delegate { HideToTray(); };
        tip.SetToolTip(btnWinMin, "最小化");
        tip.SetToolTip(btnWinMax, "最大化 / 还原");
        tip.SetToolTip(btnWinClose, "缩到托盘（继续检测）");
    }

    void BuildSidebar()
    {
        btnSideNew = Btn(this, "新建方案", Mh.GAdd, MhButtonKind.Soft, delegate { NewScheme(); });
        btnSideNew.Font = Mh.F10;

        lblSideSchemes = Lbl(this, "音效方案", Mh.Text, Mh.F12B);

        pnlSchemes = new Panel();
        pnlSchemes.BackColor = Color.Transparent;
        pnlSchemes.MouseWheel += delegate(object s, MouseEventArgs e) { ScrollSchemes(e.Delta > 0 ? -54 : 54); };
        Controls.Add(pnlSchemes);
    }

    void BuildTabsAndPages()
    {
        tabBar = new MhTabBar { Titles = new[] { "音效", "识别", "校准", "其他" }, Glyphs = new[] { Mh.GVolume, Mh.GTarget, Mh.GBox, Mh.GGear }, BackColor = Mh.Bg };
        Controls.Add(tabBar);
        tabBar.SelectedIndexChanged += delegate { ShowTab(tabBar.SelectedIndex); };

        pnlPages = new Panel { BackColor = Mh.Bg };
        Controls.Add(pnlPages);
        for (int i = 0; i < 4; i++)
        {
            pagePanels[i] = new Panel { BackColor = Mh.Bg, Dock = DockStyle.Fill, Visible = i == 0 };
            pnlPages.Controls.Add(pagePanels[i]);
        }
        BuildSoundPage(pagePanels[0]);
        BuildRecognizePage(pagePanels[1]);
        BuildCalibratePage(pagePanels[2]);
        BuildOtherPage(pagePanels[3]);
    }

    void ShowTab(int idx)
    {
        idx = Math.Max(0, Math.Min(3, idx));
        curTab = idx;
        for (int i = 0; i < 4; i++) pagePanels[i].Visible = i == idx;
        if (idx >= 0 && idx < 4) pagePanels[idx].BringToFront();
        if (tabBar.SelectedIndex != idx) tabBar.SetSelected(idx, false);
        if (idx == 2 && calAdvancedPage != null) ShowCalSimple();   // 一级菜单总是从简化校准进入
        LayoutAll();
    }

    // ==================== 页 0：音效库（一级菜单） ====================
    void BuildSoundPage(Control page)
    {
        lblLibTitle = Lbl(page, "音效库", Mh.Text, Mh.F12B);
        btnCustomOpen = Btn(page, "打开音效库文件夹", Mh.GFolderOpen, MhButtonKind.White, delegate { OpenSoundLibraryFolder(); });
        btnCustomOpen.Font = Mh.F9;
        btnCustomApply = Btn(page, "刷新", Mh.GRefresh, MhButtonKind.White, delegate { RefreshSoundLibraryFromDisk(true); });
        btnCustomApply.Font = Mh.F9;
        tip.SetToolTip(btnCustomOpen, "打开 音效库 文件夹：自定义音效按默认格式放入即可出现在列表");
        tip.SetToolTip(btnCustomApply, "重新扫描 音效库 文件夹");

        cardLibGames = NewCard(page, "音效包");
        pnlPackScroll = new Panel { BackColor = Color.White, AutoScroll = true };
        cardLibGames.Controls.Add(pnlPackScroll);
        lblLibEmpty = Lbl(cardLibGames, "", Color.FromArgb(176, 104, 18), Mh.F9, true);
        lblLibEmpty.Visible = false;
        lblLibHint = Lbl(cardLibGames, "自定义音效放进 音效库 文件夹即出现在这里", Mh.Faint, Mh.F9);
        RebuildPackTiles();

        cardLibKills = NewCard(page, "普通击杀");
        pnlLibKillChips = new Panel { BackColor = Color.White, AutoScroll = true };
        cardLibKills.Controls.Add(pnlLibKillChips);
        lblLibKillEmpty = Lbl(cardLibKills, "选择左侧音效包", Mh.Faint, Mh.F9);
        lblLibKillEmpty.TextAlign = ContentAlignment.MiddleCenter;
        btnLibKillPreview = Btn(cardLibKills, "试听", Mh.GPlay, MhButtonKind.White, delegate { PreviewLibrarySide(false); });
        btnLibKillPreview.Font = Mh.F9;
        sldKill = new MhSliderRow { Title = "音量", Desc = "", Min = 0, Max = 100, Step = 1, Value = killVol, Suffix = "%" };
        sldKill.ValueChanged += delegate { if (!uiReady || uiSyncing) return; SetSoundVolume(false, sldKill.Value); };
        cardLibKills.Controls.Add(sldKill);

        cardLibHeads = NewCard(page, "爆头击杀");
        pnlLibHeadChips = new Panel { BackColor = Color.White, AutoScroll = true };
        cardLibHeads.Controls.Add(pnlLibHeadChips);
        lblLibHeadEmpty = Lbl(cardLibHeads, "选择左侧音效包", Mh.Faint, Mh.F9);
        lblLibHeadEmpty.TextAlign = ContentAlignment.MiddleCenter;
        btnLibHeadPreview = Btn(cardLibHeads, "试听", Mh.GPlay, MhButtonKind.White, delegate { PreviewLibrarySide(true); });
        btnLibHeadPreview.Font = Mh.F9;
        sldHead = new MhSliderRow { Title = "音量", Desc = "", Min = 0, Max = 100, Step = 1, Value = headshotVol, Suffix = "%" };
        sldHead.ValueChanged += delegate { if (!uiReady || uiSyncing) return; SetSoundVolume(true, sldHead.Value); };
        cardLibHeads.Controls.Add(sldHead);

        UpdateSoundLibraryUi();
    }

    void RebuildPackTiles()
    {
        if (cardLibGames == null || pnlPackScroll == null) return;
        if (packTiles != null)
            foreach (MhPackTile oldTile in packTiles)
                if (oldTile != null) { try { pnlPackScroll.Controls.Remove(oldTile); oldTile.Dispose(); } catch { } }
        packTiles = new MhPackTile[soundPacks.Count];
        for (int i = 0; i < soundPacks.Count; i++)
        {
            SoundPack p = soundPacks[i];
            MhPackTile t = new MhPackTile { Pack = p, GameName = p.Game };
            t.Activate += delegate(object sender, EventArgs e) { OnPackTileActivate((SoundPack)((MhPackTile)sender).Pack); };
            pnlPackScroll.Controls.Add(t);
            packTiles[i] = t;
        }
        try { pnlPackScroll.AutoScrollPosition = new Point(0, 0); } catch { }
        pnlPackScroll.Visible = packTiles.Length > 0;
        libChipsPack = null; libChipsDirty = true;
        if (lblLibEmpty != null)
        {
            if (packTiles.Length == 0)
            {
                lblLibEmpty.Visible = true;
                lblLibEmpty.Text = soundLibraryError.Length > 0 ? ("没有可用音效包：" + soundLibraryError + "。请确认程序目录下有 音效库 文件夹。") : "音效库为空";
            }
            else lblLibEmpty.Visible = false;
        }
    }

    void DisposeNameItems(ref MhNameItem[] arr, Panel parent)
    {
        if (arr != null)
            foreach (MhNameItem it in arr)
                if (it != null) { try { parent.Controls.Remove(it); it.Dispose(); } catch { } }
        arr = null;
    }

    MhNameItem[] BuildNameItems(Panel parent, string[] files, bool head)
    {
        MhNameItem[] arr = new MhNameItem[files.Length];
        for (int i = 0; i < files.Length; i++)
        {
            int idx = i;
            string file = files[i];
            MhNameItem it = new MhNameItem { SoundName = Path.GetFileNameWithoutExtension(file) };
            it.Activate += delegate { OnLibraryVariantClick(head, idx); };
            tip.SetToolTip(it, Path.GetFileName(file));
            parent.Controls.Add(it);
            arr[i] = it;
        }
        return arr;
    }

    void RebuildLibraryChips()
    {
        if (pnlLibKillChips == null) return;
        DisposeNameItems(ref libKillChips, pnlLibKillChips);
        DisposeNameItems(ref libHeadChips, pnlLibHeadChips);
        libChipsPack = selectedPack;
        libChipsDirty = false;
        if (selectedPack == null) { libKillChips = new MhNameItem[0]; libHeadChips = new MhNameItem[0]; return; }
        libKillChips = BuildNameItems(pnlLibKillChips, selectedPack.KillFiles, false);
        libHeadChips = BuildNameItems(pnlLibHeadChips, selectedPack.HeadFiles, true);
        try { pnlLibKillChips.AutoScrollPosition = new Point(0, 0); pnlLibHeadChips.AutoScrollPosition = new Point(0, 0); } catch { }
    }

    void UpdateSideList(Panel panel, MhNameItem[] items, Label empty, MhButton preview, bool hasPack, bool hasSide, int selIdx, string noPackText, string noSideText)
    {
        if (panel == null) return;
        bool show = hasPack && hasSide && items != null && items.Length > 0;
        panel.Visible = show;
        if (empty != null)
        {
            empty.Visible = !show;
            empty.Text = !hasPack ? noPackText : (hasSide ? "" : noSideText);
            empty.ForeColor = Mh.Faint;
        }
        if (preview != null) { preview.Enabled = show; preview.Invalidate(); }
        if (show && items != null)
            for (int i = 0; i < items.Length; i++)
            {
                MhNameItem it = items[i];
                if (it == null) continue;
                it.SetActive(i == selIdx);
                it.Visible = true;
            }
    }

    void UpdateSoundLibraryUi()
    {
        if (cardLibGames == null) return;
        DetectLibrarySelection();
        if (packTiles != null)
            for (int i = 0; i < packTiles.Length; i++)
            {
                MhPackTile t = packTiles[i];
                if (t != null && !t.IsDisposed) t.SetActive(ReferenceEquals(t.Pack, selectedPack));
            }
        bool rebuilt = false;
        if (pnlLibKillChips != null && (libChipsPack != selectedPack || libChipsDirty))
        {
            RebuildLibraryChips();
            rebuilt = true;
        }
        bool has = selectedPack != null;
        bool hasK = has && selectedPack.HasKill, hasH = has && selectedPack.HasHead;
        UpdateSideList(pnlLibKillChips, libKillChips, lblLibKillEmpty, btnLibKillPreview, has, hasK, selectedKillIdx, "选择左侧音效包", "此包无普通击杀音效");
        UpdateSideList(pnlLibHeadChips, libHeadChips, lblLibHeadEmpty, btnLibHeadPreview, has, hasH, selectedHeadIdx, "选择左侧音效包", "此包无爆头击杀音效");
        if (rebuilt && IsHandleCreated && curTab == 0 && pnlPages != null && pnlPages.ClientSize.Width > 100) LayoutAll();
    }

    // ==================== 页 1：识别 ====================
    void BuildRecognizePage(Control page)
    {
        // 旧版判定方式、确认帧数、双通道配对/冷却、满列换行、红度增强等
        // 仅 legacy 算法使用的控件已移除；YOLO 的门控/阈值参数在 config.ini
        // [准星YOLO] 中维护。
        cardSwitches = NewCard(page, "检测开关");
        rowSwitchSound = new MhToggleRow { Title = "启用声音", Desc = "", Glyph = Mh.G(Mh.GVolume) };
        rowSwitchBoxes = new MhToggleRow { Title = "显示检测框", Desc = "", Glyph = Mh.G(Mh.GTarget) };
        rowSwitchOverlay = new MhToggleRow { Title = "小状态条", Desc = "", Glyph = Mh.G(Mh.GMonitor) };
        rowForeground = new MhToggleRow { Title = "仅游戏前台检测", Desc = "", Glyph = Mh.G(Mh.GGame) };
        rowDebugLog = new MhToggleRow { Title = "调试日志", Desc = "默认关；开启后记录逐帧诊断，写入运行日志.txt", Glyph = Mh.G(Mh.GPulse) };
        tip.SetToolTip(rowSwitchSound, "关闭后只识别不播放（静音）");
        tip.SetToolTip(rowSwitchBoxes, "显示 YOLO 检测区域（点击穿透）；legacy 回退时显示旧版检测框");
        tip.SetToolTip(rowSwitchOverlay, "左上角轻量玻璃状态条：击杀数 / 爆头数 / 耗时");
        tip.SetToolTip(rowForeground, "仅当 UnityWndClass 游戏窗口在前台时识别；切出游戏自动暂停");
        tip.SetToolTip(rowDebugLog, "默认关闭。开启后才会写入 [跟踪]/[高射速大框] 等逐帧诊断，仍由后台异步写入并自动轮转。");
        cardSwitches.Controls.Add(rowSwitchSound); cardSwitches.Controls.Add(rowSwitchBoxes);
        cardSwitches.Controls.Add(rowSwitchOverlay); cardSwitches.Controls.Add(rowForeground);

        sldCaptureRate = new MhSliderRow
        {
            Title = "截图速率",
            Desc = "0=不限；常用 30 / 60 / 120fps",
            Min = 0, Max = YoloConfig.MaxCaptureFps, Step = 1, Suffix = "fps", ZeroLabel = "不限",
            Value = yoloCfg != null ? Math.Max(0, Math.Min(YoloConfig.MaxCaptureFps, yoloCfg.CaptureFps)) : 0
        };
        sldCaptureRate.ValueChanged += delegate { if (!uiReady || uiSyncing) return; ApplyCaptureRatePreview(sldCaptureRate.Value); };
        sldCaptureRate.ValueCommitted += delegate { if (!uiReady || uiSyncing) return; CommitCaptureRateFromUi(sldCaptureRate.Value); };
        tip.SetToolTip(sldCaptureRate, "YOLO 截图/推理帧率上限：0=不限（自适应抓屏），1~240 可自定义；拖动即时生效，松开后保存。");
        cardSwitches.Controls.Add(sldCaptureRate);

        btnFpsUnlimited = Btn(cardSwitches, "不限", 0, MhButtonKind.Soft, delegate { SetCaptureRateFromUi(0); });
        btnFps30 = Btn(cardSwitches, "30fps", 0, MhButtonKind.Soft, delegate { SetCaptureRateFromUi(30); });
        btnFps60 = Btn(cardSwitches, "60fps", 0, MhButtonKind.Soft, delegate { SetCaptureRateFromUi(60); });
        btnFps120 = Btn(cardSwitches, "120fps", 0, MhButtonKind.Soft, delegate { SetCaptureRateFromUi(120); });
        btnFpsUnlimited.Font = btnFps30.Font = btnFps60.Font = btnFps120.Font = Mh.F9;
        tip.SetToolTip(btnFpsUnlimited, "不限制额外截图速率（沿用自适应抓屏）");
        tip.SetToolTip(btnFps30, "YOLO 截图速率上限 30fps");
        tip.SetToolTip(btnFps60, "YOLO 截图速率上限 60fps");
        tip.SetToolTip(btnFps120, "YOLO 截图速率上限 120fps");
        cardSwitches.Controls.Add(rowDebugLog);
        rowSwitchSound.CheckedChanged += delegate { if (!uiReady || uiSyncing) return; soundEnabled = rowSwitchSound.Checked; Log(soundEnabled ? "已启用声音" : "已关闭声音"); WriteConfig(); ShowToast(soundEnabled ? "已启用声音" : "已静音（只识别不播放）", soundEnabled ? Mh.GVolume : Mh.GMute); };
        rowSwitchBoxes.CheckedChanged += delegate { if (!uiReady || uiSyncing) return; SetBoxes(rowSwitchBoxes.Checked); ShowToast(rowSwitchBoxes.Checked ? "已显示检测框" : "已隐藏检测框", Mh.GTarget); };
        rowSwitchOverlay.CheckedChanged += delegate { if (!uiReady || uiSyncing) return; SetOverlay(rowSwitchOverlay.Checked); };
        rowForeground.CheckedChanged += delegate { if (!uiReady || uiSyncing) return; OnAdvancedChanged(); };
        rowDebugLog.CheckedChanged += delegate
        {
            if (!uiReady || uiSyncing) return;
            debugLogEnabled = rowDebugLog.Checked;
            if (appLog != null) appLog.DebugEnabled = debugLogEnabled;
            Log(debugLogEnabled ? "调试日志：已开启" : "调试日志：已关闭");
            WriteConfig();
        };

        cardResp = NewCard(page, "抓屏响应");
        lblPresetTitle = Lbl(cardResp, "抓屏间隔", Mh.Text, Mh.F105B);
        segSample = new MhSegmented { Options = new[] { "4 ms", "6 ms", "8 ms", "10 ms" }, SelectedIndex = NearestSamplePreset(markSampleMs) };
        segSample.SelectedIndexChanged += delegate { if (!uiReady || uiSyncing) return; OnAdvancedChanged(); };
        cardResp.Controls.Add(segSample);
        tip.SetToolTip(segSample, "抓屏间隔：越小响应越快；游戏掉帧或 CPU 紧张时可选 10 ms");
        btnResetState = Btn(cardResp, "重置检测状态", Mh.GRefresh, MhButtonKind.White, delegate { ResetDetectionState(); ShowToast("已重置检测状态", Mh.GRefresh); });
        btnResetState.Font = Mh.F10;

        cardYoloInfo = NewCard(page, "检测模型");
        segModel = new MhSegmented { Options = new[] { "YOLOv8n", "YOLO11s" }, SelectedIndex = -1 };
        segModel.SelectedIndexChanged += delegate { if (!uiReady || uiSyncing) return; ApplyModelSelection(segModel.SelectedIndex); };
        cardYoloInfo.Controls.Add(segModel);
        tip.SetToolTip(segModel, "切换 YOLOv8n / YOLO11s；同时应用对应模型路径、640 输入与校准阈值，并立即重载检测管线。");
        lblYoloInfo = Lbl(cardYoloInfo, "", Mh.Text2, Mh.F9, true);
    }

    // ==================== 页 2：YOLO 检测区域 ====================
    void BuildCalibratePage(Control page)
    {
        // 旧版校准模式、准星标记框、击杀栏框、金行阈值等只服务 legacy 算法，
        // 已从界面移除。这里只保留 YOLO 真正使用的 ROI 参数。
        cardMarkBox = NewCard(page, "YOLO 检测区域");
        lblMarkDesc = Lbl(cardMarkBox, "YOLO 以准星中心截取 ROI；以下数值以 2560×1440 为基准，\r\n按游戏窗口等比缩放。默认 480×480、偏移 0，一般无需调整。", Mh.Muted, Mh.F9, true);
        stRoiW = NewStep(cardMarkBox, "ROI宽", 32, 2000, 2, "");
        stRoiH = NewStep(cardMarkBox, "ROI高", 32, 2000, 2, "");
        stRoiOffX = NewStep(cardMarkBox, "ROI偏移X", -1000, 1000, 2, "");
        stRoiOffY = NewStep(cardMarkBox, "ROI偏移Y", -1000, 1000, 2, "");
        lblRoiInfo = Lbl(cardMarkBox, "", Mh.Muted, Mh.F9, true);
        btnResetCalibrate = Btn(cardMarkBox, "恢复默认区域", Mh.GRefresh, MhButtonKind.Soft, delegate { ResetYoloRegionDefaults(); });
        btnResetCalibrate.Font = Mh.F9;
        tip.SetToolTip(btnResetCalibrate, "把 YOLO ROI 恢复为 480×480、偏移 (0,0)");
        tip.SetToolTip(stRoiW, "ROI 宽度（2560×1440 基准）");
        tip.SetToolTip(stRoiH, "ROI 高度（2560×1440 基准）");
        tip.SetToolTip(stRoiOffX, "ROI 中心相对准星的 X 偏移（2560×1440 基准）");
        tip.SetToolTip(stRoiOffY, "ROI 中心相对准星的 Y 偏移（2560×1440 基准）");
    }

    void BuildCalSimplePage(Control page)
    {
        // 一级菜单：高级校准的简化预设
        cardCalMode = NewCard(page, "校准模式");
        tilesCalMode = new MhModeTiles();
        tilesCalMode.SelectedIndex = -1;
        tilesCalMode.Titles = new[] { "标准校准", "灵敏校准", "精准校准" };
        tilesCalMode.Descs = new[] { "官方默认框位与阈值\n推荐，适合大多数情况", "框更大、阈值更低\n漏响 / UI 缩放偏小时用", "框更小、阈值更高\n误响 / 连响偏多时用" };
        tilesCalMode.SelectedIndexChanged += delegate { if (uiReady && !uiSyncing) ApplyCalPreset(tilesCalMode.SelectedIndex); };
        cardCalMode.Controls.Add(tilesCalMode);
        lblCalModeDetail = Lbl(cardCalMode, "", Mh.Text2, Mh.F9, true);

        cardCalAdv = NewCard(page, "高级校准");
        lblCalAdvDesc = Lbl(cardCalAdv, "框位、阈值与满列换行参数，全部在二级菜单里微调。", Mh.Muted, Mh.F9);
        lblCalAdvHint = Lbl(cardCalAdv, "包含框位步进器、阈值滑条、满列换行参数与恢复默认校准；修改即时生效并自动保存。", Mh.Muted, Mh.F9, true);
        btnCalAdvanced = Btn(cardCalAdv, "进入高级校准", Mh.GRight, MhButtonKind.Dark, delegate { ShowCalAdvanced(); });
        btnCalAdvanced.Font = Mh.F10B;
    }

    void ShowCalAdvanced()
    {
        if (calAdvancedPage == null) return;
        calAdvancedPage.Visible = true;
        calSimplePage.Visible = false;
        calAdvancedPage.BringToFront();
        LayoutAll();
        Log("进入高级校准（二级菜单）");
        FlushLog();
    }

    void ShowCalSimple()
    {
        if (calAdvancedPage == null) return;
        calAdvancedPage.Visible = false;
        calSimplePage.Visible = true;
        calSimplePage.BringToFront();
        LayoutAll();
    }

    void BuildCalAdvancedPage(Control page)
    {
        btnCalBack = Btn(page, "← 返回简化校准", 0, MhButtonKind.Soft, delegate { ShowCalSimple(); });
        btnCalBack.Font = Mh.F9;
        lblAdvTitle = Lbl(page, "高级校准 · 框位与阈值", Mh.Text, Mh.F12B);
        lblAdvHint = Lbl(page, "修改即时生效并自动保存", Mh.Muted, Mh.F9);
        cardMarkBox = NewCard(page, "准星标记框");
        lblMarkDesc = Lbl(cardMarkBox, "框住准星处的击杀红叉；坐标以 2560×1440 为基准等比缩放。", Mh.Muted, Mh.F9);
        stMarkX = NewStep(cardMarkBox, "偏移X", -1000, 1000, 2, "");
        stMarkY = NewStep(cardMarkBox, "偏移Y", -1000, 1000, 2, "");
        stMarkW = NewStep(cardMarkBox, "宽", 60, 600, 2, "");
        stMarkH = NewStep(cardMarkBox, "高", 60, 600, 2, "");
        sldArm = new MhSliderRow { Title = "臂阈值", Desc = "每段红叉至少多少像素才算命中（默认 40）", Min = 8, Max = 200, Step = 2, Suffix = "" };
        sldArm.ValueChanged += delegate { if (uiReady && !uiSyncing) OnAdvancedChanged(); }; cardMarkBox.Controls.Add(sldArm);
        sldCenter = new MhSliderRow { Title = "中心上限", Desc = "红叉中心空洞最多多少像素（默认 30）", Min = 0, Max = 150, Step = 1, Suffix = "" };
        sldCenter.ValueChanged += delegate { if (uiReady && !uiSyncing) OnAdvancedChanged(); }; cardMarkBox.Controls.Add(sldCenter);
        rowNudgeMark = new MhToggleRow { Title = "方向键微调标记框", Desc = "开启后 Ctrl+Alt+方向键 调准星标记框；关闭则调击杀栏框", Glyph = Mh.G(Mh.GPointer) };
        rowNudgeMark.CheckedChanged += delegate { if (!uiReady || uiSyncing) return; OnAdvancedChanged(); };
        cardMarkBox.Controls.Add(rowNudgeMark);
        lblMarkHint = Lbl(cardMarkBox, "Ctrl+Alt+W 显示/隐藏检测框 · Ctrl+Alt+I 切换方向键微调目标\r\nCtrl+Alt+Shift+↑↓ 调高 · Ctrl+Alt+[ ] 调宽 / 行距", Mh.Muted, Mh.F9, true);

        cardFeedBox = NewCard(page, "击杀栏框");
        lblFeedDesc = Lbl(cardFeedBox, "「左侧击杀栏」或「两者都用」时生效；坐标以 2560×1440 为基准。", Mh.Muted, Mh.F9);
        stFeedX = NewStep(cardFeedBox, "左区X", 0, 2500, 2, "");
        stFeedW = NewStep(cardFeedBox, "左区宽", 20, 1200, 1, "");
        stRow1 = NewStep(cardFeedBox, "行1Y", 0, 1430, 2, "");
        stRow2 = NewStep(cardFeedBox, "行2Y", 0, 1430, 2, "");
        stRow3 = NewStep(cardFeedBox, "行3Y", 0, 1430, 2, "");
        stRowH = NewStep(cardFeedBox, "行高", 10, 200, 2, "");
        stSlots = NewStep(cardFeedBox, "行数", 1, 3, 1, "");
        stNameZone = NewStep(cardFeedBox, "名字区宽", 10, 280, 2, "");
        stSampleMs = NewStep(cardFeedBox, "采样ms", 10, 200, 5, "");
        stEnterConfirm = NewStep(cardFeedBox, "进入确认", 1, 60, 1, "帧");
        lblFeedHint = Lbl(cardFeedBox, "行1 是最新消息，行3 最旧；金色出现在行首名字区才算自己的击杀。\r\n采样(ms) 只用于折算确认帧数，抓屏由检测线程统一完成。", Mh.Muted, Mh.F9, true);

        cardFeedExtra = NewCard(page, "击杀栏阈值与满列换行");
        stLeftGold = NewStep(cardFeedExtra, "行首金", 5, 500, 5, "");
        stLeftGoldExit = NewStep(cardFeedExtra, "行首金退", 1, 500, 1, "");
        stGoldEnter = NewStep(cardFeedExtra, "金色进入", 40, 2000, 10, "");
        stGoldExit = NewStep(cardFeedExtra, "金色退出", 10, 2000, 10, "");
        stTriggerCd = NewStep(cardFeedExtra, "冷却ms", 100, 5000, 50, "");
        stArmMs = NewStep(cardFeedExtra, "武装ms", 0, 3000, 20, "");
        stVictimX = NewStep(cardFeedExtra, "受害区X", 0, 2500, 2, "");
        stVictimW = NewStep(cardFeedExtra, "受害区宽", 60, 1200, 2, "");
        stVictimPct = NewStep(cardFeedExtra, "红字变化%", 5, 90, 1, "");
        stVictimMin = NewStep(cardFeedExtra, "红字最少", 20, 5000, 5, "");
        btnCalShow = Btn(cardFeedExtra, "显示检测框", Mh.GTarget, MhButtonKind.White, delegate { SetBoxes(true); ShowToast("已显示检测框", Mh.GTarget); });
        btnCalHide = Btn(cardFeedExtra, "关闭检测框", Mh.GTarget, MhButtonKind.Soft, delegate { SetBoxes(false); ShowToast("已隐藏检测框", Mh.GTarget); });
        btnClearCal = Btn(cardFeedExtra, "清除本机校准", Mh.GDelete, MhButtonKind.DangerSoft, delegate { ClearCalibration(); });
        btnCalShow.Font = Mh.F10; btnCalHide.Font = Mh.F10; btnClearCal.Font = Mh.F10;
        lblFeedExtraHint = Lbl(cardFeedExtra, "满列换行检测开关在「识别」页", Mh.Muted, Mh.F9);
        btnResetCalibrate = Btn(cardMarkBox, "恢复默认", Mh.GRefresh, MhButtonKind.Soft, delegate { ResetCalibrateDefaults(); });
        btnResetCalibrate.Font = Mh.F9;
        tip.SetToolTip(btnResetCalibrate, "把本页（框位 / 阈值 / 满列参数）恢复为默认值，并清除本机校准");
    }

    // ==================== 页 3：其他 ====================
    void BuildOtherPage(Control page)
    {
        cardRunState = NewCard(page, "运行状态");
        lblBigState = Lbl(cardRunState, "● 检测运行中", Mh.Green, Mh.F15B);
        rowStatKill = NewInfo(cardRunState, Mh.GTarget, "本次统计");
        rowStatEvent = NewInfo(cardRunState, Mh.GPulse, "最近触发");
        btnResetCount = Btn(cardRunState, "重置本次计数", Mh.GRefresh, MhButtonKind.White, delegate { ResetCounters(); });
        btnResetCount.Font = Mh.F10;

        cardData = NewCard(page, "配置与数据");
        btnOpenConfig = Btn(cardData, "打开配置文件 config.ini", Mh.GEdit, MhButtonKind.White, delegate { OpenPath(cfgPath, "config.ini"); });
        btnOpenLog = Btn(cardData, "打开日志文件夹", Mh.GFolderOpen, MhButtonKind.White, delegate { OpenPath(outDir, "日志文件夹"); });
        btnOpenHelp = Btn(cardData, "打开使用说明", Mh.GHelp, MhButtonKind.White, delegate { OpenPath(helpPath, "使用说明.md"); });
        btnResetDefaults = Btn(cardData, "恢复全部默认设置", Mh.GRefresh, MhButtonKind.DangerSoft, delegate { ResetAllSettings(); });
        btnOpenConfig.Font = Mh.F10; btnOpenLog.Font = Mh.F10; btnOpenHelp.Font = Mh.F10; btnResetDefaults.Font = Mh.F10;

        cardStartup = NewCard(page, "启动与窗口");
        rowStartup = new MhToggleRow { Title = "开机自启动", Desc = "", Glyph = Mh.G(Mh.GRefresh) };
        rowStartup.CheckedChanged += delegate { if (uiReady && !uiSyncing) SaveStartupAtLogin(rowStartup.Checked); };
        tip.SetToolTip(rowStartup, "登录 Windows 后以普通权限启动到托盘；关闭窗口会缩到托盘继续检测");
        cardStartup.Controls.Add(rowStartup);
        btnExit = Btn(cardStartup, "退出程序", 0, MhButtonKind.DangerSoft, delegate { Quit(); });
        btnExit.Font = Mh.F10B;

        cardAbout = NewCard(page, "关于");
        lblAboutName = Lbl(cardAbout, "CODM 击杀音效助手", Mh.Text, Mh.F15B);
        lblAboutVer = Lbl(cardAbout, "v2.7.1-performance · 截图速率 · 自适应抓屏 / DXGI / 后台日志 · 默认 YOLO11s", Mh.Muted, Mh.F9);
        lblAboutHint = Lbl(cardAbout, "只保留击杀音效与爆头音效：截屏识别 + 低延迟播放，不注入游戏、不读内存。\r\n关闭窗口会缩到托盘继续检测，双击托盘图标可重新打开。", Mh.Muted, Mh.F9, true);
    }

    // ==================== 布局 ====================
    void LayoutAll()
    {
        if (pnlPages == null || WindowState == FormWindowState.Minimized) return;
        int W = ClientSize.Width, H = ClientSize.Height;
        if (W < 200 || H < 200) return;

        btnAppIcon.SetBounds(22, 17, 48, 52);
        lblTopTitle.SetBounds(84, 11, 300, 28);
        lblTopDot.SetBounds(86, 46, 14, 22);
        lblTopStatus.SetBounds(102, 45, 360, 22);
        int right = W - 22;
        btnWinClose.SetBounds(right - 40, 21, 40, 44); right -= 48;
        btnWinMax.SetBounds(right - 40, 21, 40, 44); right -= 48;
        btnWinMin.SetBounds(right - 40, 21, 40, 44); right -= 56;
        int tbW = 200;
        pnlToolbar.SetBounds(right - tbW, 16, tbW, 54);
        MhCircleButton[] tools = { btnToolTest, btnToolBox, btnToolLog, btnToolHelp, btnToolGear };
        for (int i = 0; i < tools.Length; i++) tools[i].SetBounds(8 + i * 37, 8, 36, 36);
        btnToggle.SetBounds(right - tbW - 12 - 122, 21, 122, 40);

        btnSideNew.SetBounds(14, 92, SideW - 26, 42);
        lblSideSchemes.SetBounds(18, 152, 180, 24);
        int listTop = 184, listBottom = H - 22;
        pnlSchemes.SetBounds(14, listTop, SideW - 28, Math.Max(80, listBottom - listTop));

        int mainX = SideW + 16, mainW = Math.Max(700, W - mainX - 20);
        tabBar.SetBounds(mainX, 86, mainW, 44);
        pnlPages.SetBounds(mainX, 132, mainW, Math.Max(300, H - 132 - 12));
        int pw = pnlPages.ClientSize.Width;
        if (pw < 100) pw = mainW;
        LayoutSoundPage(pw, pnlPages.ClientSize.Height);
        LayoutRecognizePage(pw);
        LayoutCalibratePage(pw);
        LayoutOtherPage(pw);
        LayoutSchemeItems();
    }

    void LayoutSoundPage(int pw, int ph)
    {
        lblLibTitle.SetBounds(0, 4, 200, 28);
        btnCustomApply.SetBounds(pw - 86, 2, 86, 32);
        btnCustomOpen.SetBounds(pw - 86 - 8 - 158, 2, 158, 32);
        int top = 44, h = Math.Max(260, ph - top);
        int leftW = Math.Min(520, Math.Max(380, pw * 47 / 100));
        int gap = 14;
        int rightX = leftW + gap;
        int sideW = Math.Max(200, (pw - rightX - gap) / 2);
        int headX = rightX + sideW + gap;
        int headW = Math.Max(200, pw - headX);
        cardLibGames.SetBounds(0, top, leftW, h);
        cardLibKills.SetBounds(rightX, top, sideW, h);
        cardLibHeads.SetBounds(headX, top, headW, h);

        int innerW = Math.Max(120, leftW - 52);
        int n = packTiles != null ? packTiles.Length : 0;
        int rows = Math.Max(1, (n + 1) / 2);
        int panelH = Math.Max(80, h - 52 - 34);
        bool overflow = rows * 52 - 8 > panelH;
        int reserve = overflow ? 20 : 0;
        int tileW = Math.Max(100, (innerW - reserve - 8) / 2);
        int tileH = 44, gGap = 8;
        pnlPackScroll.SetBounds(26, 52, innerW, panelH);
        if (packTiles != null)
            for (int i = 0; i < packTiles.Length; i++)
            {
                MhPackTile t = packTiles[i]; if (t == null) continue;
                t.SetBounds((i % 2) * (tileW + gGap), (i / 2) * (tileH + gGap), tileW, tileH);
            }
        lblLibHint.SetBounds(26, h - 30, innerW, 20);
        lblLibEmpty.SetBounds(26, 60, innerW, 54);
        LayoutSideCard(cardLibKills, pnlLibKillChips, lblLibKillEmpty, btnLibKillPreview, sldKill, libKillChips);
        LayoutSideCard(cardLibHeads, pnlLibHeadChips, lblLibHeadEmpty, btnLibHeadPreview, sldHead, libHeadChips);
    }

    void LayoutSideCard(MhCard card, Panel panel, Label empty, MhButton preview, MhSliderRow slider, MhNameItem[] items)
    {
        int cw = card.Width, ch = card.Height;
        preview.SetBounds(cw - 26 - 56, 15, 56, 28);
        int listTop = 52;
        int listH = Math.Max(80, ch - listTop - 68);
        panel.SetBounds(26, listTop, cw - 52, listH);
        empty.SetBounds(26, listTop, cw - 52, listH);
        slider.SetBounds(26, ch - 58, cw - 52, 54);
        LayoutNameItems(panel, items);
    }

    void LayoutNameItems(Panel panel, MhNameItem[] items)
    {
        if (panel == null || items == null) return;
        int count = items.Length;
        bool overflow = count * 38 > panel.Height;
        int w = Math.Max(60, panel.Width - (overflow ? 20 : 4));
        for (int i = 0; i < items.Length; i++)
        {
            if (items[i] == null) continue;
            items[i].SetBounds(0, i * 38, w, 34);
        }
    }

    void LayoutRecognizePage(int pw)
    {
        int gap = 14, colW = (pw - gap) / 2, rightX = colW + gap, rightW = pw - colW - gap;
        cardSwitches.SetBounds(0, 0, colW, 492);
        cardResp.SetBounds(rightX, 0, rightW, 182);
        cardYoloInfo.SetBounds(rightX, 196, rightW, 196);

        int w = colW - 52, rw = rightW - 52;
        MhToggleRow[] sw = { rowSwitchSound, rowSwitchBoxes, rowSwitchOverlay, rowForeground };
        for (int i = 0; i < sw.Length; i++) sw[i].SetBounds(26, 64 + i * 60, w, 52);
        if (sldCaptureRate != null) sldCaptureRate.SetBounds(26, 304, w, 62);
        int fpsGap = 8, fpsW = Math.Max(58, (w - fpsGap * 3) / 4);
        int fpsY = 372, fpsH = 32;
        if (btnFpsUnlimited != null) btnFpsUnlimited.SetBounds(26, fpsY, fpsW, fpsH);
        if (btnFps30 != null) btnFps30.SetBounds(26 + (fpsW + fpsGap), fpsY, fpsW, fpsH);
        if (btnFps60 != null) btnFps60.SetBounds(26 + (fpsW + fpsGap) * 2, fpsY, fpsW, fpsH);
        if (btnFps120 != null) btnFps120.SetBounds(26 + (fpsW + fpsGap) * 3, fpsY, fpsW, fpsH);
        if (rowDebugLog != null) rowDebugLog.SetBounds(26, 410, w, 52);

        lblPresetTitle.SetBounds(26, 54, rw, 20);
        segSample.SetBounds(26, 80, rw, 40);
        btnResetState.SetBounds(26, 132, 170, 34);
        if (segModel != null) segModel.SetBounds(26, 60, rw, 40);
        if (lblYoloInfo != null) lblYoloInfo.SetBounds(26, 108, rw, 76);
    }

    void LayoutCalibratePage(int pw)
    {
        cardMarkBox.SetBounds(0, 0, pw, 306);
        lblMarkDesc.SetBounds(26, 56, pw - 52, 40);
        int cw = (pw - 52 - 16) / 2;
        stRoiW.SetBounds(26, 104, cw, 40);
        stRoiH.SetBounds(26 + cw + 16, 104, cw, 40);
        stRoiOffX.SetBounds(26, 150, cw, 40);
        stRoiOffY.SetBounds(26 + cw + 16, 150, cw, 40);
        lblRoiInfo.SetBounds(26, 194, pw - 52, 40);
        btnResetCalibrate.SetBounds(26, 246, 160, 36);
    }

    void LayoutCalSimplePage(int pw)
    {
        int gap = 14, colW = (pw - gap) / 2, rightX = colW + gap, rightW = pw - colW - gap;
        cardCalMode.SetBounds(0, 0, colW, 330);
        cardCalAdv.SetBounds(rightX, 0, rightW, 330);

        int w = colW - 52, rw = rightW - 52;
        tilesCalMode.SetBounds(26, 62, w, 156);
        lblCalModeDetail.SetBounds(26, 234, w, 46);

        lblCalAdvDesc.SetBounds(26, 72, rw, 22);
        lblCalAdvHint.SetBounds(26, 104, rw, 44);
        btnCalAdvanced.SetBounds(26, 246, rw, 46);
    }

    void LayoutCalAdvancedPage(int pw)
    {
        int gap = 14, colW = (pw - gap) / 2, rightX = colW + gap, rightW = pw - colW - gap;
        lblAdvTitle.SetBounds(0, 3, 320, 28);
        lblAdvHint.SetBounds(pw - 138 - 12 - 168, 7, 168, 20);
        btnCalBack.SetBounds(pw - 138, 2, 138, 32);
        int top = 42;
        cardMarkBox.SetBounds(0, top, colW, 414);
        cardFeedBox.SetBounds(rightX, top, rightW, 414);
        cardFeedExtra.SetBounds(0, top + 424, pw, 204);

        int w = colW - 52, cw = (w - 16) / 2;
        btnResetCalibrate.SetBounds(colW - 26 - 104, 16, 104, 30);
        lblMarkDesc.SetBounds(26, 48, w, 18);
        stMarkX.SetBounds(26, 72, cw, 40); stMarkY.SetBounds(26 + cw + 16, 72, cw, 40);
        stMarkW.SetBounds(26, 116, cw, 40); stMarkH.SetBounds(26 + cw + 16, 116, cw, 40);
        sldArm.SetBounds(26, 162, w, 58);
        sldCenter.SetBounds(26, 222, w, 58);
        rowNudgeMark.SetBounds(26, 286, w, 58);
        lblMarkHint.SetBounds(26, 350, w, 40);

        int fw = rightW - 52, fc = (fw - 16) / 2;
        lblFeedDesc.SetBounds(26, 48, fw, 18);
        int[] ys = { 72, 114, 156, 198, 240 };
        MhStepper[,] grid = { { stFeedX, stFeedW }, { stRow1, stRow2 }, { stRow3, stRowH }, { stSlots, stNameZone }, { stSampleMs, stEnterConfirm } };
        for (int r = 0; r < 5; r++) { grid[r, 0].SetBounds(26, ys[r], fc, 40); grid[r, 1].SetBounds(26 + fc + 16, ys[r], fc, 40); }
        lblFeedHint.SetBounds(26, 288, fw, 40);

        int ew = pw - 52; int c5 = (ew - 4 * 8) / 5;
        MhStepper[] row1 = { stLeftGold, stLeftGoldExit, stGoldEnter, stGoldExit, stTriggerCd };
        MhStepper[] row2 = { stArmMs, stVictimX, stVictimW, stVictimPct, stVictimMin };
        for (int i = 0; i < 5; i++)
        {
            int x = 26 + i * (c5 + 8);
            row1[i].LabelWidth = 82; row1[i].SetBounds(x, 50, c5, 40);
            row2[i].LabelWidth = 82; row2[i].SetBounds(x, 92, c5, 40);
        }
        btnCalShow.SetBounds(26, 142, 118, 36);
        btnCalHide.SetBounds(152, 142, 118, 36);
        btnClearCal.SetBounds(pw - 26 - 132, 142, 132, 36);
        lblFeedExtraHint.SetBounds(284, 150, Math.Max(60, pw - 52 - 284 - 140), 20);
    }

    void LayoutOtherPage(int pw)
    {
        int gap = 14, colW = (pw - gap) / 2, rightX = colW + gap, rightW = pw - colW - gap;
        cardRunState.SetBounds(0, 0, colW, 290);
        cardData.SetBounds(0, 304, colW, 276);
        cardStartup.SetBounds(rightX, 0, rightW, 250);
        cardAbout.SetBounds(rightX, 264, rightW, 316);

        int w = colW - 52, rw = rightW - 52;
        lblBigState.SetBounds(26, 54, w, 34);
        rowStatKill.SetBounds(26, 110, w, 50);
        rowStatEvent.SetBounds(26, 168, w, 50);
        btnResetCount.SetBounds(26, 232, 150, 36);

        btnOpenConfig.SetBounds(26, 62, w, 42);
        btnOpenLog.SetBounds(26, 112, w, 42);
        btnOpenHelp.SetBounds(26, 162, w, 42);
        btnResetDefaults.SetBounds(26, 212, w, 42);

        rowStartup.SetBounds(26, 72, rw, 52);
        btnExit.SetBounds(26, 168, 130, 38);

        lblAboutName.SetBounds(26, 60, rw, 28);
        lblAboutVer.SetBounds(26, 94, rw, 20);
        lblAboutHint.SetBounds(26, 138, rw, 64);
    }

    // ==================== 方案列表 ====================
    int schemeScroll = 0;

    void RebuildSchemeList()
    {
        if (pnlSchemes == null) return;
        pnlSchemes.SuspendLayout();
        while (pnlSchemes.Controls.Count > 0) pnlSchemes.Controls[0].Dispose();
        foreach (SoundScheme s in schemes)
        {
            string name = s.Name;
            MhSchemeItem item = new MhSchemeItem { SchemeName = s.Name, Active = string.Equals(s.Name, activeScheme, StringComparison.OrdinalIgnoreCase) };
            item.Activate += delegate { ActivateScheme(name); };
            item.MenuClick += delegate { ShowSchemeMenu(name, item); };
            item.MouseWheel += delegate(object o, MouseEventArgs e) { ScrollSchemes(e.Delta > 0 ? -54 : 54); };
            pnlSchemes.Controls.Add(item);
        }
        pnlSchemes.ResumeLayout();
        schemeScroll = Math.Max(0, Math.Min(schemeScroll, MaxSchemeScroll()));
        LayoutSchemeItems();
    }

    int MaxSchemeScroll()
    {
        return Math.Max(0, schemes.Count * 54 - 6 - pnlSchemes.ClientSize.Height);
    }

    void ScrollSchemes(int delta)
    {
        int next = Math.Max(0, Math.Min(schemeScroll + delta, MaxSchemeScroll()));
        if (next == schemeScroll) return;
        schemeScroll = next;
        LayoutSchemeItems();
    }

    void LayoutSchemeItems()
    {
        if (pnlSchemes == null) return;
        int y = -schemeScroll, w = Math.Max(60, pnlSchemes.ClientSize.Width);
        foreach (Control c in pnlSchemes.Controls)
        {
            if (!(c is MhSchemeItem)) continue;
            c.SetBounds(0, y, w, 46);
            y += 54;
        }
    }

    // ==================== 状态同步 ====================
    static int NearestSamplePreset(int ms)
    {
        int[] p = { 4, 6, 8, 10 }; int best = 0, diff = int.MaxValue;
        for (int i = 0; i < p.Length; i++) { int d = Math.Abs(p[i] - ms); if (d < diff) { diff = d; best = i; } }
        return best;
    }

    void ReadAdvancedFromControls()
    {
        int[] presets = { 4, 6, 8, 10 };
        if (segSample != null) markSampleMs = presets[Math.Max(0, Math.Min(3, segSample.SelectedIndex))];
        SyncCadenceConfig();
        if (rowForeground != null) mpForegroundOnly = rowForeground.Checked;
        if (stRoiW != null)
        {
            if (yoloCfg == null) yoloCfg = new YoloConfig();
            yoloCfg.RoiWidth = stRoiW.Value;
            yoloCfg.RoiHeight = stRoiH.Value;
            yoloCfg.RoiOffsetX = stRoiOffX.Value;
            yoloCfg.RoiOffsetY = stRoiOffY.Value;
            yoloCfg.Normalize();
        }
    }

    void OnAdvancedChanged()
    {
        if (!uiReady || uiSyncing) return;
        ReadAdvancedFromControls();
        WriteConfig();
        UpdateModeUi();
        SyncCalPresetTiles();
        if (calBoxesShown) { calOverlayAt = 0; UpdateBoxes(); }
    }

    void SyncCalPresetTiles()
    {
        if (tilesCalMode == null) return;
        int cp = CurrentCalPreset();
        if (tilesCalMode.SelectedIndex != cp) tilesCalMode.SetSelected(cp, false);
    }

    void SyncUiFromConfig()
    {
        if (sldKill == null) return;
        bool was = uiSyncing; uiSyncing = true;
        try
        {
            sldKill.SetValue(killVol, false); sldHead.SetValue(headshotVol, false);
            if (rowSwitchSound != null) rowSwitchSound.SetChecked(soundEnabled, false);
            if (rowSwitchBoxes != null) rowSwitchBoxes.SetChecked(calBoxesShown, false);
            if (rowSwitchOverlay != null) rowSwitchOverlay.SetChecked(overlay != null && !overlay.IsDisposed && overlay.Visible, false);
            if (rowForeground != null) rowForeground.SetChecked(mpForegroundOnly, false);
            if (sldCaptureRate != null) sldCaptureRate.SetValue(yoloCfg != null ? yoloCfg.CaptureFps : 0, false);
            UpdateCaptureRateButtons();
            if (rowDebugLog != null) rowDebugLog.SetChecked(debugLogEnabled, false);
            if (segSample != null) segSample.SetSelected(NearestSamplePreset(markSampleMs), false);
            if (segModel != null) segModel.SetSelected(ModelSelectionIndex(yoloCfg != null ? yoloCfg.ModelArch : ""), false);
            if (stRoiW != null)
            {
                if (yoloCfg == null) yoloCfg = new YoloConfig();
                stRoiW.SetValue(yoloCfg.RoiWidth, false);
                stRoiH.SetValue(yoloCfg.RoiHeight, false);
                stRoiOffX.SetValue(yoloCfg.RoiOffsetX, false);
                stRoiOffY.SetValue(yoloCfg.RoiOffsetY, false);
            }
        }
        finally { uiSyncing = was; }
        UpdateSoundUi();
        UpdateModeUi();
        UpdateTopStatus();
        UpdateStatusUi(true);
        if (calBoxesShown) { calOverlayAt = 0; UpdateBoxes(); }
    }

    void SyncAdvancedToUi() { SyncUiFromConfig(); }
    void ApplyConfigToUi() { SyncUiFromConfig(); }

    string FormatSize(long bytes)
    {
        if (bytes >= 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
        if (bytes >= 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        return bytes + " B";
    }

    string SafeFileName(string path)
    {
        try { return Path.GetFileName(path); } catch { return path; }
    }

    void UpdateFileRow(MhInfoRow row, string path)
    {
        if (row == null) return;
        if (string.IsNullOrEmpty(path)) { row.Dot = false; row.Value = "未选择"; row.ValueColor = Mh.Muted; }
        else if (!File.Exists(path)) { row.Dot = true; row.DotColor = Mh.Red; row.Value = "文件不存在 · " + SafeFileName(path); row.ValueColor = Mh.RedDark; }
        else
        {
            string ext = (Path.GetExtension(path) ?? "").TrimStart('.').ToUpperInvariant();
            bool wav = ext == "WAV";
            long size = 0; try { size = new FileInfo(path).Length; } catch { }
            row.Dot = true; row.DotColor = wav ? Mh.Green : Mh.Amber;
            row.Value = (ext.Length > 0 ? ext : "文件") + " · " + FormatSize(size) + TrimSuffix(path);
            row.ValueColor = Mh.Text;
        }
        row.Invalidate();
    }

    void UpdateSoundUi()
    {
        if (cardLibGames == null) return;
        if (sldKill != null && sldKill.Value != killVol) sldKill.SetValue(killVol, false);
        if (sldHead != null && sldHead.Value != headshotVol) sldHead.SetValue(headshotVol, false);
        UpdateSoundLibraryUi();
        UpdateEnginePreloadText();
    }

    static string YoloModelName(YoloConfig cfg)
    {
        if (cfg != null && string.Equals(cfg.ModelArch, "fastestdet", StringComparison.OrdinalIgnoreCase)) return "FastestDet";
        if (cfg != null && string.Equals(cfg.ModelArch, "yolo11s", StringComparison.OrdinalIgnoreCase)) return "YOLO11s";
        if (cfg != null && string.Equals(cfg.ModelArch, "yolov8n", StringComparison.OrdinalIgnoreCase)) return "YOLOv8n";
        return "检测模型";
    }

    static int ModelSelectionIndex(string arch)
    {
        if (string.Equals(arch, "yolov8n", StringComparison.OrdinalIgnoreCase)) return 0;
        if (string.Equals(arch, "yolo11s", StringComparison.OrdinalIgnoreCase)) return 1;
        return -1;
    }

    void ApplyModelSelection(int index)
    {
        if (index < 0) return;
        if (yoloCfg == null) yoloCfg = new YoloConfig();
        bool useYolo11s = index == 1;
        yoloCfg.Engine = "yolo";
        yoloCfg.ModelArch = useYolo11s ? "yolo11s" : "yolov8n";
        yoloCfg.ModelPath = useYolo11s ? YoloConfig.ModelPathYolo11s : YoloConfig.ModelPathYoloV8n;
        yoloCfg.InputSize = 640;
        yoloCfg.ConfidenceThreshold = useYolo11s ? 0.700f : 0.250f;
        yoloCfg.HeadshotConfidenceThreshold = yoloCfg.ConfidenceThreshold;
        yoloCfg.Normalize();
        ResetDetectionState();
        WriteConfig();
        ConfigureYoloRuntime();
        UpdateTopStatus();
        string msg = "检测模型已切换：" + (useYolo11s ? "YOLO11s" : "YOLOv8n")
            + "（输入 640，阈值 " + yoloCfg.ConfidenceThreshold.ToString("0.000") + "）";
        Log(msg);
        FlushLog();
        ShowToast(useYolo11s ? "已切换 YOLO11s（约 1-2 秒加载）" : "已切换 YOLOv8n（约 1-2 秒加载）", Mh.GCheckCircle);
    }

    string EngineUiLabel()
    {
        if (yoloMarkerMode == 2)
        {
            string model = YoloModelName(yoloCfg);
            string backend = yoloBackendLabel;
            return string.IsNullOrEmpty(backend) ? model + " 红叉" : model + " 红叉 · " + backend;
        }
        if (yoloMarkerMode == 1)
            return (yoloCfg != null && yoloCfg.IsYolo && yoloCfg.LazyLoad && yoloPipeline == null)
                ? YoloModelName(yoloCfg) + " 按需加载（等待游戏）" : YoloModelName(yoloCfg) + " 初始化中";
        return (yoloCfg != null && yoloCfg.IsYolo) ? "legacy 回退" : "legacy 红叉";
    }

    static string CaptureRateText(YoloConfig cfg)
    {
        int fps = cfg != null ? cfg.CaptureFps : 0;
        return fps <= 0 ? "不限（自适应抓屏）" : fps + "fps";
    }

    static void SetRateButton(MhButton b, bool selected)
    {
        if (b == null) return;
        if (b.Selected != selected) { b.Selected = selected; b.Invalidate(); }
    }

    void UpdateCaptureRateButtons()
    {
        int fps = yoloCfg != null ? yoloCfg.CaptureFps : 0;
        SetRateButton(btnFpsUnlimited, fps == 0);
        SetRateButton(btnFps30, fps == 30);
        SetRateButton(btnFps60, fps == 60);
        SetRateButton(btnFps120, fps == 120);
    }

    void ApplyCaptureRatePreview(int fps)
    {
        if (yoloCfg == null) yoloCfg = new YoloConfig();
        fps = Math.Max(0, Math.Min(YoloConfig.MaxCaptureFps, fps));
        if (yoloCfg.CaptureFps == fps)
        {
            UpdateCaptureRateButtons();
            return;
        }
        yoloCfg.CaptureFps = fps;
        if (sldCaptureRate != null && sldCaptureRate.Value != fps) sldCaptureRate.SetValue(fps, false);
        UpdateCaptureRateButtons();
    }

    void CommitCaptureRateFromUi(int fps)
    {
        if (!uiReady || uiSyncing) return;
        if (yoloCfg == null) yoloCfg = new YoloConfig();
        ApplyCaptureRatePreview(fps);
        // Save and reset transient state once after the drag/click completes.
        WriteConfig();
        ResetDetectionState();
        Log("YOLO 截图速率已切换：" + CaptureRateText(yoloCfg));
        UpdateTopStatus();
        FlushLog();
        ShowToast("截图速率：" + CaptureRateText(yoloCfg), Mh.GPulse);
    }

    void SetCaptureRateFromUi(int fps)
    {
        if (!uiReady || uiSyncing) return;
        if (yoloCfg == null) yoloCfg = new YoloConfig();
        ApplyCaptureRatePreview(fps);
        CommitCaptureRateFromUi(yoloCfg.CaptureFps);
    }

    static string YoloBackendShortLabel(string backendSummary)
    {
        if (string.IsNullOrEmpty(backendSummary)) return "";
        string s = backendSummary.Trim();
        int cut = s.IndexOf('（');
        if (cut < 0) cut = s.IndexOf('(');
        if (cut >= 0) s = s.Substring(0, cut).Trim();
        if (s.StartsWith("DmlExecutionProvider", StringComparison.OrdinalIgnoreCase)) return "DirectML";
        if (s.StartsWith("CUDAExecutionProvider", StringComparison.OrdinalIgnoreCase)) return "CUDA";
        if (s.StartsWith("CPUExecutionProvider", StringComparison.OrdinalIgnoreCase)) return "CPU";
        return "";
    }

    void UpdateTopStatus()
    {
        if (lblTopStatus == null) return;
        lblTopDot.ForeColor = enabled ? Mh.Green : Mh.Faint;
        lblTopStatus.Text = (enabled ? "检测运行中" : "检测已停止") + " · " + EngineUiLabel();
        lblTopDot.Invalidate(); lblTopStatus.Invalidate();

        if (lblYoloInfo != null && yoloCfg != null)
        {
            string txt = "模型 " + YoloModelName(yoloCfg) + " · 输入 " + yoloCfg.InputSize
                + " · 阈值 " + yoloCfg.ConfidenceThreshold.ToString("0.000")
                + "/" + yoloCfg.HeadshotConfidenceThreshold.ToString("0.000") + "\r\n"
                + "窗口 " + yoloCfg.Hits + "/" + yoloCfg.Window + " · 队列 " + yoloCfg.QueueCapacity
                + " · 冷却 " + yoloCfg.CooldownMs + "ms · 再武装 " + yoloCfg.RearmMs + "ms\r\n"
                + "截图速率：" + CaptureRateText(yoloCfg);
            if (lblYoloInfo.Text != txt) lblYoloInfo.Text = txt;
        }
        if (lblRoiInfo != null && yoloCfg != null)
        {
            Rectangle roi = YoloRoiRect();
            Rectangle bounds = CalBounds();
            string txt = "当前实际 ROI：" + roi.Width + "×" + roi.Height
                + "（窗口 " + bounds.Width + "×" + bounds.Height + "；基准 2560×1440）\r\n"
                + "已在识别页打开的检测框会显示这个 ROI；默认无需调整";
            if (lblRoiInfo.Text != txt) lblRoiInfo.Text = txt;
        }
    }

    void UpdateModeUi()
    {
        UpdateTopStatus();
    }

    void UpdateModeLine()
    {
        UpdateTopStatus();
        UpdateModeUi();
    }

    void SetRowValue(MhInfoRow row, string value)
    {
        if (row == null) return;
        if (row.Value == value) return;
        row.Value = value; row.Invalidate();
    }

    void ResetCounters()
    {
        killCount = 0; headshotCount = 0; lastReason = "-";
        UpdateStatusUi(true);
        ShowToast("已重置本次计数", Mh.GRefresh);
    }

    void OpenPath(string path, string label)
    {
        try
        {
            if (Directory.Exists(path)) { System.Diagnostics.Process.Start(path); return; }
            if (File.Exists(path)) { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); return; }
            ShowToast("未找到" + label, Mh.GWarn);
        }
        catch (Exception ex) { Log("打开失败：" + ex.Message); ShowToast("打开失败：" + ex.Message, Mh.GWarn); }
    }

    // ==================== 背景（浅色渐变 + 柔和色块） ====================
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        Mh.PaintAppBackground(e.Graphics, ClientSize.Width, ClientSize.Height);
    }
}

partial class KillSoundApp
{
    // ==================== 判定方式 / 帧捕获 ====================
    bool UseMarkerNow() { return killMethod != 1; }
    bool UseFeedNow() { return killMethod != 0; }

    static double KillMs(long from, long to) { return (to - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }

    Rectangle MpRect(int x, int y, int w, int h)
    {
        Rectangle b = mpBounds.IsEmpty ? Screen.PrimaryScreen.Bounds : mpBounds;
        double sx = (double)b.Width / REF_W, sy = (double)b.Height / REF_H;
        return new Rectangle(b.X + (int)Math.Round(x * sx), b.Y + (int)Math.Round(y * sy),
            Math.Max(1, (int)Math.Round(w * sx)), Math.Max(1, (int)Math.Round(h * sy)));
    }

    Rectangle CalBounds() { return mpBounds.IsEmpty ? Screen.PrimaryScreen.Bounds : mpBounds; }

    Rectangle CalResolve(string id, Rectangle original)
    {
        RectangleF r; CalibrationProfile p = calibrationProfile;
        if (p == null || !p.TryGet(0, id, out r)) return original;
        Rectangle bounds = CalBounds();
        if (p.UsesClient(0, id)) bounds = mpViewport.ClientFor(bounds);
        else if (id == "mark") r = CalibrationProfile.MarkAspect(r, CalibrationProfile.Reference, bounds.Size);
        Rectangle mapped = CalibrationProfile.Map(r, bounds);
        if (!bounds.Contains(mapped) && id == "mark")
        {
            mapped.X = Math.Max(bounds.Left, Math.Min(bounds.Right - mapped.Width, mapped.X));
            mapped.Y = Math.Max(bounds.Top, Math.Min(bounds.Bottom - mapped.Height, mapped.Y));
        }
        return mapped;
    }

    bool CalHas(string id)
    {
        RectangleF r;
        return calibrationProfile != null && !calibrationProfile.IsEmpty && calibrationProfile.TryGet(0, id, out r);
    }
    bool CalHasFeed() { return CalHas("feed0") || CalHas("feed1") || CalHas("feed2"); }
    int CalFeedWidth() { return shiftDetectEnabled ? Math.Max(feedW, victimX + victimW - feedX) : feedW; }
    Rectangle CalFeedOriginal(int slot) { return MpRect(feedX, rowY[slot], CalFeedWidth(), rowH); }
    Rectangle CalFeedRect(int slot) { return CalResolve("feed" + slot, CalFeedOriginal(slot)); }

    Rectangle CalDefaultMarkRect()
    {
        Rectangle b = CalBounds();
        double sx = (double)b.Width / REF_W, sy = (double)b.Height / REF_H;
        int w = Math.Max(40, (int)Math.Round(markW * sy)), h = Math.Max(40, (int)Math.Round(markH * sy));
        return new Rectangle(b.X + b.Width / 2 + (int)(markOffX * sx) - w / 2,
            b.Y + b.Height / 2 + (int)(markOffY * sy) - h / 2, w, h);
    }
    Rectangle MarkRect() { return CalResolve("mark", CalDefaultMarkRect()); }

    Rectangle YoloRoiRect()
    {
        if (yoloCfg == null) yoloCfg = new YoloConfig();
        Rectangle b = CalBounds();
        Rectangle mr = MarkRect();
        double sx = (double)b.Width / REF_W, sy = (double)b.Height / REF_H;
        int w = (int)Math.Round(yoloCfg.RoiWidth * sy), h = (int)Math.Round(yoloCfg.RoiHeight * sy);
        if (w < 32) w = 32; if (h < 32) h = 32;
        if (w > b.Width) w = b.Width; if (h > b.Height) h = b.Height;
        int cx = mr.X + mr.Width / 2 + (int)Math.Round(yoloCfg.RoiOffsetX * sx);
        int cy = mr.Y + mr.Height / 2 + (int)Math.Round(yoloCfg.RoiOffsetY * sy);
        int x = cx - w / 2, y = cy - h / 2;
        if (x < b.Left) x = b.Left; if (y < b.Top) y = b.Top;
        if (x + w > b.Right) x = Math.Max(b.Left, b.Right - w);
        if (y + h > b.Bottom) y = Math.Max(b.Top, b.Bottom - h);
        return new Rectangle(x, y, w, h);
    }

    void EnsureWorkingBuffer(ref Bitmap buf, int w, int h)
    {
        if (buf != null && buf.Width == w && buf.Height == h) return;
        if (buf != null) { try { buf.Dispose(); } catch (Exception ex) { throw new InvalidOperationException("截图失败，本帧无效", ex); } }
        buf = new Bitmap(w, h, PixelFormat.Format24bppRgb);
    }

    bool CaptureIntoBuffer(ref Bitmap buf, Rectangle region, out bool newFrame)
    {
        EnsureWorkingBuffer(ref buf, region.Width, region.Height);
        bool ok;
        try { ok = capture.TryCapture(region, buf, out newFrame); }
        catch (Exception ex) { throw new InvalidOperationException("截图失败，本帧无效", ex); }
        if (!ok) throw new InvalidOperationException("截图失败，本帧无效");
        return newFrame;
    }

    void CopyNormalizedRaw(FrameSource source, Rectangle origin, Rectangle region, int w, int h, ref Bitmap buffer)
    {
        EnsureWorkingBuffer(ref buffer, w, h);
        Rectangle crop = new Rectangle(region.X - origin.X, region.Y - origin.Y, region.Width, region.Height);
        FrameScaler.CopyScaled(source, crop, buffer, 0, 0, w, h);
    }

    Rectangle MarkLargeRect(Rectangle small)
    {
        Rectangle b = CalBounds();
        double sy = (double)b.Height / REF_H;
        int side = Math.Max(120, (int)Math.Round(LARGE_MARK_REF * sy));
        int cx = small.X + small.Width / 2, cy = small.Y + small.Height / 2;
        int x = cx - side / 2, y = cy - side / 2;
        if (x < b.Left) x = b.Left;
        if (y < b.Top) y = b.Top;
        if (x + side > b.Right) x = Math.Max(b.Left, b.Right - side);
        if (y + side > b.Bottom) y = Math.Max(b.Top, b.Bottom - side);
        return new Rectangle(x, y, side, side);
    }

    void PublishYoloFrame(FrameSource source, Rectangle captureOrigin, Rectangle roi)
    {
        if (yoloMarkerMode != 2) return;
        YoloMarkerPipeline p = yoloPipeline;
        if (p == null || source == null) return;
        if (!p.PublishFrame(source, captureOrigin, roi, yoloCaptureTicks, mpGeneration))
        {
            int now = Environment.TickCount;
            if (unchecked(now - yoloLastWarnAt) >= 5000)
            {
                yoloLastWarnAt = now;
                Log("⚠ YOLO 抓帧入队失败（队列已停止或 ROI 越界） roi=(" + roi.X + "," + roi.Y + ") " + roi.Width + "×" + roi.Height);
            }
        }
    }

    unsafe bool CaptureShared()
    {
        mergeSw.Restart();
        bool wantMark = UseMarkerNow(), wantFeed = UseFeedNow();
        int markMode = yoloMarkerMode; // 0=legacy/回退, 1=YOLO初始化中, 2=YOLO
        bool legacyMarker = wantMark && markMode == 0;
        bool yoloMarker = wantMark && markMode == 2;
        Rectangle mr = MarkRect();
        Rectangle lr = legacyMarker ? MarkLargeRect(mr) : Rectangle.Empty;
        Rectangle yr = yoloMarker ? YoloRoiRect() : Rectangle.Empty;
        int feedH = rowY[Math.Max(0, slotCount - 1)] + rowH - rowY[0] + 1;
        int capW = CalFeedWidth();
        Rectangle fr = MpRect(feedX, rowY[0], capW, feedH);
        mpHudShared = false;
        if (wantFeed && CalHasFeed()) return CalCaptureFeed(legacyMarker, yoloMarker, mr, lr, yr, capW, feedH);
        Rectangle union = wantFeed ? fr : Rectangle.Empty;
        if (legacyMarker) union = wantFeed ? Rectangle.Union(Rectangle.Union(mr, lr), fr) : Rectangle.Union(mr, lr);
        else if (yoloMarker) union = wantFeed ? Rectangle.Union(yr, fr) : yr;
        if (legacyMarker) union = IncludeMpHudCapture(union, !wantFeed);
        if (union.Width <= 0 || union.Height <= 0) { lastMergeMs = 0; return false; }
        bool force = !cadence.Adaptive || cadence.IsFast();
        lock (bufLock)
        {
            bool newFrame;
            newFrame = CaptureIntoBuffer(ref mergeBuf, union, out newFrame); mergeRect = union;
            if (!newFrame && !force && lastFrameHashValid && lastFrameHashRect == union &&
                lastFrameHashW == union.Width && lastFrameHashH == union.Height)
            {
                lastMergeMs = (int)mergeSw.ElapsedMilliseconds;
                return false;
            }
            bool process = false;
            using (FrameSource source = new FrameSource(mergeBuf))
            {
                ulong hash = FrameScaler.Fingerprint(source);
                bool geometryChanged = !lastFrameHashValid || lastFrameHashRect != union ||
                    lastFrameHashW != union.Width || lastFrameHashH != union.Height;
                process = force || geometryChanged || hash != lastFrameHash;
                if (!process) return false;
                lastFrameHash = hash; lastFrameHashW = union.Width; lastFrameHashH = union.Height;
                lastFrameHashRect = union; lastFrameHashValid = true;
                if (legacyMarker)
                {
                    CopyNormalizedRaw(source, union, mr, markW, markH, ref markBuf);
                    CopyNormalizedRaw(source, union, lr, 120, 120, ref markLargeBuf);
                }
                if (wantFeed) CopyNormalizedRaw(source, union, fr, capW, feedH, ref feedBuf);
                if (yoloMarker) PublishYoloFrame(source, union, yr);
            }
            lastMergeMs = (int)mergeSw.ElapsedMilliseconds; mergeSeqPublished = ++mergeSeq;
            return process;
        }
    }

    bool CalCaptureFeed(bool legacyMarker, bool yoloMarker, Rectangle mr, Rectangle lr, Rectangle yr, int capW, int feedH)
    {
        Rectangle union = CalFeedRect(0);
        for (int i = 1; i < slotCount; i++) union = Rectangle.Union(union, CalFeedRect(i));
        if (legacyMarker) { union = Rectangle.Union(union, mr); union = Rectangle.Union(union, lr); }
        else if (yoloMarker) union = Rectangle.Union(union, yr);
        if (!CalBounds().Contains(union)) throw new InvalidOperationException("校准范围超出游戏窗口");
        bool force = !cadence.Adaptive || cadence.IsFast();
        lock (bufLock)
        {
            bool newFrame;
            newFrame = CaptureIntoBuffer(ref mergeBuf, union, out newFrame); mergeRect = union;
            if (!newFrame && !force && lastFrameHashValid && lastFrameHashRect == union &&
                lastFrameHashW == union.Width && lastFrameHashH == union.Height)
            {
                lastMergeMs = (int)mergeSw.ElapsedMilliseconds;
                return false;
            }
            bool process = false;
            using (FrameSource source = new FrameSource(mergeBuf))
            {
                ulong hash = FrameScaler.Fingerprint(source);
                bool geometryChanged = !lastFrameHashValid || lastFrameHashRect != union ||
                    lastFrameHashW != union.Width || lastFrameHashH != union.Height;
                process = force || geometryChanged || hash != lastFrameHash;
                if (!process) return false;
                lastFrameHash = hash; lastFrameHashW = union.Width; lastFrameHashH = union.Height;
                lastFrameHashRect = union; lastFrameHashValid = true;
                if (legacyMarker)
                {
                    CopyNormalizedRaw(source, union, mr, markW, markH, ref markBuf);
                    CopyNormalizedRaw(source, union, lr, 120, 120, ref markLargeBuf);
                }
                EnsureWorkingBuffer(ref feedBuf, capW, feedH);
                FrameScaler.Fill(feedBuf, 0, 0, 0);
                for (int i = 0; i < slotCount; i++)
                {
                    Rectangle row = CalFeedRect(i);
                    Rectangle crop = new Rectangle(row.X - union.X, row.Y - union.Y, row.Width, row.Height);
                    FrameScaler.CopyScaled(source, crop, feedBuf, 0, rowY[i] - rowY[0], capW, rowH);
                }
                if (yoloMarker) PublishYoloFrame(source, union, yr);
            }
            lastMergeMs = (int)mergeSw.ElapsedMilliseconds; mergeSeqPublished = ++mergeSeq;
            return process;
        }
    }

    Rectangle IncludeMpHudCapture(Rectangle original, bool enabledForMarker)
    {
        if (!enabledForMarker) return original;
        Rectangle viewport = CalBounds();
        mpHudFeedRect = CalResolve("hudfeed", CalibrationProfile.Map(MpHudFeedRegion, viewport));
        mpHudScoreRect = CalResolve("hudscore", CalibrationProfile.Map(MpHudScoreRegion, viewport));
        Rectangle region = Rectangle.Union(Rectangle.Union(original, mpHudFeedRect), mpHudScoreRect);
        if (!viewport.Contains(region)) return original;
        mpHudShared = true;
        return region;
    }

    MpHudKillSample ReadMpHudSample()
    {
        Rectangle feed = mpHudFeedRect, score = mpHudScoreRect;
        feed.Offset(-mergeRect.X, -mergeRect.Y);
        score.Offset(-mergeRect.X, -mergeRect.Y);
        return MpHudKillVision.Scan(mergeBuf, feed, score);
    }

    // ==================== 游戏窗口 / 前台判定 ====================
    bool MultiplayerAllowed()
    {
        if (!enabled) return false;
        lock (mpBindingLock) return MultiplayerAllowedCore();
    }

    bool MultiplayerAllowedCore()
    {
        if (!enabled) return false;
        IntPtr active = GetForegroundWindow();
        if (!mpForegroundOnly) { mpBounds = mpViewport.Observe(IntPtr.Zero, Screen.PrimaryScreen.Bounds); return true; }
        if (active == IntPtr.Zero || IsIconic(active)) return false;
        int now = Environment.TickCount;
        if (active == mpWindow && unchecked(now - mpBindAt) < 80 && !mpBounds.IsEmpty) return true;
        StringBuilder cls = new StringBuilder(128); GetClassName(active, cls, 128);
        if (cls.ToString().IndexOf("UnityWndClass", StringComparison.OrdinalIgnoreCase) < 0) { mpBounds = Rectangle.Empty; return false; }
        RECT r; POINT p = new POINT();
        if (!GetClientRect(active, out r) || !ClientToScreen(active, ref p)) return false;
        Rectangle bounds = new Rectangle(p.X, p.Y, r.Right - r.Left, r.Bottom - r.Top);
        if (bounds.Width < 640 || bounds.Height < 480 || !SystemInformation.VirtualScreen.Contains(bounds)) return false;
        bounds = mpViewport.Observe(active, bounds);
        if (active != mpWindow || bounds != mpBounds)
        {
            System.Threading.Interlocked.Increment(ref mpGeneration);
            mpNeedsBaseline = true;
            YoloMarkerPipeline yp = yoloPipeline;
            if (yp != null) { try { yp.NotifyGeneration(mpGeneration); } catch { } }
        }
        mpBindAt = now; mpWindow = active; mpBounds = bounds; return true;
    }

    Rectangle FindGameClientBounds()
    {
        IntPtr best = IntPtr.Zero; int bestArea = 0;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            try
            {
                if (!IsWindowVisible(h)) return true;
                StringBuilder sb = new StringBuilder(128); GetClassName(h, sb, 128);
                if (sb.ToString().IndexOf("UnityWndClass", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    RECT r; GetClientRect(h, out r);
                    int area = (r.Right - r.Left) * (r.Bottom - r.Top);
                    if (area > bestArea) { bestArea = area; best = h; }
                }
            }
            catch { }
            return true;
        }, IntPtr.Zero);
        if (best != IntPtr.Zero)
        {
            RECT r; GetClientRect(best, out r); POINT p = new POINT(); ClientToScreen(best, ref p);
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            if (w >= 640 && h >= 480)
            {
                Rectangle bounds = new Rectangle(p.X, p.Y, w, h);
                if (SystemInformation.VirtualScreen.Contains(bounds)) return bounds;
            }
        }
        return Rectangle.Empty;
    }

    void TryBindGameForDisplay()
    {
        Rectangle found = Rectangle.Empty;
        IntPtr active = GetForegroundWindow();
        if (active != IntPtr.Zero && !IsIconic(active))
        {
            StringBuilder cls = new StringBuilder(128); GetClassName(active, cls, 128);
            if (cls.ToString().IndexOf("UnityWndClass", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                RECT r; POINT p = new POINT();
                if (GetClientRect(active, out r) && ClientToScreen(active, ref p))
                {
                    Rectangle b = new Rectangle(p.X, p.Y, r.Right - r.Left, r.Bottom - r.Top);
                    if (b.Width >= 640 && b.Height >= 480 && SystemInformation.VirtualScreen.Contains(b)) found = b;
                }
            }
        }
        if (found.IsEmpty) found = FindGameClientBounds();
        if (found.IsEmpty) return;
        Rectangle observed = mpViewport.Observe(IntPtr.Zero, found);
        lock (mpBindingLock) { mpBounds = observed; }
        UpdateModeLine();
    }

    void ResetDetectionState()
    {
        ResetMpRuntime();
        lock (mpStateLock)
        {
            slotGold[0] = slotGold[1] = slotGold[2] = false;
            goldSlotsPrev = 0; patPrev = 0;
            for (int i = 0; i < 3; i++) { slotEnterFrames[i] = 0; slotExitFrames[i] = 0; slotNonGoldFrames[i] = 0; }
        }
        PublishUiState();
    }

    void ResetMpRuntime()
    {
        precisePending = false; precisePendingLarge = false; precisePendingAt = 0; precisePendingHash = 0;
        standaloneEpisodeActive = false; standaloneEpisodeGoldOk = false; standaloneEpisodeLastAt = 0; lastStandaloneBlockLog = 0;
        lastGoldRowSignalAt = 0; lastGoldFireAt = 0; lastCooldownLogAt = 0; lastFeedOccupiedAt = 0; lastFeedVictimAt = 0; lastPinkScopeAt = 0; lastLargeHitAt = 0;
        feedHadContent = false; feedAbsorbUntil = 0; feedTopHistNext = 0; feedTopHistCount = 0;
        feedSeenNext = 0; feedSeenCount = 0;
        lastFeedFallbackAt = 0; lastFeedGuardLogAt = 0;
        CancelDualFeedFallback();
        lock (mpStateLock)
        {
            mpCandidateFirst = 0; mpCandidateSeenAt = 0; aimLiveHudAt = 0; aimHudWasLive = false;
            System.Threading.Interlocked.Increment(ref mpGeneration);
            mpMarkerLatch.Reset(Environment.TickCount, false);
            mpHudKillLatch.Reset();
            reticlePriority.Reset();
            markShown = false;
            lastKillAtMs = lastMarkFireAt = lastFeedFireAt = lastTrigger = 0;
            lastFeedSeq = mergeSeq; mpNeedsBaseline = true;
            lastFrameHashValid = false;
            cadence.ResetFast();
            lock (pairStateLock) { feedWait.Clear(); markWait.Clear(); }
        }
        lock (bufLock) { mpHudShared = false; mpHudFeedRect = Rectangle.Empty; mpHudScoreRect = Rectangle.Empty; }
        YoloMarkerPipeline yp = yoloPipeline;
        if (yp != null) { try { yp.NotifyGeneration(mpGeneration); } catch { } }
        PublishUiState();
    }

    // ==================== YOLO 红叉识别 ====================
    void YoloLog(string msg) { Log(msg); }

    string EffectiveYoloText()
    {
        if (yoloMarkerMode == 2) return "yolo";
        if (yoloMarkerMode == 1)
            return (yoloCfg != null && yoloCfg.IsYolo && yoloCfg.LazyLoad && yoloPipeline == null)
                ? "yolo(按需加载)" : "yolo(初始化中)";
        return (yoloCfg != null && yoloCfg.IsYolo) ? "legacy(回退)" : "legacy";
    }

    void ConfigureYoloRuntime()
    {
        lock (yoloLifecycleLock)
        {
            int epoch = ++yoloEpoch;
            yoloMarkerMode = 1; // pause the marker channel while the runtime is swapped
            yoloBackendLabel = "";
            YoloMarkerPipeline old = yoloPipeline;
            yoloPipeline = null;
            if (old != null)
            {
                try { old.Stop(); }
                catch (Exception ex) { Log("⚠ 停止旧 YOLO 管线异常：" + ex.Message); }
            }
            markShown = false;
            if (yoloCfg == null) yoloCfg = new YoloConfig();
            yoloCfg.Normalize();
            if (!yoloCfg.IsYolo)
            {
                yoloMarkerMode = 0;
                if (old != null) Log("识别引擎=legacy，YOLO 已停用");
                return;
            }
            if (yoloCfg.LazyLoad && !MultiplayerAllowed())
            {
                // Do not preload the model or the CUDA/DirectML runtime while there is
                // no foreground game window. The maintenance timer loads it on demand.
                yoloMarkerMode = 1;
                yoloBackendLabel = "";
                yoloLastGameActiveAt = 0;
                YoloLog("YOLO 按需加载：当前没有前台游戏窗口，模型和显卡后端暂不加载（游戏窗口激活后自动加载；按需加载=0 可关闭）");
                try { UpdateTopStatus(); } catch { }
                return;
            }
            string full;
            try
            {
                full = yoloCfg.ResolveModelPath(Application.StartupPath);
                if (!File.Exists(full))
                {
                    OnYoloFailed(epoch, "模型文件不存在：" + full);
                    return;
                }
            }
            catch (Exception ex)
            {
                OnYoloFailed(epoch, "模型路径解析失败：" + ex.Message);
                return;
            }
            YoloMarkerPipeline p = null;
            try
            {
                p = new YoloMarkerPipeline(yoloCfg, full, epoch, mpGeneration, YoloLog, OnYoloReady, OnYoloFailed, OnYoloTrigger);
            }
            catch (Exception ex)
            {
                OnYoloFailed(epoch, "YOLO 管线创建失败：" + ex.Message);
                return;
            }
            yoloPipeline = p;
            yoloMarkerMode = 1;
            yoloLastGameActiveAt = Environment.TickCount;
            Log("YOLO 初始化中：模型=" + full + "  模型结构=" + YoloModelName(yoloCfg) + "  设备=" + yoloCfg.Device + "  阈值=" + yoloCfg.ConfidenceThreshold.ToString("0.000") + "  爆头阈值=" + yoloCfg.HeadshotConfidenceThreshold.ToString("0.000") + "  输入=" + yoloCfg.InputSize + "  窗口=" + yoloCfg.Hits + "/" + yoloCfg.Window + "  冷却=" + yoloCfg.CooldownMs + "ms  再武装=" + yoloCfg.RearmMs + "ms  队列=" + yoloCfg.QueueCapacity);
            p.Start();
        }
    }

    void YoloMemoryMaintenance()
    {
        if (cfgReloading || yoloCfg == null || !yoloCfg.IsYolo || !yoloCfg.LazyLoad) return;
        if (yoloMarkerMode == 0) return; // YOLO failed and legacy 回退正在工作，不改动引擎状态
        bool gameActive = false;
        try { gameActive = enabled && MultiplayerAllowed(); }
        catch { return; }
        if (gameActive)
        {
            yoloLastGameActiveAt = Environment.TickCount;
            if (yoloPipeline == null && yoloMarkerMode == 1)
            {
                // The foreground game window just appeared (or returned after idle):
                // build the YOLO pipeline/session now.
                try { ConfigureYoloRuntime(); }
                catch (Exception ex) { YoloLog("⚠ YOLO 按需加载失败：" + ex.Message); }
            }
            return;
        }
        if (yoloPipeline == null) return;
        int idleSeconds = yoloCfg.IdleUnloadSeconds;
        if (idleSeconds <= 0) return;
        int last = yoloLastGameActiveAt;
        if (last == 0) { yoloLastGameActiveAt = Environment.TickCount; return; }
        if (unchecked(Environment.TickCount - last) < idleSeconds * 1000) return;
        SuspendYoloRuntimeForIdle();
    }

    void SuspendYoloRuntimeForIdle()
    {
        long wsBefore = 0, wsAfter = 0;
        int idleSeconds = yoloCfg != null ? yoloCfg.IdleUnloadSeconds : 0;
        try { using (System.Diagnostics.Process proc = System.Diagnostics.Process.GetCurrentProcess()) wsBefore = proc.WorkingSet64 / (1024 * 1024); } catch { }
        try
        {
            if (enabled && MultiplayerAllowed())
            {
                yoloLastGameActiveAt = Environment.TickCount;
                return;
            }
        }
        catch { return; }
        lock (yoloLifecycleLock)
        {
            if (yoloCfg == null || !yoloCfg.IsYolo || !yoloCfg.LazyLoad) return;
            if (yoloPipeline == null || yoloMarkerMode == 0) return;
            ++yoloEpoch;
            yoloMarkerMode = 1;
            yoloBackendLabel = "";
            YoloMarkerPipeline old = yoloPipeline;
            yoloPipeline = null;
            if (old != null)
            {
                try { old.Stop(); }
                catch (Exception ex) { YoloLog("⚠ 停止 YOLO（空闲释放）异常：" + ex.Message); }
            }
            markShown = false;
            yoloLastGameActiveAt = 0;
        }
        try
        {
            using (System.Diagnostics.Process proc = System.Diagnostics.Process.GetCurrentProcess())
                wsAfter = proc.WorkingSet64 / (1024 * 1024);
        }
        catch { }
        try
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try { GC.Collect(2, GCCollectionMode.Optimized, false); } catch { }
            });
        }
        catch { }
        YoloLog("YOLO 空闲卸载：" + idleSeconds + "s 没有前台游戏窗口，已释放模型/显卡后端并请求后台非阻塞回收 " + wsBefore + "→" + wsAfter + "MB（检测模型和阈值不变；游戏窗口激活后自动重新加载）");
        try
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke((MethodInvoker)delegate { UpdateTopStatus(); });
        }
        catch { }
    }

    void OnYoloReady(int epoch, string backendSummary)
    {
        if (epoch != yoloEpoch) return;
        yoloBackendLabel = YoloBackendShortLabel(backendSummary);
        yoloMarkerMode = 2;
        string activeModel = yoloPipeline != null ? yoloPipeline.ModelKindName : YoloModelName(yoloCfg);
        YoloLog("YOLO 红叉识别已启用：后端=" + backendSummary + "  模型结构=" + activeModel + "  生效=yolo（配置设备=" + yoloCfg.Device + "，阈值=" + yoloCfg.ConfidenceThreshold.ToString("0.000") + "，爆头阈值=" + yoloCfg.HeadshotConfidenceThreshold.ToString("0.000") + "）");
        try
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke((MethodInvoker)delegate { UpdateTopStatus(); });
        }
        catch { }
    }

    void OnYoloFailed(int epoch, string message)
    {
        if (epoch != yoloEpoch) return;
        yoloMarkerMode = 0;
        yoloBackendLabel = "";
        mpNeedsBaseline = true;
        YoloLog("⚠ YOLO 不可用：" + message);
        YoloLog("⚠ 已自动回退到 legacy 准星识别（仅本次运行；配置仍为 引擎=" + (yoloCfg != null ? yoloCfg.Engine : "?") + "，修正模型/运行库后重载配置或重启程序即可重试）");
        try
        {
            if (IsHandleCreated && !IsDisposed)
                BeginInvoke((MethodInvoker)delegate { UpdateTopStatus(); if (uiReady) ShowToast("YOLO 不可用，已回退旧识别", Mh.GWarn); });
        }
        catch { }
    }

    void OnYoloTrigger(YoloTriggerInfo info)
    {
        if (info == null || info.Epoch != yoloEpoch) return;
        cadence.RequestFast();
        lock (mpStateLock)
        {
            if (info.Generation != mpGeneration || yoloMarkerMode != 2) return;
            bool head = info.ClassId == 1;
            string why = (head ? "爆头击杀(YOLO红叉)" : "普通击杀(YOLO红叉)")
                + " ★ 置信度=" + info.Confidence.ToString("0.000") + " 窗口=" + info.WindowHits + "/" + info.WindowSize
                + " bbox=" + (info.BBox.HasValue ? info.BBox.Value.X.ToString("0") + "," + info.BBox.Value.Y.ToString("0") + "," + info.BBox.Value.Width.ToString("0") + "×" + info.BBox.Value.Height.ToString("0") : "none");
            CommitMarkerKill(info.NowMs, head, why, info.TimingText, info.Generation);
        }
    }

    bool MarkerShownNow()
    {
        if (yoloMarkerMode == 2)
        {
            YoloMarkerPipeline p = yoloPipeline;
            return p != null && p.LastDetected;
        }
        if (yoloMarkerMode == 1) return false;
        return markShown;
    }

    void LogYoloStartupConfig()
    {
        if (yoloCfg == null) yoloCfg = new YoloConfig();
        string model = yoloCfg.ModelPath;
        try { model = yoloCfg.ResolveModelPath(Application.StartupPath); } catch { }
        Log("识别引擎配置：" + yoloCfg.Engine + "（当前生效 " + EffectiveYoloText() + "）  模型=" + model
            + "  配置模型结构=" + yoloCfg.ModelArch);
        if (!yoloCfg.IsYolo) { Log("YOLO 未启用：识别引擎=legacy（红叉走旧算法）"); return; }
        Rectangle yr = YoloRoiRect();
        Log("YOLO 配置：设备=" + yoloCfg.Device + "（auto=优先CUDA，其次DirectML，失败回退CPU）  置信度阈值=" + yoloCfg.ConfidenceThreshold.ToString("0.000")
            + "  爆头阈值=" + yoloCfg.HeadshotConfidenceThreshold.ToString("0.000")
            + "  输入尺寸=" + yoloCfg.InputSize + "x" + yoloCfg.InputSize
            + "  窗口=" + yoloCfg.Hits + "/" + yoloCfg.Window + "  冷却=" + yoloCfg.CooldownMs + "ms  再次武装=" + yoloCfg.RearmMs + "ms  队列容量=" + yoloCfg.QueueCapacity
            + "  截图速率=" + CaptureRateText(yoloCfg)
            + "  CUDA显存优化=" + (yoloCfg.CudaMemoryOptimized ? "开" : "关")
            + "  按需加载=" + (yoloCfg.LazyLoad ? ("开(" + yoloCfg.IdleUnloadSeconds + "s)") : "关"));
        Log("YOLO ROI：参考 偏移=(" + yoloCfg.RoiOffsetX + "," + yoloCfg.RoiOffsetY + ") 尺寸=" + yoloCfg.RoiWidth + "×" + yoloCfg.RoiHeight
            + "（2560×1440 基准）→ 实际框=(" + yr.X + "," + yr.Y + ") " + yr.Width + "×" + yr.Height + "；检测器内不再裁剪");
    }

    // ==================== 准星红叉检测线程 ====================
    int EffectiveCaptureNormalMs()
    {
        int normal = captureNormalMs;
        YoloConfig cfg = yoloCfg;
        int fps = cfg != null ? cfg.CaptureFps : 0;
        if (yoloMarkerMode == 2 && fps > 0)
        {
            // Let the selected YOLO screenshot rate drive the capture cadence
            // too (e.g. 30/60/120fps), while the fast candidate window stays
            // bounded by markSampleMs.
            int rateMs = (int)(1000.0 / fps);
            if (rateMs < 1) rateMs = 1;
            normal = rateMs;
        }
        return Math.Max(1, normal);
    }

    void StartMarkerThread()
    {
        try
        {
            if (markThread != null) return;
            markThreadRun = true;
            markThread = new Thread(delegate()
            {
                using (PrecisionWait waitTimer = new PrecisionWait())
                {
                    System.Diagnostics.Stopwatch loopSw = System.Diagnostics.Stopwatch.StartNew();
                    while (markThreadRun)
                    {
                        long gap = loopSw.ElapsedMilliseconds; loopSw.Restart();
                        if (gap > 0 && gap < 1000) { mkGapSum += (int)gap; mkGapN++; if (gap > mkGapMax) mkGapMax = (int)gap; }
                        markSw.Restart();
                        bool active = enabled && (UseMarkerNow() || UseFeedNow());
                        if (active)
                        {
                            try { MarkerTickWorker(); } catch { }
                        }
                        else captureGateActive = false;
                        bool gameActive = active && captureGateActive;
                        int spent = (int)markSw.ElapsedMilliseconds;
                        int wait = cadence.NextWait(gameActive, spent, EffectiveCaptureNormalMs());
                        if (wait > 0) waitTimer.Wait(wait);
                    }
                }
            });
            markThread.IsBackground = true;
            markThread.Name = "抓屏检测";
            try { markThread.Priority = ThreadPriority.AboveNormal; } catch { }
            markThread.Start();
            Log("检测线程已启动：自适应采样 快=" + markSampleMs + "ms 常规=" + captureNormalMs
                + "ms 无游戏=" + captureIdleMs + "ms 候选保持=" + captureHoldMs
                + "ms（优先 AboveNormal；DXGI/GDI 自动回退）");
        }
        catch (Exception ex) { Log("⚠ 检测线程启动失败: " + ex.Message); }
    }

    void MarkerTickWorker()
    {
        lock (mpStateLock)
        {
            captureGateActive = false;
            if (!MultiplayerAllowed())
            {
                if (mpWasActive) { ResetMpRuntime(); mpWasActive = false; }
                return;
            }
            captureGateActive = true;
            mpWasActive = true;
            try
            {
                MarkerTickWorkerCore();
                ProcessFeedFrame();
                PublishUiState();
            }
            catch (Exception ex)
            {
                ResetMpRuntime();
                PublishUiState();
                if (unchecked(Environment.TickCount - mpCaptureWarnAt) > 5000)
                { mpCaptureWarnAt = Environment.TickCount; Log("[多人] 本帧无效：" + ex.Message); }
            }
        }
    }

    void ProcessFeedFrame()
    {
        if (!UseFeedNow()) return;
        feedFrameCount++;
        if (mergeSeq == lastFeedSeq)
        {
            // Unchanged screen: keep the "non-gold for armMs" virtual frame
            // counter advancing without paying for a full pixel scan.
            for (int i = 0; i < slotCount; i++)
                if (!slotGold[i] && slotNonGoldFrames[i] < 1000000) slotNonGoldFrames[i]++;
            return;
        }
        lastFeedSeq = mergeSeq;
        long scanStart = System.Diagnostics.Stopwatch.GetTimestamp();
        CountSlots(feedBuf, out meanFeed);
        lastFeedMs = (int)KillMs(scanStart, System.Diagnostics.Stopwatch.GetTimestamp());
        lastCapMs = lastMergeMs;
        if (meanFeed < 2 && unchecked(Environment.TickCount - blackWarnAt) > 30000)
        {
            blackWarnAt = Environment.TickCount;
            Log("⚠ 抓到的画面是全黑的（击杀栏区域平均亮度 " + meanFeed.ToString("0.0") + "）——"
                + "当前抓屏后端=" + (capture != null ? capture.Backend : "?")
                + "；可能处于受保护内容、独占全屏限制或抓屏后端不可用。"
                + "可尝试把游戏显示模式改成【窗口全屏 / 无边窗口】、关闭【全屏优化】，或改用 GDI 抓屏后端。");
        }
        FeedTick(UseMarkerNow());
        frameMsSum += KillMs(scanStart, System.Diagnostics.Stopwatch.GetTimestamp());
        frameMsCount++;
        if (frameMsCount >= 25) { lastAvgMs = frameMsSum / frameMsCount; frameMsSum = 0; frameMsCount = 0; }
    }

    bool MarkerScan(bool checkContinuation, out bool stillVisible, out bool supplemental, out string detector)
    { return MarkerScan(markBuf, checkContinuation, out stillVisible, out supplemental, out detector); }

    bool MarkerScan(Bitmap scanBuf, bool checkContinuation, out bool stillVisible, out bool supplemental, out string detector)
    {
        detector = null; stillVisible = supplemental = false;
        bool result = MultiplayerVision.MarkerWithEvidence(scanBuf, markArmMin, markCenterMax,
            markArmPx, out markCenterPx, checkContinuation, out stillVisible, out detector);
        if (!result && AimSupplementAllowed(Environment.TickCount))
        {
            int[] measured = markerMeasuredScratch; int filteredCenter;
            if (AimMarkerVision.Marker(scanBuf, markArmMin, markCenterMax, measured, out filteredCenter))
            {
                Array.Copy(measured, markArmPx, 4); markCenterPx = filteredCenter;
                result = supplemental = true; detector = "瞄准补充分支";
            }
        }
        return result;
    }

    bool AimSupplementAllowed(int now)
    {
        int seen = aimLiveHudAt;
        return enabled && seen != 0 && unchecked(now - seen) >= 0 && unchecked(now - seen) <= 600;
    }

    void AimHudTick()
    {
        int now = Environment.TickCount;
        if (unchecked(now - lastAimHudScan) < 200) return;
        lastAimHudScan = now;
        try
        {
            Rectangle r = CalResolve("death", MpRect(56, 40, 360, 110));
            if (aimHudRawRect != r) { aimHudRawRect = r; aimHudRawValid = false; }
            bool newFrame;
            try { newFrame = CaptureIntoBuffer(ref aimHudRawBuf, r, out newFrame); }
            catch
            {
                bool ok;
                EnsureWorkingBuffer(ref aimHudRawBuf, r.Width, r.Height);
                try { ok = aimHudGdi.TryCapture(r, aimHudRawBuf, out newFrame); }
                catch { ok = false; }
                if (!ok) return;
                newFrame = true;
            }
            if (!newFrame && !aimHudRawValid)
            {
                try { aimHudGdi.TryCapture(r, aimHudRawBuf, out newFrame); newFrame = true; }
                catch { return; }
            }
            if (!newFrame && !aimHudRawValid) return;
            using (FrameSource source = new FrameSource(aimHudRawBuf))
            {
                EnsureWorkingBuffer(ref aimHudBuf, 360, 110);
                FrameScaler.CopyScaled(source, new Rectangle(0, 0, r.Width, r.Height), aimHudBuf, 0, 0, 360, 110);
            }
            aimHudRawValid = true;
            bool live = AimHudVision.Live(aimHudBuf);
            if (live)
            {
                if (!aimHudWasLive) cadence.RequestFast();
                aimLiveHudAt = now;
            }
            aimHudWasLive = live;
        }
        catch { }
    }

    void MarkerTickWorkerCore()
    {
        if (!MultiplayerAllowed()) return;
        if (UseMarkerNow() && yoloMarkerMode == 0) AimHudTick();
        int context = mpGeneration;
        long captureStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        yoloCaptureTicks = captureStarted;
        if (yoloMarkerMode == 2)
        {
            YoloMarkerPipeline yp = yoloPipeline;
            long lastDet = yp != null ? yp.LastDetectionTicks : 0;
            if (lastDet != 0)
            {
                double ageMs = (captureStarted - lastDet) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (ageMs >= 0 && ageMs <= captureHoldMs) cadence.RequestFast();
            }
        }
        if (!CaptureShared()) return;
        long captured = System.Diagnostics.Stopwatch.GetTimestamp();
        if (!MultiplayerAllowed() || context != mpGeneration) return;
        int markerMode = yoloMarkerMode;
        if (markerMode != 0) return; // YOLO 初始化中或已生效：旧红叉判定链全部绕过；YOLO 帧已在抓屏时入队
        bool stillVisible = false;
        bool checkContinuation = mpMarkerLatch.CheckContinuation(Environment.TickCount);
        bool useMarker = UseMarkerNow();
        Bitmap scanSmall = markBuf, scanLarge = markLargeBuf;
        if (useMarker && redEnhanceEnabled)
        {
            RedEnhance.Apply(markBuf, ref markEnhBuf);
            RedEnhance.Apply(markLargeBuf, ref markEnhLargeBuf);
            scanSmall = markEnhBuf; scanLarge = markEnhLargeBuf;
        }
        bool mintSight = false;
        bool headshot = useMarker && HeadshotMarkerVision.Scan(markBuf, out mintSight);
        int markerNow = Environment.TickCount;
        bool recentMintSight = mpMarkerLatch.TrackMintSight(mintSight, markerNow);
        string detector = headshot ? "内圈爆头" : null;
        bool longHeadshot = useMarker && !headshot && HeadshotMarkerVision.OutlinedWideMarker(markBuf, recentMintSight);
        headshot |= longHeadshot;
        bool supplemental = false;
        if (longHeadshot) detector = "描边长臂";
        bool ordinary = useMarker && !headshot && MarkerScan(scanSmall, checkContinuation, out stillVisible, out supplemental, out detector);
        int nowMs = Environment.TickCount;
        // ===== v1.15 重构：回归原版 v1 决策链（MarkerScan → mpMarkerLatch → MpHudKillLatch → ReticleGeometry → reticlePriority）=====
        // 仅保留高射速大叉候选：小框未命中时，用同一套 MultiplayerVision 扫描 180px 大框；不再使用 Precision/Strict/Pink/Bright/金行硬门槛。
        bool largeMarker = false;
        if (useMarker && !headshot)
        {
            int[] la = largeArmScratch; int lc; bool lStill = false, lSupp = false; string lDet = null;
            bool lRes = MultiplayerVision.MarkerWithEvidence(scanLarge, markArmMin, markCenterMax, la, out lc, checkContinuation, out lStill, out lDet);
            if (!lRes && AimSupplementAllowed(Environment.TickCount))
            {
                int[] lm = largeAimScratch; int lfc;
                if (AimMarkerVision.Marker(scanLarge, markArmMin, markCenterMax, lm, out lfc))
                {
                    Array.Copy(lm, la, 4); lc = lfc; lRes = true; lSupp = true; lDet = "大框瞄准补充";
                }
            }
            if (lRes)
            {
                largeMarker = true;
                if (!ordinary)
                {
                    Array.Copy(la, markArmPx, 4); markCenterPx = lc; ordinary = true; supplemental = lSupp; detector = lDet ?? "大框红叉";
                }
            }
        }
        int precisionScore = -1;
        bool now = headshot || ordinary;
        bool latchHit = now;
        if (headshot)
        {
            Array.Clear(markArmPx, 0, markArmPx.Length);
            markCenterPx = 0;
        }
        long scanned = System.Diagnostics.Stopwatch.GetTimestamp();
        bool redCandidate = (headshot || Math.Min(Math.Min(markArmPx[0], markArmPx[1]), Math.Min(markArmPx[2], markArmPx[3])) >= markArmMin && markCenterPx <= markCenterMax);
        if (redCandidate) { if (mpCandidateFirst == 0) mpCandidateFirst = scanned; mpCandidateSeenAt = nowMs; cadence.RequestFast(); }
        else if (unchecked(nowMs - mpCandidateSeenAt) > 120) mpCandidateFirst = 0;
        if (mpNeedsBaseline)
        {
            mpNeedsBaseline = false;
            mpMarkerLatch.Reset(nowMs, false);
            mpHudKillLatch.Reset();
            reticlePriority.Reset();
            mpMarkerLatch.TrackMintSight(mintSight, nowMs);
            return;
        }
        markShown = now;
        markCycleCount++;
        bool accepted = mpMarkerLatch.Observe(latchHit, stillVisible, nowMs, markConfirm, markRearmMs, supplemental);
        if (accepted || stillVisible) cadence.RequestFast();
        // 击杀后才出现的长臂红叉只用来判定音效类型，本身不会触发一次新击杀
        bool wideHeadshot = longHeadshot || accepted && !headshot && HeadshotMarkerVision.WideMarkerAfterKill(markBuf, recentMintSight);
        headshot |= wideHeadshot;
        string hudSource = null;
        bool markerAccepted = accepted, colorCross = false, suppressed = false;
        int specialized = recentMintSight && accepted ? (headshot ? 2 : 1) : 0;
        bool freshSkull = false;
        bool hudScoreNow = false;
        int profileType = 0, geometryType = 0;
        double bodyFit = 0, headFit = 0;
        if (mpHudShared && useMarker)
        {
            MpHudKillSample sample = ReadMpHudSample();
            hudScoreNow = sample.ScoreX != 0 || mpHudKillLatch.ScorePending;
            bool scoreWide = (sample.ScoreX != 0 || mpHudKillLatch.ScorePending) &&
                HeadshotMarkerVision.WideMarkerAfterKill(markBuf, true);
            int choice = mpHudKillLatch.Observe(sample, nowMs, accepted, accepted && headshot,
                MpHudKillVision.SupportingCross(markBuf), scoreWide);
            if (DebugLogEnabled && mpHudKillLatch.CandidateEvidence != null) LogDebug("[击杀兜底候选] " + mpHudKillLatch.CandidateEvidence);
            freshSkull = mpHudKillLatch.FreshSkull;
            accepted = choice != 0;
            headshot = choice == 2;
            if (accepted) hudSource = mpHudKillLatch.Source;
        }
        if (useMarker)
        {
            Bitmap geoBuf = largeMarker ? markLargeBuf : markBuf;
            int shape = ReticleGeometry.Classify(geoBuf, out colorCross, out profileType, out bodyFit, out headFit);
            geometryType = shape;
            if (specialized != 0) specialized = ReticleGeometry.RefineConfirmedType(geoBuf, specialized);
            if (recentMintSight) shape = 0;
            if (!colorCross && specialized == 0 && (hudSource == null || hudSource == "准星")) accepted = false;
            bool neutral = !colorCross && specialized == 0 && reticlePriority.CheckNeutral(nowMs) && ReticleGeometry.HasNeutralMarker(geoBuf);
            if (mpHudShared && mpHudKillLatch.EndedLife) reticlePriority.DiscardScoreCandidate();
            int final = reticlePriority.Observe(shape, nowMs, accepted ? (headshot ? 2 : 1) : 0, hudSource ?? "准星", specialized, colorCross, neutral);
            if (final != 0 && (reticlePriority.Source == "红叉形状" || reticlePriority.Source == "准星红叉"))
                final = ReticleGeometry.ResolveType(final, profileType, freshSkull);
            accepted = final != 0; headshot = final == 2;
            if (accepted) hudSource = reticlePriority.Source;
        }
        // v1.17：高射速连杀重武装——大框持续红叉在残留保护窗后允许重新触发（原版 latch 把连续红叉当成同一次）
        if (!accepted && largeMarker && !headshot && lastMarkFireAt != 0 && unchecked(nowMs - lastMarkFireAt) >= MARKER_DUP_GUARD_MS)
        {
            accepted = true; hudSource = "高射速大框";
        }
        // v1.18：只保留高射速大框兜底（大框严格档/强档），其余恢复原版 v1 判定
        if (!accepted && useMarker && !headshot)
        {
            int largeScore = PrecisionMarker.Score(scanLarge);
            double largeCont = PrecisionMarker.LastContinuity;
            int largeStrict = PrecisionMarker.ScoreStrict(scanLarge);
            if (DebugLogEnabled && unchecked(nowMs - mpPrecisionLogAt) >= 300) { mpPrecisionLogAt = nowMs; LogDebug("[高射速大框] score=" + largeScore + " strict=" + largeStrict + " cont=" + largeCont.ToString("F2")); }
            bool hrGold = lastGoldFireAt != 0 && unchecked(nowMs - lastGoldFireAt) >= 0 && unchecked(nowMs - lastGoldFireAt) <= 450;
            bool largeHit = largeScore >= PrecisionMarker.MediumScore || largeStrict >= PrecisionMarker.MediumScore;
            bool freshLargeEpisode = lastLargeHitAt == 0 || unchecked(nowMs - lastLargeHitAt) >= 150;
            if (largeHit) lastLargeHitAt = nowMs;
            if ((largeStrict >= PrecisionMarker.MediumScore || (largeScore >= PrecisionMarker.StrongScore && largeCont >= 0.80)) && (hudScoreNow || freshSkull || hrGold || freshLargeEpisode))
            {
                accepted = true; hudSource = "高射速大框";
            }
        }
        // v1.20：红墙竖条假叉——小框/大框都没有达到中等红叉分数时，不接受“红叉形状”
        if (accepted && !headshot && hudSource == "红叉形状")
        {
            int rs = PrecisionMarker.Score(scanSmall);
            int rl = PrecisionMarker.Score(scanLarge);
            if (rs < PrecisionMarker.MediumScore && rl < PrecisionMarker.MediumScore) { accepted = false; suppressed = true; }
        }
        // v1.19：准星红叉必须有击杀确认（HUD 得分/新金行/骷髅），否则是射击命中红 X，不响
        if (accepted && !headshot && hudSource == "准星红叉")
        {
            bool goldRecent = lastGoldFireAt != 0 && unchecked(nowMs - lastGoldFireAt) >= 0 && unchecked(nowMs - lastGoldFireAt) <= 450;
            if (!goldRecent && !freshSkull) { accepted = false; suppressed = true; }
        }
        if (accepted && lastMarkFireAt != 0 && unchecked(nowMs - lastMarkFireAt) >= 0 && unchecked(nowMs - lastMarkFireAt) < MARKER_DUP_GUARD_MS)
        {
            // 同一次击杀残留的第二次红叉接受（红叉持续/闪回）在残留保护窗内不重复响；
            // 保护窗仅 220ms，不阻挡 333~500ms 内真实快速连杀。
            if (DebugLogEnabled && unchecked(nowMs - lastCooldownLogAt) >= 250)
            {
                lastCooldownLogAt = nowMs;
                LogDebug("[冷却] 红叉接受距上次触发 " + unchecked(nowMs - lastMarkFireAt) + "ms < 残留保护 " + MARKER_DUP_GUARD_MS + "ms → 忽略（同一次击杀残留，不重复响）");
            }
            accepted = false; suppressed = true; headshot = false;
        }
        if (accepted)
        {
            string why = hudSource != null && hudSource != "准星" ?
                (headshot ? "爆头击杀(" : "普通击杀(") + hudSource + ")" :
                headshot ? (wideHeadshot ? "爆头红叉(长臂)" : "爆头红叉(准星击杀标记)") :
                "红叉(准星击杀标记) ★ 四臂=" + markArmPx[0] + "/" + markArmPx[1] + "/" + markArmPx[2] + "/" + markArmPx[3]
                + " 中心=" + markCenterPx + "（阈值 臂≥" + markArmMin + " 中心≤" + markCenterMax + "）";
            string timingDetail = "本帧抓屏=" + KillMs(captureStarted, captured).ToString("F2") + "ms 结构计算=" + KillMs(captured, scanned).ToString("F2")
                + "ms 红色候选到结构通过=" + (mpCandidateFirst == 0 ? 0 : KillMs(mpCandidateFirst, scanned)).ToString("F2")
                + "ms"
                + " 来源=" + (hudSource ?? "准星") + " 红叉精度=" + precisionScore + " 普通拟合=" + bodyFit.ToString("F3") + " 爆头拟合=" + headFit.ToString("F3")
                + " 轮廓/几何/瞄具=" + profileType + "/" + geometryType + "/" + specialized + " 本次本人行骷髅=" + freshSkull;
            mpCandidateFirst = 0;
            CommitMarkerKill(nowMs, headshot, why, timingDetail, context);
        }
        // 每 3 秒把当前读数写进日志（框没对准准星时，日志里能看出来）
        if (markStateLogAt == 0 || nowMs - markStateLogAt >= 3000)
        {
            markStateLogAt = nowMs;
            Rectangle mr = MarkRect();
            if (markCyclePrev != 0)
            {
                double d = (nowMs - markCyclePrev) / Math.Max(1, markCycleCount);
                markRealMs = markRealMs == 0 ? d : markRealMs * 0.5 + d * 0.5;
            }
            markCyclePrev = nowMs; markCycleCount = 0;
            string gapInfo = mkGapN > 0 ? "  循环间隔=平均" + ((double)mkGapSum / mkGapN).ToString("0.0") + "ms/最大" + mkGapMax + "ms（" + mkGapN + "轮）" : "";
            Log("[标记] 四臂=" + markArmPx[0] + "/" + markArmPx[1] + "/" + markArmPx[2] + "/" + markArmPx[3]
                + " 中心=" + markCenterPx + "  屏幕上" + (now ? "有击杀标记 ★" : "没有标记")
                + "  框=(" + mr.X + "," + mr.Y + ") " + mr.Width + "×" + mr.Height
                + "  节拍=" + markSampleMs + "ms 实际" + markRealMs.ToString("0.0") + "ms（含抓屏 " + lastMergeMs + "ms）"
                + gapInfo + "  启用=" + (enabled ? "是" : "否"));
            mkGapSum = 0; mkGapN = 0; mkGapMax = 0;
        }
    }

    /// <summary>
    /// Shared tail for an already-accepted red-X trigger. Handles cross-channel
    /// pairing, cue selection, audio submission, logging and UI accounting.
    /// Legacy and YOLO callers own their own acceptance/cooldown gates.
    /// </summary>
    bool CommitMarkerKill(int nowMs, bool headshot, string why, string timingDetail, int context)
    {
        cadence.RequestFast();
        bool sameAsFeed = PairSuppressed("mark", nowMs);
        bool played = false;
        string playedFile = killSound;
        bool acceptedHead = headshot;
        if (sameAsFeed) { supMarkCount++; }
        else
        {
            played = true;
            lastMarkFireAt = nowMs; lastKillAtMs = nowMs; lastTrigger = nowMs;
            int pt0 = Environment.TickCount; long submitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                string cueFile; int cueVol; string cueLabel;
                SelectKillCue(acceptedHead, out cueFile, out cueVol, out cueLabel);
                playedFile = cueFile;
                PlaySoundFile(cueFile, cueLabel, cueVol);
                lastPlayText = (acceptedHead ? "爆头音效" : "击杀音效") + " · " + cueVol + "% · " + mpLastAudioRoute;
                if (mpHudShared && UseMarkerNow()) mpHudKillLatch.NoteConfirmedKill(nowMs);
            }
            catch { }
            long submitted = System.Diagnostics.Stopwatch.GetTimestamp();
            Log("[击杀时序] " + timingDetail + " 播放提交=" + KillMs(submitStarted, submitted).ToString("F2") + "ms 路径=" + mpLastAudioRoute + "（均非耳听总延迟）");
            playedAtMs = pt0;
            Log("★★ " + why + "→播放已提交（检测线程直出，不等界面；播放提交调用耗时 " + (Environment.TickCount - pt0) + "ms）");
        }
        try
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate
            {
                if (context == mpGeneration && enabled) OnMarkFire(nowMs, played, why, sameAsFeed, playedFile, acceptedHead);
            });
        }
        catch { }
        return played;
    }

    void SelectKillCue(bool headshot, out string file, out int volume, out string label)
    {
        if (headshot) { file = headshotSound; volume = headshotVol; label = "爆头击杀音效"; }
        else { file = killSound; volume = killVol; label = "击杀音效"; }
    }

    void OnMarkFire(int nowMs, bool played, string why, bool sameAsFeed, string playedFile, bool headshot)
    {
        try
        {
            sigMarkCount++;
            if (sameAsFeed)
            {
                Log("🔗 这次【红叉】与 " + (nowMs - lastFeedFireAt) + "ms 前的【击杀栏】是同一次击杀 → 只算一次，不重复响");
            }
            else if (played)
            {
                killCount++;
                if (headshot) headshotCount++;
                lastReason = why + " @ " + DateTime.Now.ToString("HH:mm:ss");
                int uiLag = playedAtMs != 0 ? (Environment.TickCount - playedAtMs) : 0;
                Log("★★★ 判定击杀 #" + killCount + " [" + why + "] → 播放音效  [用的音效=" + ShowPath(playedFile) + "]"
                    + (headshot ? " [爆头]" : "") + "   （红叉线程直出，不等界面；界面记账比出声晚 " + uiLag + "ms）");
            }
            FlushLog();
        }
        catch (Exception ex) { Log("⚠ 红叉处理失败: " + ex.Message); }
    }

    // ==================== 击杀栏检测 ====================
    unsafe void CountSlots(Bitmap bmp, out double mean)
    {
        for (int i = 0; i < 3; i++)
        {
            slotGoldPx[i] = 0; slotBluePx[i] = 0; slotRedPx[i] = 0;
            for (int b = 0; b < VICTIM_BINS; b++) victimBin[i, b] = 0;
            slotLeftGoldPx[i] = 0; slotGoldMinX[i] = int.MaxValue; slotGoldMaxX[i] = -1;
            slotRightGoldPx[i] = 0; slotLeftRedPx[i] = 0;
            slotRedMaskUp[i] = 0; slotRedMaskDown[i] = 0;
        }
        long sum = 0, px = 0;
        BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            byte* basePtr = (byte*)bd.Scan0;
            int stride = bd.Stride;
            int baseY = rowY[0];
            int zoneW = Math.Min(nameZoneW, bmp.Width);
            for (int y = 0; y < bmp.Height; y += 2)
            {
                int absY = baseY + y;
                int slot = -1;
                for (int s = 0; s < 3; s++)
                    if (s < slotCount && absY >= rowY[s] && absY < rowY[s] + rowH) { slot = s; break; }
                byte* row = basePtr + y * stride;
                bool bright = (y % 8 == 0);
                for (int x = 0; x < bmp.Width; x += 2)
                {
                    byte b = row[x * 3], g = row[x * 3 + 1], r = row[x * 3 + 2];
                    if (bright && (x % 8 == 0)) { sum += r + g + b; px++; }
                    if (slot < 0) continue;
                    // 金色：淡金(红绿接近且都高) + 排除红/粉橙(红-绿>30)
                    bool goldHit = false;
                    if (r >= 165 && g >= 138 && b <= 200 && (r - b) >= 36 && (g - b) >= 24 && (r - g) <= 46 && (g - r) <= 18)
                    {
                        // 精准识别 v1.1：金色必须是“亮字笔画”，不是整片黄/米色墙面或金色物件。
                        // 与上下/左右 4px 之外的局部亮度比较，有亮边才算名字笔画。
                        int lum = (2 * g + r + b) >> 2, edgeContrast = 0;
                        if (y >= 4) { byte* q = basePtr + (y - 4) * stride + x * 3; edgeContrast = Math.Max(edgeContrast, lum - ((2 * q[1] + q[2] + q[0]) >> 2)); }
                        if (y + 4 < bmp.Height) { byte* q = basePtr + (y + 4) * stride + x * 3; edgeContrast = Math.Max(edgeContrast, lum - ((2 * q[1] + q[2] + q[0]) >> 2)); }
                        if (x >= 4) { byte* q = basePtr + y * stride + (x - 4) * 3; edgeContrast = Math.Max(edgeContrast, lum - ((2 * q[1] + q[2] + q[0]) >> 2)); }
                        if (x + 4 < bmp.Width) { byte* q = basePtr + y * stride + (x + 4) * 3; edgeContrast = Math.Max(edgeContrast, lum - ((2 * q[1] + q[2] + q[0]) >> 2)); }
                        goldHit = edgeContrast >= 18;
                    }
                    if (goldHit)
                    {
                        // 亮字笔画过滤后保留的像素按 5/4 折算，维持原 250/45 阈值对应关系（避免金行在阈值边缘迟入）
                        slotGoldPx[slot] += 5;
                        if (x < zoneW) slotLeftGoldPx[slot] += 5;
                        if (x * 100 / Math.Max(1, bmp.Width) >= 45) slotRightGoldPx[slot]++;
                        if (x < slotGoldMinX[slot]) slotGoldMinX[slot] = x;
                        if (x > slotGoldMaxX[slot]) slotGoldMaxX[slot] = x;
                    }
                    else if (b >= 150 && (b - r) >= 55 && (b - g) >= 30) slotBluePx[slot]++;
                    else if (r >= 150 && (r - g) >= 60 && (r - b) >= 60)
                    {
                        slotRedPx[slot]++;
                        if (x * 100 / Math.Max(1, bmp.Width) < 55) slotLeftRedPx[slot]++;
                        int rcol = x * 64 / Math.Max(1, bmp.Width);
                        if (rcol > 63) rcol = 63;
                        if (absY < rowY[slot] + rowH / 2) slotRedMaskUp[slot] |= 1UL << rcol;
                        else slotRedMaskDown[slot] |= 1UL << rcol;
                        int vx = x - (victimX - feedX);
                        if (vx >= 0 && vx < victimW)
                        {
                            int vb = vx * VICTIM_BINS / Math.Max(1, victimW);
                            if (vb >= 0 && vb < VICTIM_BINS) victimBin[slot, vb]++;
                        }
                    }

                }
            }
        }
        finally { bmp.UnlockBits(bd); }
        for (int i = 0; i < 3; i++)
        {
            slotGoldPx[i] *= 4; slotBluePx[i] *= 4; slotRedPx[i] *= 4; slotLeftGoldPx[i] *= 4;
        }
        mean = px > 0 ? (double)sum / px / 3.0 : 0;
    }

    static int Pop64(ulong v)
    {
        v = v - ((v >> 1) & 0x5555555555555555UL);
        v = (v & 0x3333333333333333UL) + ((v >> 2) & 0x3333333333333333UL);
        return (int)((((v + (v >> 4)) & 0x0F0F0F0F0F0F0F0FUL) * 0x0101010101010101UL) >> 56);
    }

    string ToPat(int p) { return ((p & 4) != 0 ? "G" : "-") + ((p & 2) != 0 ? "G" : "-") + ((p & 1) != 0 ? "G" : "-"); }

    void FeedTick(bool useMark)
    {
        int now = Environment.TickCount;
        bool warm = feedFrameCount >= 3;
        int[] ord = { 0, 1, 2 };
        for (int a = 0; a < slotCount; a++)
            for (int b = a + 1; b < slotCount; b++)
                if (rowY[ord[b]] < rowY[ord[a]]) { int t = ord[a]; ord[a] = ord[b]; ord[b] = t; }

        int armFrames = Math.Max(2, armMs / Math.Max(10, sampleMs));
        int goldSlotsNow = 0;
        bool riseArmed = false;
        int riseSlotRaw = -1;
        for (int i = 0; i < slotCount; i++)
        {
            bool occupied = (slotGoldPx[i] + slotBluePx[i] + slotRedPx[i]) >= 100;
            slotOccupied[i] = occupied;
            bool nowGold = slotGold[i];
            if (slotGold[i])
            {
                if (slotGoldPx[i] < goldExit || slotLeftGoldPx[i] < leftGoldExit)
                {
                    if (++slotExitFrames[i] >= EXIT_CONFIRM) { nowGold = false; slotExitFrames[i] = 0; slotEnterFrames[i] = 0; }
                }
                else slotExitFrames[i] = 0;
            }
            else
            {
                if (slotGoldPx[i] >= goldEnter && slotLeftGoldPx[i] >= leftGoldEnter)
                {
                    if (++slotEnterFrames[i] >= enterConfirm) { nowGold = true; slotExitFrames[i] = 0; }
                }
                else slotEnterFrames[i] = 0;
            }
            if (nowGold && !slotGold[i] && slotNonGoldFrames[i] >= armFrames) { riseArmed = true; riseSlotRaw = i; }
            slotGold[i] = nowGold;
            if (slotGold[i]) slotNonGoldFrames[i] = 0; else slotNonGoldFrames[i]++;
            if (slotGold[i]) goldSlotsNow++;
        }
        if (goldSlotsNow > maxGoldSlots) maxGoldSlots = goldSlotsNow;

        // ---- 精准识别 v1.1：击杀栏旧金色 ID 延迟出现 / HUD 淡入 / 行移动防误报 ----
        int occNow = 0;
        for (int oi = 0; oi < slotCount; oi++)
            if ((slotGoldPx[oi] + slotBluePx[oi] + slotRedPx[oi]) >= 100) occNow++;
        if (occNow == 0)
        {
            feedHadContent = false; feedAbsorbUntil = now + 200; feedTopHistCount = 0;
        }
        else if (!feedHadContent)
        {
            // 击杀栏整块从无到有（重生/HUD 淡入/复活后旧播报重新出现）：吸收为基线，不当作新击杀
            feedHadContent = true; feedAbsorbUntil = now + 900; feedTopHistCount = 0;
        }
        if (occNow > 0) lastFeedOccupiedAt = now;
        bool feedVictimNow = false;
        for (int oi = 0; oi < slotCount; oi++)
            if ((slotGoldPx[oi] + slotBluePx[oi] + slotRedPx[oi]) >= 100 && slotRedPx[oi] >= victimMinPx && (slotGoldPx[oi] + slotBluePx[oi]) >= 60) feedVictimNow = true;
        if (feedVictimNow) lastFeedVictimAt = now;
        bool feedAppearBlock = unchecked(now - feedAbsorbUntil) < 0;
        int topSlotIdx = ord[0];
        int topVictimTot = 0;
        for (int b = 0; b < VICTIM_BINS; b++) topVictimTot += victimBin[topSlotIdx, b];
        bool topRowChanged = false;
        for (int h = 0; h < feedTopHistCount; h++)
        {
            int diff = 0;
            for (int b = 0; b < VICTIM_BINS; b++) diff += Math.Abs(victimBin[topSlotIdx, b] - feedTopHist[h, b]);
            if (diff >= Math.Max(8, topVictimTot / 4)) { topRowChanged = true; break; }
        }
        for (int b = 0; b < VICTIM_BINS; b++) feedTopHist[feedTopHistNext, b] = victimBin[topSlotIdx, b];
        feedTopHistNext = (feedTopHistNext + 1) % feedTopHist.GetLength(0);
        if (feedTopHistCount < feedTopHist.GetLength(0)) feedTopHistCount++;

        // 旧的己方金色 ID 行（HUD 重新出现、列表滚动/移动）在 350ms~8s 前见过同样的红色被害者字形 → 不当作新击杀
        bool topRecycled = false;
        ulong topUp = slotRedMaskUp[topSlotIdx], topDown = slotRedMaskDown[topSlotIdx];
        if (occNow > 0 && topSlotIdx >= 0 && topSlotIdx < 3)
        {
            int topBits = Pop64(topUp) + Pop64(topDown);
            if (topBits >= 4)
            {
                for (int k = 0; k < feedSeenCount; k++)
                {
                    int idx = (feedSeenNext - 1 - k + feedSeenAt.Length * 2) % feedSeenAt.Length;
                    int age = unchecked(now - feedSeenAt[idx]);
                    if (age < 350) continue;
                    if (age > 8000) break;
                    int hd = Pop64(topUp ^ feedSeenUp[idx]) + Pop64(topDown ^ feedSeenDown[idx]);
                    if (hd <= Math.Max(2, topBits / 8)) { topRecycled = true; break; }
                }
            }
        }
        // 记录本 tick 各占用行的红色字形列掩码（新行在最近 350ms 内被忽略，不会误当旧行）
        for (int si = 0; si < slotCount; si++)
        {
            if ((slotGoldPx[si] + slotBluePx[si] + slotRedPx[si]) < 100) continue;
            ulong su = slotRedMaskUp[si], sd = slotRedMaskDown[si];
            if (Pop64(su) + Pop64(sd) < 4) continue;
            int di = feedSeenNext;
            feedSeenUp[di] = su; feedSeenDown[di] = sd; feedSeenAt[di] = now;
            feedSeenNext = (feedSeenNext + 1) % feedSeenAt.Length;
            if (feedSeenCount < feedSeenAt.Length) feedSeenCount++;
        }

        int patNow = (slotGold[ord[0]] ? 4 : 0) | (slotGold[ord[1]] ? 2 : 0) | (slotGold[ord[2]] ? 1 : 0);
        bool countUp = goldSlotsNow > goldSlotsPrev;
        bool patternChanged = patNow != patPrev;
        bool rule2 = patternChanged && goldSlotsNow >= goldSlotsPrev && patNow == (((patPrev >> 1) | 4) & 7);
        bool topGold = (patNow & 4) != 0;
        bool topRealGold = slotGoldPx[ord[0]] >= goldExit;
        int topSpan = (slotGoldMaxX[ord[0]] < 0) ? 0 : (slotGoldMaxX[ord[0]] - slotGoldMinX[ord[0]]);
        bool topWide = topSpan >= Math.Min(MIN_GOLD_SPAN, Math.Max(44, nameZoneW)); // 淡金本人 ID 短名约 70~90 基准像素
        bool topRise = riseArmed && (riseSlotRaw == ord[0]);
        int otherGoldMax = 0;
        for (int a2 = 1; a2 < 3; a2++) if (slotGold[ord[a2]] && slotGoldPx[ord[a2]] > otherGoldMax) otherGoldMax = slotGoldPx[ord[a2]];
        bool topBrightForShift = (otherGoldMax <= 0)
            ? (slotGoldPx[ord[0]] >= goldEnter)
            : (slotGoldPx[ord[0]] >= (int)(otherGoldMax * SHIFT_TOP_RATIO));
        bool shiftOk = topRise || topBrightForShift;
        bool signalRaw = warm && riseArmed && topGold && topRealGold && topWide && shiftOk && (countUp || rule2);
        if (signalRaw) lastGoldRowSignalAt = now;
        bool signal = signalRaw && occNow > 0 && !feedAppearBlock && topRowChanged && !topRecycled;
        if (DebugLogEnabled && signalRaw && !signal && unchecked(now - lastFeedGuardLogAt) >= 700)
        {
            lastFeedGuardLogAt = now;
            LogDebug("[精准栏] 金色 ID 行出现但" + (feedAppearBlock ? "HUD 刚恢复（≤900ms 基线吸收）" : topRecycled ? "该行字形近 8s 内已出现过（旧播报移动/延迟显示）" : "顶行内容未变化（旧播报淡入/亮起）") + " → 忽略，不触发音效");
        }

        // 满列换行检测（击杀栏三行全是我时，用右侧被杀者红字变化认新击杀）
        bool fullPrev = (slotCount >= 2 && goldSlotsPrev >= slotCount);
        bool fullNow = (slotCount >= 2 && goldSlotsNow >= slotCount);
        bool shiftFire = false;
        int changedRows = 0;
        if (shiftDetectEnabled && fullPrev && fullNow)
        {
            for (int s3 = 0; s3 < slotCount; s3++)
            {
                int tot3 = 0, dif3 = 0;
                for (int b3 = 0; b3 < VICTIM_BINS; b3++) { tot3 += victimBin[s3, b3]; dif3 += Math.Abs(victimBin[s3, b3] - victimBinPrev[s3, b3]); }
                if (tot3 >= victimMinPx && dif3 > tot3 * victimChangeRatio) changedRows++;
            }
            if (changedRows >= 2 && now >= shiftLockUntil && !feedAppearBlock && topRowChanged && !topRecycled) shiftFire = true;
            if (shiftFire || now >= shiftLockUntil)
                for (int s3 = 0; s3 < 3; s3++) for (int b3 = 0; b3 < VICTIM_BINS; b3++) victimBinPrev[s3, b3] = victimBin[s3, b3];
        }
        else
        {
            for (int s3 = 0; s3 < 3; s3++) for (int b3 = 0; b3 < VICTIM_BINS; b3++) victimBinPrev[s3, b3] = victimBin[s3, b3];
        }

        bool fire = signal || shiftFire;
        bool confirming = false;
        for (int i = 0; i < slotCount; i++)
            if (slotEnterFrames[i] > 0 || slotExitFrames[i] > 0) { confirming = true; break; }
        if (warm && (confirming || riseArmed || signalRaw || signal || fire || patternChanged)) cadence.RequestFast();
        if (fire)
        {
            lastGoldFireAt = now;
            bool fromShift = shiftFire;
            if (fromShift) { shiftLockUntil = now + 450; shiftFireCount++; }
            triggerBySignal++;
            string why = fromShift ? ("满列换行(红字变化) [" + changedRows + "/" + slotCount + "行]")
                : (countUp ? ("金槽+" + (goldSlotsNow - goldSlotsPrev)) : "顶部插入(满列顶掉)");
            string slotInfo = " 金=" + slotGoldPx[0] + "/" + slotGoldPx[1] + "/" + slotGoldPx[2]
                + " 行首金=" + slotLeftGoldPx[0] + "/" + slotLeftGoldPx[1] + "/" + slotLeftGoldPx[2]
                + " 图案=" + ToPat(patPrev) + "→" + ToPat(patNow);
            if (useMark)
            {
                // 规则：两者都用时必须是「红叉 + 可选金色 ID」；只有金色 ID 行出现、没有红叉 → 不响。
                // 防止旧金色 ID 延迟出现 / HUD 淡入 / 列表滚动 / 亮起产生误报或同一次击杀双响。
                if (DebugLogEnabled && unchecked(now - lastDualFeedIgnoreLog) >= 700)
                {
                    lastDualFeedIgnoreLog = now;
                    LogDebug("[规则] 金色 ID 行出现但红叉未确认 → 不触发（两者都用：必须出现红叉才响） [" + why + "]" + slotInfo);
                }
            }
            else
            {
                bool sameAsMark = PairSuppressed("feed", now);
                sigFeedCount++;
                if (sameAsMark)
                {
                    supFeedCount++;
                    Log("🔗 这次【击杀栏】与 " + (now - lastMarkFireAt) + "ms 前的【红叉】是同一次击杀 → 只算一次，不重复响");
                    FlushLog();
                }
                else
                {
                    lastFeedFireAt = now; lastTrigger = now;
                    Trigger(feedBuf, "击杀栏 " + why + " [" + goldSlotsPrev + "→" + goldSlotsNow + "]" + slotInfo, now);
                }
            }
        }
        else if (signal)
        {
            if (DebugLogEnabled && now - lastCoolLog >= 1000)
            {
                lastCoolLog = now;
                LogDebug("冷却中忽略信号（" + (countUp ? ("金槽+" + (goldSlotsNow - goldSlotsPrev)) : "顶部插入") + "）");
            }
        }
        else if (warm && riseArmed && topGold && (countUp || rule2) && (!topRealGold || !topWide || !shiftOk))
        {
            if (DebugLogEnabled && now - lastCoolLog3 >= 1000)
            {
                lastCoolLog3 = now;
                LogDebug("忽略（不是我击杀）：新变金的是" + (riseSlotRaw == ord[0] ? "顶部那一行" : "下面第" + (riseSlotRaw + 1) + "行")
                    + "，而顶部金色=" + slotGoldPx[ord[0]] + "px（跨度=" + topSpan + "px）→ 判定为列表滚动/残影，不响");
            }
        }
        else if (warm && riseArmed && !topGold)
        {
            if (DebugLogEnabled && now - lastCoolLog2 >= 1000)
            {
                lastCoolLog2 = now;
                LogDebug("忽略：顶部（最新行）不是金色，判定为『我旧的那条被顶下去』");
            }
        }
        if (DebugLogEnabled && warm && patternChanged && (now - lastPatLog >= 100))
        {
            lastPatLog = now;
            LogDebug("[跟踪] 图案 " + ToPat(patPrev) + "→" + ToPat(patNow) + " 金=" + slotGoldPx[0] + "/" + slotGoldPx[1] + "/" + slotGoldPx[2]
                + " 行首金=" + slotLeftGoldPx[0] + "/" + slotLeftGoldPx[1] + "/" + slotLeftGoldPx[2]
                + " 进入帧=" + slotEnterFrames[0] + "/" + slotEnterFrames[1] + "/" + slotEnterFrames[2]
                + " 非金帧=" + slotNonGoldFrames[0] + "/" + slotNonGoldFrames[1] + "/" + slotNonGoldFrames[2]
                + " 上升(已武装)=" + (riseArmed ? "是" : "否") + " 顶部金=" + (topGold ? "是" : "否"));
        }
        goldSlotsPrev = goldSlotsNow;
        patPrev = patNow;
    }

    void Trigger(Bitmap feedBmp, string reason, int now)
    {
        if (lastTrigger != 0 && unchecked(now - lastTrigger) >= 0 && unchecked(now - lastTrigger) < triggerCd)
        {
            if (DebugLogEnabled && unchecked(now - lastCooldownLogAt) >= 400)
            {
                lastCooldownLogAt = now;
                LogDebug("[冷却] 击杀栏触发距上次 " + unchecked(now - lastTrigger) + "ms < 触发冷却 " + triggerCd + "ms → 忽略");
            }
            return;
        }
        killCount++;
        lastTrigger = now;
        lastReason = reason + " @ " + DateTime.Now.ToString("HH:mm:ss");
        PlaySoundFile(killSound, "击杀音效", killVol);
        lastPlayText = "击杀音效 · " + killVol + "% · " + mpLastAudioRoute;
        Log("★★★ 判定击杀 #" + killCount + " [" + reason + "] → 播放音效  [用的音效=" + ShowPath(killSound) + "]"
            + "   （判定到出声 " + (Environment.TickCount - now) + "ms）");
    }

    void CancelDualFeedFallback()
    {
        System.Windows.Forms.Timer t = null; Bitmap snap = null;
        lock (dualFeedLock)
        {
            t = dualFeedTimer; dualFeedTimer = null;
            snap = dualFeedSnap; dualFeedSnap = null;
        }
        try { if (t != null) { t.Stop(); t.Dispose(); } } catch { }
        try { if (snap != null) snap.Dispose(); } catch { }
    }

    // 同一次击杀可能连续产生多个金色 ID 行信号（旧己方行下移、新行滑入、亮度变化）：
    // 只保留一个挂起兜底，后续信号合并进同一计时器，不再各自开 Timer / 各自响。
    void ScheduleDualFeedFallback(Bitmap frame, string reason, string detail, int observed)
    {
        if (killMethod != 2) return;
        lock (dualFeedLock)
        {
            lock (bufLock)
            {
                if (dualFeedSnap != null) { try { dualFeedSnap.Dispose(); } catch { } dualFeedSnap = null; }
                if (frame != null) dualFeedSnap = (Bitmap)frame.Clone();
            }
            dualFeedWhy = reason; dualFeedDetail = detail; dualFeedObserved = observed; dualFeedGen = mpGeneration;
            if (dualFeedTimer != null && dualFeedTimer.Enabled) return; // 合并到已挂起的那一次
            int now = Environment.TickCount;
            if (lastFeedFallbackAt != 0 && unchecked(now - lastFeedFallbackAt) >= 0 && unchecked(now - lastFeedFallbackAt) < Math.Max(120, dualCooldownMs)) return;
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 110;
            t.Tick += delegate { DualFeedFallbackTick(t); };
            dualFeedTimer = t;
            try { t.Start(); } catch { dualFeedTimer = null; }
        }
    }

    void DualFeedFallbackTick(System.Windows.Forms.Timer t)
    {
        Bitmap snapshot = null; string reason = "", detail = ""; int observedAt = 0, gen = -1;
        lock (dualFeedLock)
        {
            try { t.Stop(); } catch { }
            try { t.Dispose(); } catch { }
            if (ReferenceEquals(dualFeedTimer, t)) dualFeedTimer = null;
            snapshot = dualFeedSnap; dualFeedSnap = null;
            reason = dualFeedWhy; detail = dualFeedDetail; observedAt = dualFeedObserved; gen = dualFeedGen;
        }
        try
        {
            int now = Environment.TickCount;
            if (gen != mpGeneration || !enabled || killMethod != 2 || !MultiplayerAllowed() || unchecked(now - observedAt) > 500) return;
            // 红叉已经为同一次击杀响过：只抑制兜底，不消耗配对令牌（多次金色行信号不会把令牌耗光后再漏响一次）
            if (lastMarkFireAt != 0 && unchecked(now - lastMarkFireAt) >= 0 && unchecked(now - lastMarkFireAt) <= dualPairMs) { supFeedCount++; return; }
            // 当前兜底刚响过：同一波金色 ID 行过渡的残余信号不再补第二声
            if (lastFeedFallbackAt != 0 && unchecked(now - lastFeedFallbackAt) >= 0 && unchecked(now - lastFeedFallbackAt) < Math.Max(120, dualCooldownMs)) { supFeedCount++; return; }
            if (PairSuppressed("feed", now)) { supFeedCount++; return; }
            lastFeedFireAt = lastTrigger = now; lastFeedFallbackAt = now;
            Trigger(snapshot, "击杀栏兜底 " + reason + detail, now);
        }
        finally { if (snapshot != null) try { snapshot.Dispose(); } catch { } }
    }

    bool PairSuppressed(string source, int time)
    {
        if (killMethod != 2 || dualPairMs <= 0) return false;
        lock (pairStateLock)
        {
            List<int> mine = source == "mark" ? markWait : feedWait, other = source == "mark" ? feedWait : markWait;
            mine.RemoveAll(delegate(int t) { return unchecked(time - t) > dualPairMs; });
            other.RemoveAll(delegate(int t) { return unchecked(time - t) > dualPairMs; });
            if (other.Count > 0) { other.RemoveAt(0); pairCount++; return true; }
            mine.Add(time); if (mine.Count > 32) mine.RemoveAt(0); return false;
        }
    }

    string PairStateText()
    {
        return "红叉信号=" + sigMarkCount + " 次（响 " + (sigMarkCount - supMarkCount) + "）  击杀栏信号=" + sigFeedCount
            + " 次（响 " + (sigFeedCount - supFeedCount) + "）  同一次击杀压掉 " + (supMarkCount + supFeedCount)
            + " 次  →  共判定击杀 " + killCount + " 次";
    }

    // ==================== 主循环（界面线程） ====================
    void OnTick(object sender, EventArgs e)
    {
        // 打开动画期间暂停界面线程的检测/状态刷新，把帧预算全部留给动画（检测线程与音频不受影响）
        if (launchOverlay != null)
        {
            if (testMode && (DateTime.Now - started).TotalSeconds > testModeSeconds)
            {
                Log("测试结束 击杀=" + killCount + " 爆头=" + headshotCount);
                FlushLog();
                Quit();
            }
            return;
        }
        if (libraryMonitorPendingFp != null) ApplyLibraryMonitorChange();
        if (wpfSfxCheckAt != 0 && Environment.TickCount >= wpfSfxCheckAt)
        {
            wpfSfxCheckAt = 0;
            try
            {
                double posMs = (wpfSfx != null) ? wpfSfx.Position.TotalMilliseconds : -1;
                if (posMs > 50)
                    Log("✔ 音效确在播放：" + (wpfSfxCheckLabel.Length > 0 ? wpfSfxCheckLabel : "MP3音效") + "  位置=" + posMs.ToString("0") + "ms  有音频=" + wpfSfx.HasAudio);
                else
                {
                    Log("⚠ 音效(WPF)好像没响（位置=" + posMs.ToString("0") + "ms）→ 自动改用 MCI 兜底再播一次");
                    PlayWithMci(wpfSfxLastFile, wpfSfxCheckLabel);
                }
                FlushLog();
            }
            catch { }
        }
        if (testMode && (DateTime.Now - started).TotalSeconds > testModeSeconds)
        {
            Log("测试结束 击杀=" + killCount + " 爆头=" + headshotCount);
            FlushLog();
            Quit();
            return;
        }
        if (!enabled) { UpdateStatusUi(false); StatusTick(); return; }
        if (!MultiplayerAllowed()) { UpdateStatusUi(false); return; }
        frameCount++;
        if (frameCount % 50 == 0) CleanupMci();
        UpdateStatusUi(false);
        StatusTick();
    }

    void StatusTick()
    {
        if ((DateTime.Now - lastLogFlush).TotalSeconds < 5) return;
        DetectionUiState ui = ReadUiState();
        if (UseMarkerNow() && UseFeedNow()) Log("双通道统计：" + PairStateText());
        if (UseFeedNow())
            Log("状态 槽位=" + slotDesc + " 金槽数=" + ui.GoldSlotsPrev + "(峰值" + ui.MaxGoldSlots + ") A=" + ui.TriggerBySignal
                + " 击杀=" + killCount + " 爆头=" + headshotCount + " 耗时=" + ui.LastAvgMs + "ms（抓屏 " + ui.LastCapMs + " + 扫描 " + ui.LastFeedMs + "）");
        else if (yoloMarkerMode == 0)
        {
            Rectangle mr = MarkRect();
            Log("[标记] 四臂=" + ui.Arm0 + "/" + ui.Arm1 + "/" + ui.Arm2 + "/" + ui.Arm3
                + " 中心=" + ui.MarkCenterPx + "  屏幕上" + (ui.MarkShownFlag ? "有击杀标记 ★" : "没有标记")
                + "  框=(" + mr.X + "," + mr.Y + ") " + mr.Width + "×" + mr.Height
                + "  击杀=" + killCount + " 爆头=" + headshotCount + " 耗时=" + ui.LastAvgMs + "ms");
        }
        FlushLog();
    }

    void UpdateStatusUi(bool force)
    {
        int now = Environment.TickCount;
        if (!force && unchecked(now - lastUiPaint) < 200) return;
        lastUiPaint = now;
        try
        {
            if (lblTopStatus == null) return;
            DetectionUiState ui = ReadUiState();
            string[] names = new string[3];
            for (int i = 0; i < 3; i++)
            {
                if (i >= slotCount || !ui.Occupied(i)) names[i] = "空";
                else if (ui.GoldPx(i) >= ui.BluePx(i) && ui.GoldPx(i) >= ui.RedPx(i)) names[i] = "金(我)";
                else if (ui.BluePx(i) >= ui.RedPx(i)) names[i] = "蓝(队友)";
                else names[i] = "红(敌人)";
            }
            slotDesc = "槽1(最新)=" + names[0] + " 槽2=" + names[1] + " 槽3=" + names[2];

            UpdateTopStatus();
            string big = enabled ? "● 检测运行中" : "● 检测已停止";
            if (lblBigState.Text != big) lblBigState.Text = big;
            lblBigState.ForeColor = enabled ? Mh.Green : Mh.Faint;
            SetRowValue(rowStatKill, "击杀 " + killCount + " 次 · 爆头 " + headshotCount + " 次");
            SetRowValue(rowStatEvent, lastReason);



            if (overlay != null && overlay.Visible)
            {
                overlay.SetStatus(enabled, killCount, headshotCount, ui.LastAvgMs);
            }
            if (calBoxesShown) UpdateBoxes();
        }
        catch { }
    }

    // ==================== 检测框 / 校准微调 ====================
    void UpdateBoxes()
    {
        if (!calBoxesShown) return;
        int now = Environment.TickCount;
        if (calOverlayAt != 0 && unchecked(now - calOverlayAt) < 150) return;
        calOverlayAt = now;
        HashSet<string> used = new HashSet<string>();
        Rectangle bounds = CalBounds();
        bool yoloMode = yoloCfg != null && yoloCfg.IsYolo && yoloMarkerMode != 0;
        DetectionUiState ui = ReadUiState();
        if (yoloMode)
        {
            Rectangle roi = YoloRoiRect();
            if (bounds.Contains(roi)) AddBox("yolo_roi", "YOLO 检测区域", roi, Color.FromArgb(0, 220, 255), ui.MarkShownFlag, used);
            foreach (KeyValuePair<string, RegionBoxForm> p in calBoxes) if (!used.Contains(p.Key)) p.Value.Hide();
            return;
        }
        Rectangle mr = MarkRect();
        if (bounds.Contains(mr)) AddBox("mark", "准星标记框", mr, Color.FromArgb(0, 220, 255), ui.MarkShownFlag, used);
        for (int i = 0; i < slotCount; i++)
        {
            Rectangle fr = CalFeedRect(i);
            if (bounds.Contains(fr)) AddBox("feed" + i, "击杀栏 第" + (i + 1) + "行", fr, Color.FromArgb(255, 230, 0), ui.Gold(i), used);
        }
        foreach (KeyValuePair<string, RegionBoxForm> p in calBoxes) if (!used.Contains(p.Key)) p.Value.Hide();
    }

    void AddBox(string key, string title, Rectangle rect, Color color, bool hit, HashSet<string> used)
    {
        used.Add(key);
        RegionBoxForm b;
        if (!calBoxes.TryGetValue(key, out b)) { b = new RegionBoxForm(color); calBoxes.Add(key, b); }
        b.title = title;
        b.SetRoi(rect.X, rect.Y, rect.Width, rect.Height, hit);
        if (!b.Visible) b.Show();
        b.Pump();
    }

    void SetBoxes(bool show)
    {
        calBoxesShown = show;
        if (!show)
        {
            foreach (RegionBoxForm b in calBoxes.Values) { try { b.Hide(); } catch { } }
        }
        else
        {
            TryBindGameForDisplay();
            calOverlayAt = 0;
            UpdateBoxes();
            Log("显示检测框（点击穿透）" + BoxPosText());
            FlushLog();
        }
        UpdateBoxChecks();
    }

    void UpdateBoxChecks()
    {
        if (rowSwitchBoxes != null) { uiSyncing = true; rowSwitchBoxes.SetChecked(calBoxesShown, false); uiSyncing = false; }
    }

    void ToggleBox() { SetBoxes(!calBoxesShown); }

    string BoxPosText() { return calBoxesShown ? " ｜ 显示框与实际扫描区域一致" : " ｜ 检测框已隐藏"; }

    void ToggleNudgeTarget()
    {
        nudgeMarkTarget = !nudgeMarkTarget;
        if (rowNudgeMark != null) { uiSyncing = true; rowNudgeMark.SetChecked(nudgeMarkTarget, false); uiSyncing = false; }
        Log(nudgeMarkTarget ? "🎯 方向键微调目标 → 准星标记框" : "🎯 方向键微调目标 → 击杀栏框");
        WriteConfig();
        ShowToast(nudgeMarkTarget ? "方向键现在调：准星标记框" : "方向键现在调：击杀栏框", Mh.GPointer);
        FlushLog();
    }

    void NudgeCalib(int dy, int dx, int dh, int dpitch, string from)
    {
        int nn = Environment.TickCount;
        if (unchecked(nn - lastNudge) < 120)
        {
            if (unchecked(nn - lastNudgeLog) >= 1000) { lastNudgeLog = nn; Log("🎯 微调键收到了（来源：" + from + "），但距上一次不足 120ms → 本次忽略"); }
            return;
        }
        lastNudge = nn;
        if (nudgeMarkTarget)
        {
            markOffX = Math.Max(-1000, Math.Min(1000, markOffX + dx));
            markOffY = Math.Max(-1000, Math.Min(1000, markOffY + dy));
            markH = Math.Max(60, Math.Min(600, markH + dh));
            markW = Math.Max(60, Math.Min(600, markW + dpitch));
            SyncAdvancedToUi();
            WriteConfig();
            Log("🎯 准星标记框 → 偏移(" + markOffX + "," + markOffY + ") " + markW + "×" + markH + "（来源：" + from + "）");
        }
        else
        {
            for (int i = 0; i < 3; i++) rowY[i] = Math.Max(0, rowY[i] + dy);
            rowY[1] = Math.Max(0, rowY[1] + dpitch); rowY[2] = Math.Max(0, rowY[2] + dpitch * 2);
            feedX = Math.Max(0, feedX + dx);
            rowH = Math.Max(10, Math.Min(200, rowH + dh));
            SyncAdvancedToUi();
            WriteConfig();
            Log("🎯 击杀栏框 → 行1Y=" + rowY[0] + " 行2Y=" + rowY[1] + " 行3Y=" + rowY[2]
                + " 左区X=" + feedX + " 宽=" + feedW + " 行高=" + rowH + "（来源：" + from + "）" + BoxPosText());
        }
        if (calBoxesShown) { calOverlayAt = 0; UpdateBoxes(); }
        FlushLog();
    }

    // ==================== 全局热键 / 轮询 ====================
    bool RegHot(int id, uint mod, Keys k, string name)
    {
        bool ok = false;
        try { ok = RegisterHotKey(Handle, id, mod, (uint)k); } catch { }
        if (!ok) hotkeyFail += name + "  ";
        return ok;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        hotkeyFail = "";
        RegHot(1, MOD_CONTROL | MOD_ALT, Keys.Q, "Ctrl+Alt+Q(开始/停止)");
        RegHot(2, MOD_CONTROL | MOD_ALT, Keys.W, "Ctrl+Alt+W(显隐检测框)");
        RegHot(3, MOD_CONTROL | MOD_ALT, Keys.Up, "Ctrl+Alt+↑(上移)");
        RegHot(4, MOD_CONTROL | MOD_ALT, Keys.Down, "Ctrl+Alt+↓(下移)");
        RegHot(5, MOD_CONTROL | MOD_ALT, Keys.Left, "Ctrl+Alt+←(左移)");
        RegHot(6, MOD_CONTROL | MOD_ALT, Keys.Right, "Ctrl+Alt+→(右移)");
        RegHot(7, MOD_CONTROL | MOD_ALT | MOD_SHIFT, Keys.Up, "Ctrl+Alt+Shift+↑(行高+)");
        RegHot(8, MOD_CONTROL | MOD_ALT | MOD_SHIFT, Keys.Down, "Ctrl+Alt+Shift+↓(行高-)");
        RegHot(9, MOD_CONTROL | MOD_ALT, Keys.OemCloseBrackets, "Ctrl+Alt+](行距+)");
        RegHot(10, MOD_CONTROL | MOD_ALT, Keys.OemOpenBrackets, "Ctrl+Alt+[(行距-)");
        RegHot(11, MOD_CONTROL | MOD_ALT, Keys.I, "Ctrl+Alt+I(切换微调目标)");
        RegHot(24, MOD_CONTROL | MOD_ALT, Keys.NumPad8, "Ctrl+Alt+小键盘8(上移)");
        RegHot(25, MOD_CONTROL | MOD_ALT, Keys.NumPad2, "Ctrl+Alt+小键盘2(下移)");
        RegHot(26, MOD_CONTROL | MOD_ALT, Keys.NumPad4, "Ctrl+Alt+小键盘4(左移)");
        RegHot(27, MOD_CONTROL | MOD_ALT, Keys.NumPad6, "Ctrl+Alt+小键盘6(右移)");
        RegHot(28, MOD_CONTROL | MOD_ALT, Keys.NumPad9, "Ctrl+Alt+小键盘9(高+)");
        RegHot(29, MOD_CONTROL | MOD_ALT, Keys.NumPad3, "Ctrl+Alt+小键盘3(高-)");
        RegHot(30, MOD_CONTROL | MOD_ALT, Keys.NumPad7, "Ctrl+Alt+小键盘7(行距-)");
        RegHot(31, MOD_CONTROL | MOD_ALT, Keys.NumPad1, "Ctrl+Alt+小键盘1(行距+)");
        if (hotkeyFail.Length > 0)
        {
            Log("⚠ 以下快捷键被其他程序占用，没能注册成功: " + hotkeyFail);
            Log("   （显卡驱动常占用 Ctrl+Alt+方向键。仍可用界面按钮 / 托盘菜单 / Ctrl+Alt+W 操作）");
            FlushLog();
        }
        else Log("快捷键注册成功（Ctrl+Alt+Q/W/方向键/I）");
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        foreach (int id in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 24, 25, 26, 27, 28, 29, 30, 31 })
        { try { UnregisterHotKey(Handle, id); } catch { } }
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Program.WM_SHOWME) { ShowMain(); return; }
        if (m.Msg == WM_HOTKEY)
        {
            int id = m.WParam.ToInt32();
            if (id == 1) { DoHotkeyAction("toggle", "系统热键"); return; }
            if (id == 2) { DoHotkeyAction("box", "系统热键"); return; }
            if (id == 3 || id == 24) { DoHotkeyAction("nudge_up", "系统热键"); return; }
            if (id == 4 || id == 25) { DoHotkeyAction("nudge_down", "系统热键"); return; }
            if (id == 5 || id == 26) { DoHotkeyAction("nudge_left", "系统热键"); return; }
            if (id == 6 || id == 27) { DoHotkeyAction("nudge_right", "系统热键"); return; }
            if (id == 7 || id == 28) { DoHotkeyAction("nudge_h+", "系统热键"); return; }
            if (id == 8 || id == 29) { DoHotkeyAction("nudge_h-", "系统热键"); return; }
            if (id == 9 || id == 31) { DoHotkeyAction("nudge_w+", "系统热键"); return; }
            if (id == 10 || id == 30) { DoHotkeyAction("nudge_w-", "系统热键"); return; }
            if (id == 11) { DoHotkeyAction("nudgetarget", "系统热键"); return; }
        }
        base.WndProc(ref m);
    }

    void DoHotkeyAction(string act, string from)
    {
        try
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke((MethodInvoker)delegate { RunHotkeyAction(act, from); });
        }
        catch { }
    }

    void RunHotkeyAction(string act, string from)
    {
        switch (act)
        {
            case "toggle": ToggleEnabled(); break;
            case "box": ToggleBox(); break;
            case "nudge_up": NudgeCalib(-2, 0, 0, 0, from); break;
            case "nudge_down": NudgeCalib(2, 0, 0, 0, from); break;
            case "nudge_left": NudgeCalib(0, -8, 0, 0, from); break;
            case "nudge_right": NudgeCalib(0, 8, 0, 0, from); break;
            case "nudge_h+": NudgeCalib(0, 0, 2, 0, from); break;
            case "nudge_h-": NudgeCalib(0, 0, -2, 0, from); break;
            case "nudge_w+": NudgeCalib(0, 0, 0, 2, from); break;
            case "nudge_w-": NudgeCalib(0, 0, 0, -2, from); break;
            case "nudgetarget": ToggleNudgeTarget(); break;
        }
    }

    void StartNudgePoll()
    {
        try
        {
            Thread th = new Thread(delegate()
            {
                // 方向键 / 小键盘 / [ ] / I / W / Q（配合 Ctrl+Alt；游戏吞掉系统热键时靠这条通道）
                int[] keys = { 0x26, 0x28, 0x25, 0x27, 0x68, 0x62, 0x64, 0x66, 0x69, 0x63, 0x67, 0x61, 0xDB, 0xDD, 0x49, 0x57, 0x51 };
                bool[] was = new bool[keys.Length];
                while (true)
                {
                    try
                    {
                        bool ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0;
                        bool alt = (GetAsyncKeyState(0x12) & 0x8000) != 0;
                        bool shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
                        for (int i = 0; i < keys.Length; i++)
                        {
                            bool now = (GetAsyncKeyState(keys[i]) & 0x8000) != 0;
                            bool edge = now && !was[i];
                            was[i] = now;
                            if (!ctrl || !alt || !edge) continue;
                            int vk = keys[i];
                            string act = null;
                            if (vk == 0x26 || vk == 0x68) act = shift ? "nudge_h+" : "nudge_up";
                            else if (vk == 0x28 || vk == 0x62) act = shift ? "nudge_h-" : "nudge_down";
                            else if (vk == 0x25 || vk == 0x64) act = "nudge_left";
                            else if (vk == 0x27 || vk == 0x66) act = "nudge_right";
                            else if (vk == 0x69) act = "nudge_h+";
                            else if (vk == 0x63) act = "nudge_h-";
                            else if (vk == 0x67 || vk == 0xDB) act = "nudge_w-";
                            else if (vk == 0x61 || vk == 0xDD) act = "nudge_w+";
                            else if (vk == 0x49) act = "nudgetarget";
                            else if (vk == 0x57) act = "box";
                            else if (vk == 0x51) act = "toggle";
                            if (act != null) DoHotkeyAction(act, "按键轮询");
                        }
                    }
                    catch { }
                    Thread.Sleep(15);
                }
            });
            th.IsBackground = true; th.Name = "微调键轮询"; th.Start();
        }
        catch (Exception ex) { Log("⚠ 微调键轮询启动失败: " + ex.Message); }
    }

    // ==================== 外部改 config.ini 自动重载 ====================
    void StartCfgWatch()
    {
        try
        {
            try { if (File.Exists(cfgPath)) { cfgWriteTime = File.GetLastWriteTimeUtc(cfgPath); cfgWriteLen = new FileInfo(cfgPath).Length; } } catch { }
            cfgWatch = new System.Windows.Forms.Timer();
            cfgWatch.Interval = 700;
            cfgWatch.Tick += delegate { CheckCfgExternalChange(); };
            cfgWatch.Start();
        }
        catch { }
    }

    void CheckCfgExternalChange()
    {
        if (cfgReloading || !File.Exists(cfgPath)) return;
        try
        {
            DateTime stamp = File.GetLastWriteTimeUtc(cfgPath); long length = new FileInfo(cfgPath).Length;
            if (stamp == cfgWriteTime && length == cfgWriteLen) { cfgPendingStamp = ""; return; }
            string pending = stamp.Ticks + ":" + length;
            if (cfgPendingStamp != pending) { cfgPendingStamp = pending; return; }
            string[] content = File.ReadAllLines(cfgPath, Encoding.UTF8);
            if (File.GetLastWriteTimeUtc(cfgPath) != stamp || new FileInfo(cfgPath).Length != length) return;
            if (content.Length < 2 || !Array.Exists(content, delegate(string line) { return line.Contains("="); })) throw new InvalidDataException("配置尚未完整写入");
            cfgReloading = true; cfgInputLines = content;
            CancelEventAudio();
            LoadConfig();
            cfgInputLines = null;
            if (capture != null && !string.Equals(capture.RequestedMode, captureBackendMode, StringComparison.OrdinalIgnoreCase))
                Log("抓屏后端配置已改为 " + captureBackendMode + "（当前运行仍为 " + capture.RequestedMode + "），重启程序后生效");
            ResetDetectionState();
            ConfigureYoloRuntime();
            MaybeWarmSounds();
            ApplyConfigToUi();
            if (schemes.Count > 0) { SyncActiveSchemeFromFields(); WriteSchemes(); RebuildSchemeList(); }
            cfgWriteTime = stamp; cfgWriteLen = length; cfgPendingStamp = "";
            Log("配置已重新载入（读取不回写）");
            FlushLog();
        }
        catch (Exception ex) { Log("配置重载未完成，保留已有设置：" + ex.Message); }
        finally { cfgInputLines = null; cfgReloading = false; }
    }
}

// ============================================================================
// 音频引擎（WASAPI 常驻低延迟 + WinMM 预载缓存）
// ============================================================================


// ============================================================================
// 波形静音裁剪（两套播放链路共用）：1ms RMS 包络、自适应噪声底、连续起音判定、
// 4ms 预卷 + 2ms 余弦淡入、40ms 尾留 + 4ms 淡出；支持 PCM 8/16/24/32 与 32-bit float WAV
// ============================================================================
internal sealed class WavFormat
{
    public int FormatKind; // 1=PCM, 3=IEEE float
    public int Channels, Rate, Bits, BlockAlign, DataOffset, DataLength;
    public byte[] FmtPayload;
}

internal static class WavCodec
{
    public static bool TryParse(byte[] data, out WavFormat fmt)
    {
        fmt = null;
        if (data == null || data.Length < 44) return false;
        if (Encoding.ASCII.GetString(data, 0, 4) != "RIFF" || Encoding.ASCII.GetString(data, 8, 4) != "WAVE") return false;
        int p = 12;
        byte[] fmtPayload = null; int dataOff = -1, dataLen = 0;
        while (p + 8 <= data.Length)
        {
            string id = Encoding.ASCII.GetString(data, p, 4);
            int size = BitConverter.ToInt32(data, p + 4);
            if (size < 0) return false;
            int payload = p + 8;
            if (id == "data")
            {
                dataOff = payload;
                dataLen = Math.Min(size, data.Length - payload);
                long next = (long)payload + size + (size & 1);
                if (next > int.MaxValue) break;
                p = (int)next;
                continue;
            }
            if ((long)payload + size > data.Length)
            {
                if (id == "fmt ") return false;
                break;
            }
            if (id == "fmt ")
            {
                fmtPayload = new byte[size];
                Array.Copy(data, payload, fmtPayload, 0, size);
            }
            long next2 = (long)payload + size + (size & 1);
            if (next2 > int.MaxValue) break;
            p = (int)next2;
        }
        if (fmtPayload == null || fmtPayload.Length < 16 || dataOff < 0 || dataLen <= 0) return false;
        int tag = BitConverter.ToUInt16(fmtPayload, 0);
        int ch = BitConverter.ToUInt16(fmtPayload, 2);
        int rate = BitConverter.ToInt32(fmtPayload, 4);
        int align = BitConverter.ToUInt16(fmtPayload, 12);
        int bits = BitConverter.ToUInt16(fmtPayload, 14);
        int kind = tag;
        if (tag == 0xFFFE)
        {
            if (fmtPayload.Length < 40) return false;
            kind = BitConverter.ToUInt16(fmtPayload, 24);
        }
        if (kind != 1 && kind != 3) return false;
        if (ch < 1 || ch > 8 || rate < 8000 || rate > 384000) return false;
        if (kind == 1) { if (bits != 8 && bits != 16 && bits != 24 && bits != 32) return false; }
        else { if (bits != 32) return false; }
        if (align != ch * (bits / 8)) return false;
        dataLen -= dataLen % align;
        if (dataLen <= 0) return false;
        fmt = new WavFormat { FormatKind = kind, Channels = ch, Rate = rate, Bits = bits, BlockAlign = align, DataOffset = dataOff, DataLength = dataLen, FmtPayload = fmtPayload };
        return true;
    }

    static float ReadSample(byte[] data, int p, int bits, int kind)
    {
        if (kind == 3) return BitConverter.ToSingle(data, p);
        if (bits == 8) return (data[p] - 128) / 128f;
        if (bits == 16) return (short)(data[p] | data[p + 1] << 8) / 32768f;
        if (bits == 24) { int v = data[p] | data[p + 1] << 8 | data[p + 2] << 16; return (v << 8 >> 8) / 8388608f; }
        return BitConverter.ToInt32(data, p) / 2147483648f;
    }

    public static float[] Decode(byte[] data, WavFormat f)
    {
        if (f == null || data == null) return null;
        int frames = f.DataLength / f.BlockAlign;
        long total = (long)frames * f.Channels;
        if (total <= 0 || total > 48000L * 120 * 8) return null;
        float[] res = new float[(int)total];
        int bytes = f.Bits / 8;
        int p = f.DataOffset;
        int idx = 0;
        for (int fr = 0; fr < frames; fr++)
        {
            for (int c = 0; c < f.Channels; c++) res[idx++] = ReadSample(data, p + c * bytes, f.Bits, f.FormatKind);
            p += f.BlockAlign;
        }
        return res;
    }

    public static byte[] Encode(float[] samples, WavFormat f, int volume, out int peak)
    {
        peak = 0;
        int frames = samples.Length / f.Channels;
        int bytes = f.Bits / 8;
        int pcmLen = frames * f.Channels * bytes;
        byte[] pcm = new byte[pcmLen];
        float gain = Math.Max(0, Math.Min(100, volume)) / 100f;
        int w = 0, peakAcc = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            float v = samples[i] * gain;
            if (float.IsNaN(v) || float.IsInfinity(v)) v = 0f;
            if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
            if (f.FormatKind == 3)
            {
                byte[] b = BitConverter.GetBytes(v);
                pcm[w++] = b[0]; pcm[w++] = b[1]; pcm[w++] = b[2]; pcm[w++] = b[3];
                int pk = (int)(Math.Abs(v) * 32767f); if (pk > peakAcc) peakAcc = pk;
            }
            else if (f.Bits == 8)
            {
                int u = (int)Math.Round(v * 127f + 128f);
                if (u < 0) u = 0; else if (u > 255) u = 255;
                pcm[w++] = (byte)u;
                int pk = Math.Abs(u - 128) * 256; if (pk > peakAcc) peakAcc = pk;
            }
            else if (f.Bits == 16)
            {
                int s = (int)Math.Round(v * 32767f);
                if (s < -32768) s = -32768; else if (s > 32767) s = 32767;
                pcm[w++] = (byte)s; pcm[w++] = (byte)(s >> 8);
                int pk = Math.Abs(s); if (pk > peakAcc) peakAcc = pk;
            }
            else if (f.Bits == 24)
            {
                int s = (int)Math.Round(v * 8388607f);
                if (s < -8388608) s = -8388608; else if (s > 8388607) s = 8388607;
                pcm[w++] = (byte)s; pcm[w++] = (byte)(s >> 8); pcm[w++] = (byte)(s >> 16);
                int pk = Math.Abs(s) >> 8; if (pk > peakAcc) peakAcc = pk;
            }
            else
            {
                long s = (long)Math.Round((double)v * 2147483647.0);
                if (s < int.MinValue) s = int.MinValue; else if (s > int.MaxValue) s = int.MaxValue;
                int si = (int)s;
                pcm[w++] = (byte)si; pcm[w++] = (byte)(si >> 8); pcm[w++] = (byte)(si >> 16); pcm[w++] = (byte)(si >> 24);
                int pk = (int)(Math.Abs((long)si) >> 16); if (pk > peakAcc) peakAcc = pk;
            }
        }
        peak = peakAcc;
        byte[] fmtPayload = f.FmtPayload;
        int fmtLen = fmtPayload.Length;
        int padFmt = fmtLen & 1, padData = pcmLen & 1;
        int totalLen = 12 + 8 + fmtLen + padFmt + 8 + pcmLen + padData;
        byte[] outData = new byte[totalLen];
        int q = 0;
        WriteAscii(outData, ref q, "RIFF"); WriteInt(outData, ref q, totalLen - 8);
        WriteAscii(outData, ref q, "WAVE");
        WriteAscii(outData, ref q, "fmt "); WriteInt(outData, ref q, fmtLen);
        Array.Copy(fmtPayload, 0, outData, q, fmtLen); q += fmtLen + padFmt;
        WriteAscii(outData, ref q, "data"); WriteInt(outData, ref q, pcmLen);
        Array.Copy(pcm, 0, outData, q, pcmLen);
        return outData;
    }
    static void WriteAscii(byte[] b, ref int p, string s) { for (int i = 0; i < s.Length; i++) b[p++] = (byte)s[i]; }
    static void WriteInt(byte[] b, ref int p, int v) { b[p++] = (byte)v; b[p++] = (byte)(v >> 8); b[p++] = (byte)(v >> 16); b[p++] = (byte)(v >> 24); }
}

internal static class SilenceTrimmer
{
    public const int PreRollMs = 4, FadeInMs = 2, PostRollMs = 40, FadeOutMs = 4;
    const float AbsFloor = 0.0012f;

    public static float[] Trim(float[] samples, int channels, int rate, out int leadMs, out int tailMs, out int origMs, out int trimmedMs)
    {
        leadMs = 0; tailMs = 0; trimmedMs = 0; origMs = 0;
        if (samples == null || channels < 1 || rate < 1) return samples;
        int frames = samples.Length / channels;
        origMs = (int)Math.Round(frames * 1000.0 / rate);
        trimmedMs = origMs;
        if (frames < Math.Max(16, rate * 20 / 1000)) return samples;
        float peak = 0f;
        for (int i = 0; i < frames * channels; i++) { float a = samples[i]; if (a < 0) a = -a; if (a > peak) peak = a; }
        if (peak < 0.0006f || float.IsNaN(peak)) return samples; // 近似全静音：不裁
        int win = Math.Max(1, rate / 1000);
        int wCount = (frames + win - 1) / win;
        float[] env = new float[wCount];
        for (int w = 0; w < wCount; w++)
        {
            int f0 = w * win, f1 = Math.Min(frames, f0 + win);
            double sum = 0;
            for (int f = f0; f < f1; f++)
                for (int c = 0; c < channels; c++) { float v = samples[f * channels + c]; sum += v * v; }
            env[w] = (float)Math.Sqrt(sum / Math.Max(1, (f1 - f0) * channels));
        }
        float[] sorted = (float[])env.Clone();
        Array.Sort(sorted);
        float noise = sorted[Math.Min(sorted.Length - 1, sorted.Length * 15 / 100)];
        float headThr = Math.Max(AbsFloor * 0.5f, Math.Min(peak * 0.06f, Math.Max(peak * 0.012f, noise * 2.8f)));
        float tailThr = Math.Max(AbsFloor * 0.25f, Math.Min(peak * 0.035f, Math.Max(peak * 0.004f, noise * 1.8f)));
        const int hold = 2; // 连续 2ms 超阈值才算真正起音/尾音，过滤单点脉冲
        int startWin = -1;
        for (int w = 0; w < wCount; w++)
        {
            if (env[w] < headThr) continue;
            bool ok = true;
            for (int k = 1; k < hold; k++) if (w + k >= wCount || env[w + k] < headThr) { ok = false; break; }
            if (ok) { startWin = w; break; }
        }
        if (startWin < 0) return samples;
        int endWin = -1;
        for (int w = wCount - 1; w >= startWin; w--)
        {
            if (env[w] < tailThr) continue;
            bool ok = true;
            for (int k = 1; k < hold; k++) if (w - k < startWin || env[w - k] < tailThr) { ok = false; break; }
            if (ok) { endWin = w; break; }
        }
        if (endWin < startWin) endWin = startWin;
        int preRoll = rate * PreRollMs / 1000;
        int postRoll = rate * PostRollMs / 1000;
        int start = Math.Max(0, startWin * win - preRoll);
        int end = Math.Min(frames, (endWin + 1) * win + postRoll);
        int lMs = (int)Math.Round(start * 1000.0 / rate);
        int tMs = (int)Math.Round((frames - end) * 1000.0 / rate);
        bool doHead = lMs >= 5, doTail = tMs >= 5;
        if (!doHead) { start = 0; lMs = 0; }
        if (!doTail) { end = frames; tMs = 0; }
        int outFrames = end - start;
        if (doHead || doTail)
        {
            if (outFrames < Math.Max(rate * 30 / 1000, frames / 8))
            {
                start = 0; end = frames; lMs = 0; tMs = 0; doHead = false; doTail = false; outFrames = frames;
            }
        }
        leadMs = lMs; tailMs = tMs; trimmedMs = (int)Math.Round(outFrames * 1000.0 / rate);
        if (!doHead && !doTail) return samples;
        float[] result = new float[outFrames * channels];
        Array.Copy(samples, start * channels, result, 0, result.Length);
        int fadeIn = Math.Min(rate * FadeInMs / 1000, outFrames / 2);
        if (doHead && fadeIn > 0)
            for (int f = 0; f < fadeIn; f++)
            {
                float g = (float)(0.5 - 0.5 * Math.Cos(Math.PI * (f + 1.0) / (fadeIn + 1.0)));
                for (int c = 0; c < channels; c++) result[f * channels + c] *= g;
            }
        int fadeOut = Math.Min(rate * FadeOutMs / 1000, outFrames / 2);
        if (doTail && fadeOut > 0)
            for (int f = 0; f < fadeOut; f++)
            {
                float g = (float)(0.5 - 0.5 * Math.Cos(Math.PI * (f + 1.0) / (fadeOut + 1.0)));
                int fi = outFrames - 1 - f;
                for (int c = 0; c < channels; c++) result[fi * channels + c] *= g;
            }
        return result;
    }

    public static bool AnalyzeWavFile(string path, out int leadMs, out int tailMs, out int origMs, out int trimmedMs)
    {
        leadMs = tailMs = origMs = trimmedMs = 0;
        try
        {
            WavFormat f; if (!WavCodec.TryParse(File.ReadAllBytes(path), out f)) return false;
            float[] s = WavCodec.Decode(File.ReadAllBytes(path), f); if (s == null) return false;
            Trim(s, f.Channels, f.Rate, out leadMs, out tailMs, out origMs, out trimmedMs);
            return true;
        }
        catch { return false; }
    }

    public static string LogText(int leadMs, int tailMs, int origMs, int trimmedMs)
    {
        if (leadMs < 5 && tailMs < 5) return "无需静音裁剪（" + origMs + "ms）";
        string s = leadMs >= 5 ? "已裁掉开头静音 " + leadMs + "ms" : "开头无明显静音";
        if (tailMs >= 5) s += "，裁掉结尾静音 " + tailMs + "ms";
        return s + "（" + origMs + "ms → " + trimmedMs + "ms）";
    }
}


// ============================================================================
// Media Foundation 解码（非 WAV 自定义音效：MP3 / M4A / WMA / AAC / FLAC / OGG 等）
// 解码为 PCM16 WAV 字节后复用统一波形静音裁剪与低延迟音频链路；解码失败由调用方回退 WPF/MCI
// 说明：IMFSourceReader 仅前 5 个方法按 COM 接口声明调用；ReadSample 与 IMFSample 缓冲读取
//       走原始 vtable 槽位（ReadSample=9；IMFSample: GetBufferCount=39, ConvertToContiguousBuffer=41；
//       IMFMediaBuffer: Lock=3, Unlock=4；Windows 7–11 实测）。
// ============================================================================
[ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFAttributes
{
    [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
    [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
    [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr Value, out int pbResult);
    [PreserveSig] int Compare(IMFAttributes pTheirs, int matchType, out int pbResult);
    [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
    [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
    [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
    [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
    [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
    [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
    [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
    [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
    [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
    [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
    [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int SetItem(ref Guid guidKey, IntPtr Value);
    [PreserveSig] int DeleteItem(ref Guid guidKey);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
    [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
    [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
    [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
    [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
    [PreserveSig] int SetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize);
    [PreserveSig] int SetUnknown(ref Guid guidKey, IntPtr pUnknown);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out uint pcItems);
    [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
    [PreserveSig] int CopyAllItems(IMFAttributes pDest, [MarshalAs(UnmanagedType.Bool)] bool fWholesale);
}

[ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFMediaType : IMFAttributes { }

[ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFSourceReader
{
    [PreserveSig] int GetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected);
    [PreserveSig] int SetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] bool fSelected);
    [PreserveSig] int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, [MarshalAs(UnmanagedType.Interface)] out IMFMediaType ppMediaType);
    [PreserveSig] int GetCurrentMediaType(uint dwStreamIndex, [MarshalAs(UnmanagedType.Interface)] out IMFMediaType ppMediaType);
    [PreserveSig] int SetCurrentMediaType(uint dwStreamIndex, IntPtr pdwReserved, [MarshalAs(UnmanagedType.Interface)] IMFMediaType pMediaType);
}

static class MediaDecoder
{
    [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true)] static extern int MFCreateMediaType(out IMFMediaType ppMFType);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] static extern int MFCreateSourceReaderFromURL([MarshalAs(UnmanagedType.LPWStr)] string pwstrURL, IntPtr pAttributes, out IMFSourceReader ppSourceReader);
    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
    [DllImport("ole32.dll")] static extern void CoUninitialize();

    static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid MFMediaType_Audio = new Guid("73647561-0000-0010-8000-00AA00389B71");
    static readonly Guid MFAudioFormat_PCM = new Guid("00000001-0000-0010-8000-00AA00389B71");
    static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new Guid("f2deb2db-1f5b-4e6c-87b7-be17f1b0c5b8");
    static readonly Guid MF_MT_AUDIO_BLOCK_ALIGNMENT = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d");
    static readonly Guid MF_MT_AUDIO_AVG_BYTES_PER_SECOND = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x2;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ReadSampleRaw(IntPtr self, uint stream, uint flags, out uint actual, out uint sflags, out long ts, out IntPtr sample);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int GetBufferCountRaw(IntPtr sample, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ConvertBufferRaw(IntPtr sample, out IntPtr buf);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int LockBufferRaw(IntPtr buffer, out IntPtr p, out uint maxLen, out uint curLen);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int UnlockBufferRaw(IntPtr buffer);

    static T Fn<T>(IntPtr comObj, int slot) where T : class
    {
        IntPtr vtbl = Marshal.ReadIntPtr(comObj);
        IntPtr fn = Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
    }

    static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException(what + " HRESULT=0x" + hr.ToString("X8"), hr);
    }

    public static bool IsNonWavSupported(string path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string ext = Path.GetExtension(path);
        return string.Equals(ext, ".mp3", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".m4a", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".wma", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".aac", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".flac", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".ogg", StringComparison.OrdinalIgnoreCase);
    }

    // 解码任意受支持音频为 PCM16 WAV 字节（保留源采样率 / 声道）；失败抛异常，由调用方回退 WPF/MCI
    public static byte[] DecodeToWavBytes(string path)
    {
        int co = CoInitializeEx(IntPtr.Zero, 0);
        bool unco = co >= 0;
        Check(MFStartup(0x00020070, 0), "MFStartup");
        IMFSourceReader reader = null;
        IMFMediaType mt = null;
        try
        {
            Check(MFCreateSourceReaderFromURL(path, IntPtr.Zero, out reader), "MFCreateSourceReaderFromURL");
            Check(reader.SetStreamSelection(0, true), "SetStreamSelection");
            uint nCh = 2, nRate = 44100;
            IMFMediaType native;
            if (reader.GetNativeMediaType(0, 0, out native) >= 0 && native != null)
            {
                try
                {
                    Guid ng = MF_MT_AUDIO_NUM_CHANNELS; uint v;
                    if (((IMFAttributes)native).GetUINT32(ref ng, out v) >= 0 && v >= 1 && v <= 8) nCh = v;
                    ng = MF_MT_AUDIO_SAMPLES_PER_SECOND;
                    if (((IMFAttributes)native).GetUINT32(ref ng, out v) >= 0 && v >= 8000 && v <= 384000) nRate = v;
                }
                finally { Marshal.ReleaseComObject(native); }
            }
            Check(MFCreateMediaType(out mt), "MFCreateMediaType");
            Guid g = MF_MT_MAJOR_TYPE, gv = MFMediaType_Audio;
            Check(((IMFAttributes)mt).SetGUID(ref g, ref gv), "SetGUID major");
            g = MF_MT_SUBTYPE; gv = MFAudioFormat_PCM;
            Check(((IMFAttributes)mt).SetGUID(ref g, ref gv), "SetGUID subtype");
            g = MF_MT_AUDIO_BITS_PER_SAMPLE; Check(((IMFAttributes)mt).SetUINT32(ref g, 16), "Set bits");
            g = MF_MT_AUDIO_NUM_CHANNELS; Check(((IMFAttributes)mt).SetUINT32(ref g, nCh), "Set channels");
            g = MF_MT_AUDIO_SAMPLES_PER_SECOND; Check(((IMFAttributes)mt).SetUINT32(ref g, nRate), "Set rate");
            g = MF_MT_AUDIO_BLOCK_ALIGNMENT; Check(((IMFAttributes)mt).SetUINT32(ref g, nCh * 2), "Set block align");
            g = MF_MT_AUDIO_AVG_BYTES_PER_SECOND; Check(((IMFAttributes)mt).SetUINT32(ref g, nRate * nCh * 2), "Set avg bytes");
            Check(reader.SetCurrentMediaType(0, IntPtr.Zero, mt), "SetCurrentMediaType PCM");
            IMFMediaType cur;
            Check(reader.GetCurrentMediaType(0, out cur), "GetCurrentMediaType");
            uint ch = nCh, rate = nRate, bits = 16;
            try
            {
                Guid g2 = MF_MT_AUDIO_NUM_CHANNELS; uint v;
                if (((IMFAttributes)cur).GetUINT32(ref g2, out v) >= 0 && v >= 1 && v <= 8) ch = v;
                g2 = MF_MT_AUDIO_SAMPLES_PER_SECOND;
                if (((IMFAttributes)cur).GetUINT32(ref g2, out v) >= 0 && v >= 8000 && v <= 384000) rate = v;
                g2 = MF_MT_AUDIO_BITS_PER_SAMPLE;
                if (((IMFAttributes)cur).GetUINT32(ref g2, out v) >= 0) bits = v;
            }
            finally { Marshal.ReleaseComObject(cur); }
            if (bits != 16 || ch < 1 || ch > 8 || rate < 8000 || rate > 384000) throw new InvalidDataException("Unexpected decoded PCM format");

            IntPtr self = Marshal.GetComInterfaceForObject(reader, typeof(IMFSourceReader));
            try
            {
                ReadSampleRaw readSample = Fn<ReadSampleRaw>(self, 9);
                GetBufferCountRaw getCount = null; ConvertBufferRaw convert = null; LockBufferRaw lockBuf = null; UnlockBufferRaw unlockBuf = null;
                MemoryStream pcm = new MemoryStream();
                int emptyGuard = 0;
                while (true)
                {
                    uint actual, flags; long ts; IntPtr sample;
                    int hr = readSample(self, 0, 0, out actual, out flags, out ts, out sample);
                    Check(hr, "ReadSample");
                    if (sample != IntPtr.Zero)
                    {
                        IntPtr buf = IntPtr.Zero;
                        try
                        {
                            if (getCount == null) { getCount = Fn<GetBufferCountRaw>(sample, 39); convert = Fn<ConvertBufferRaw>(sample, 41); }
                            uint bc;
                            Check(getCount(sample, out bc), "GetBufferCount");
                            if (bc > 0)
                            {
                                Check(convert(sample, out buf), "ConvertToContiguousBuffer");
                                if (buf != IntPtr.Zero)
                                {
                                    if (lockBuf == null) lockBuf = Fn<LockBufferRaw>(buf, 3);
                                    IntPtr p; uint maxLen, curLen;
                                    Check(lockBuf(buf, out p, out maxLen, out curLen), "Lock");
                                    try
                                    {
                                        if (curLen > 0)
                                        {
                                            byte[] tmp = new byte[curLen];
                                            Marshal.Copy(p, tmp, 0, (int)curLen);
                                            pcm.Write(tmp, 0, tmp.Length);
                                        }
                                    }
                                    finally
                                    {
                                        if (unlockBuf == null) unlockBuf = Fn<UnlockBufferRaw>(buf, 4);
                                        unlockBuf(buf);
                                    }
                                }
                            }
                            else { emptyGuard++; if (emptyGuard > 32) break; }
                        }
                        finally
                        {
                            if (buf != IntPtr.Zero) Marshal.Release(buf);
                            Marshal.Release(sample);
                        }
                    }
                    else if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) == 0) { emptyGuard++; if (emptyGuard > 32) break; }
                    if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0) break;
                    if (pcm.Length > 128L * 1024 * 1024) throw new InvalidDataException("Audio too long");
                }
                byte[] data = pcm.ToArray();
                if (data.Length <= 0) throw new InvalidDataException("Decoded audio empty");
                return BuildPcm16Wav(data, (int)ch, (int)rate);
            }
            finally { Marshal.Release(self); }
        }
        finally
        {
            if (mt != null) try { Marshal.ReleaseComObject(mt); } catch { }
            if (reader != null) try { Marshal.ReleaseComObject(reader); } catch { }
            try { MFShutdown(); } catch { }
            if (unco) try { CoUninitialize(); } catch { }
        }
    }

    static byte[] BuildPcm16Wav(byte[] pcm, int ch, int rate)
    {
        int total = 44 + pcm.Length;
        byte[] o = new byte[total];
        WriteAscii(o, 0, "RIFF"); BitConverter.GetBytes(total - 8).CopyTo(o, 4); WriteAscii(o, 8, "WAVE");
        WriteAscii(o, 12, "fmt "); BitConverter.GetBytes(16).CopyTo(o, 16);
        BitConverter.GetBytes((ushort)1).CopyTo(o, 20); BitConverter.GetBytes((ushort)ch).CopyTo(o, 22);
        BitConverter.GetBytes(rate).CopyTo(o, 24); BitConverter.GetBytes(rate * ch * 2).CopyTo(o, 28);
        BitConverter.GetBytes((ushort)(ch * 2)).CopyTo(o, 32); BitConverter.GetBytes((ushort)16).CopyTo(o, 34);
        WriteAscii(o, 36, "data"); BitConverter.GetBytes(pcm.Length).CopyTo(o, 40);
        Buffer.BlockCopy(pcm, 0, o, 44, pcm.Length);
        return o;
    }
    static void WriteAscii(byte[] b, int p, string s) { for (int i = 0; i < s.Length; i++) b[p + i] = (byte)s[i]; }

    // 供界面 / 日志分析非 WAV 音效的裁剪量（解码一次，结果由调用方按文件戳缓存）
    public static bool TryAnalyze(string path, out int leadMs, out int tailMs, out int origMs, out int trimmedMs)
    {
        leadMs = tailMs = origMs = trimmedMs = 0;
        try
        {
            byte[] wav = DecodeToWavBytes(path);
            WavFormat f;
            if (!WavCodec.TryParse(wav, out f)) return false;
            float[] samples = WavCodec.Decode(wav, f);
            if (samples == null) return false;
            SilenceTrimmer.Trim(samples, f.Channels, f.Rate, out leadMs, out tailMs, out origMs, out trimmedMs);
            return true;
        }
        catch { return false; }
    }
}

sealed class WavCache : IDisposable
{
    internal sealed class Entry
    {
        public byte[] Data; public GCHandle Pin; public string Stamp; public int LastCheck,LastUse,DurationMs,Peak;
        public int LeadMs,TailMs,OrigMs,TrimmedMs;
    }
    readonly object sync=new object();
    readonly Dictionary<string,Entry> entries=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
    [DllImport("winmm.dll",EntryPoint="PlaySoundW",CharSet=CharSet.Unicode)]
    static extern bool PlayMemory(IntPtr memory,IntPtr module,uint flags);
    public Entry Prepare(string file,int volume)
    {
        if(string.IsNullOrEmpty(file))return null;
        bool isWav=file.EndsWith(".wav",StringComparison.OrdinalIgnoreCase);
        if(!isWav && !MediaDecoder.IsNonWavSupported(file))return null;
        string key=Path.GetFullPath(file)+"|"+volume;int now=Environment.TickCount;
        lock(sync)
        {
            Entry e;
            entries.TryGetValue(key,out e);
            FileInfo fi=new FileInfo(file);if(!fi.Exists)return null;
            string stamp=fi.Length+"|"+fi.LastWriteTimeUtc.Ticks;
            if(e!=null && e.Stamp==stamp){e.LastCheck=e.LastUse=now;return e;}
            byte[] data;
            if(isWav)data=File.ReadAllBytes(file);
            else
            {
                try{data=MediaDecoder.DecodeToWavBytes(file);}catch{return null;}
                if(data==null)return null;
            }
            WavFormat fmt;
            if(!WavCodec.TryParse(data,out fmt))return null;
            float[] decoded=WavCodec.Decode(data,fmt);
            if(decoded==null)return null;
            int leadMs,tailMs,origMs,trimmedMs;
            decoded=SilenceTrimmer.Trim(decoded,fmt.Channels,fmt.Rate,out leadMs,out tailMs,out origMs,out trimmedMs);
            int peak;
            byte[] outData=WavCodec.Encode(decoded,fmt,Math.Max(0,Math.Min(100,volume)),out peak);
            int frames=decoded.Length/fmt.Channels;
            Entry prepared=new Entry{Data=outData,Pin=GCHandle.Alloc(outData,GCHandleType.Pinned),Stamp=stamp,LastCheck=now,LastUse=now,DurationMs=(int)Math.Min(int.MaxValue,(long)frames*1000/fmt.Rate),Peak=peak,LeadMs=leadMs,TailMs=tailMs,OrigMs=origMs,TrimmedMs=trimmedMs};
            if(e!=null)entries[key+"|retired|"+now]=e;
            entries[key]=prepared;Prune(now);return prepared;
        }
    }
    public bool Play(string file,int volume,out int peak)
    {
        lock(sync)
        {
            Entry e=Prepare(file,volume);peak=e==null?-1:e.Peak;
            if(e==null)return false;
            e.LastUse=Environment.TickCount;
            return PlayMemory(e.Pin.AddrOfPinnedObject(),IntPtr.Zero,0x0001|0x0004|0x0002);
        }
    }
    void Prune(int now)
    {
        if(entries.Count<=16)return;
        var remove=new List<string>();
        foreach(var pair in entries)
        {if(unchecked(now-pair.Value.LastUse)>Math.Max(10000,pair.Value.DurationMs+1000))remove.Add(pair.Key);}
        foreach(string key in remove){Entry e=entries[key];if(e.Pin.IsAllocated)e.Pin.Free();entries.Remove(key);}
    }
    public void Dispose()
    {lock(sync){foreach(Entry e in entries.Values)if(e.Pin.IsAllocated)e.Pin.Free();entries.Clear();}}
}

// 常驻低延迟音频引擎（WASAPI 共享模式，WAV 预解码；失败时由调用方回退 WinMM）。
sealed partial class LatencyAudio : IDisposable
{
    internal sealed class Clip
    {
        public string Path,Stamp; public int Volume; public float[] Samples;
    }
    sealed class Request { public string Path; public int Volume; }
    sealed class Cue {public Clip Audio;public int CancelVersion;public long At;public float Gain=1f;}
    public const int MaxLiveVolume=200;
    readonly bool volumeAtPlayback;
    volatile Request requested;
    volatile Clip prepared;
    Cue pending;
    volatile bool running=true,ready;
    volatile bool reopen;
    volatile string activeOutputId;
    readonly System.Threading.AutoResetEvent changed=new System.Threading.AutoResetEvent(false);
    readonly Action<string> log;
    readonly System.Threading.Thread renderThread,loadThread;
    int sampleRate,channels;
    public volatile int PeriodFrames,BufferFrames,Rate;
    public volatile string Mode="starting";
    public long SubmittedAt,SubmittedRequest;
    public bool Ready {get{return ready && (prepared!=null || bankPrepared!=null && bankPrepared.Length>0);}}
    public LatencyAudio(Action<string> logger):this(logger,false){}
    public LatencyAudio(Action<string> logger,bool volumeAtPlayback)
    {
        log=logger;this.volumeAtPlayback=volumeAtPlayback;
        renderThread=new System.Threading.Thread(RenderLoop); renderThread.IsBackground=true;renderThread.Name="低延迟音效线程";
        renderThread.SetApartmentState(System.Threading.ApartmentState.MTA);
        loadThread=new System.Threading.Thread(LoadLoop);loadThread.IsBackground=true;loadThread.Name="低延迟音效预载";
        loadThread.SetApartmentState(System.Threading.ApartmentState.MTA);
        renderThread.Start();loadThread.Start();
    }
    public void Update(string path,int volume)
    {
        // The medal stream keeps a unity-gain clip so adjustments never invalidate the preload.
        if(volumeAtPlayback)volume=100;
        bool hadBank=bankRequested!=null;bankRequested=null;bankPrepared=null;
        Request r=requested;
        if(!hadBank && r!=null && string.Equals(r.Path,path,StringComparison.OrdinalIgnoreCase) && r.Volume==volume)return;
        requested=new Request{Path=path,Volume=volume};changed.Set();
    }
    public bool TryPlay(string path,int volume)
    {
        if(bankRequested!=null)return TryPlayBank(path,volume);
        Clip c=prepared;
        if(!ready || c==null || (!volumeAtPlayback && c.Volume!=volume) || !string.Equals(path,c.Path,StringComparison.OrdinalIgnoreCase))return false;
        float gain=volumeAtPlayback?Math.Max(0,Math.Min(MaxLiveVolume,volume))/100f:1f;
        Cue cue=new Cue{Audio=c,Gain=gain,CancelVersion=cancelVersion,At=System.Diagnostics.Stopwatch.GetTimestamp()};
        System.Threading.Interlocked.Exchange(ref pending,cue);
        return true;
    }
    public void Cancel(){System.Threading.Interlocked.Increment(ref cancelVersion);System.Threading.Interlocked.Exchange(ref pending,null);}
    int cancelVersion;
    void LoadLoop()
    {
        while(running)
        {
            try
            {
                if(bankRequested!=null)LoadBank();
                else {
                Request r=requested;
                if(ready && r!=null && !string.IsNullOrEmpty(r.Path))
                {
                    string current=DefaultOutputId();
                    if(!string.Equals(current,activeOutputId,StringComparison.Ordinal))
                    {ready=false;prepared=null;reopen=true;log("[音效引擎] 默认输出设备已变化，正在重新预开；期间保留旧播放器兜底。");continue;}
                    FileInfo f=new FileInfo(r.Path);string stamp=f.Exists?f.Length+"|"+f.LastWriteTimeUtc.Ticks:"missing";
                    Clip old=prepared;
                    if(old==null || old.Path!=r.Path || old.Volume!=r.Volume || old.Stamp!=stamp)
                    {
                        if(!f.Exists){prepared=null;}
                        else
                        {
                            byte[] raw;
                            if(r.Path.EndsWith(".wav",StringComparison.OrdinalIgnoreCase))raw=File.ReadAllBytes(r.Path);
                            else raw=MediaDecoder.DecodeToWavBytes(r.Path);
                            float[] samples=Decode(raw,sampleRate,channels,r.Volume);
                            int leadMs,tailMs,origMs,trimmedMs;samples=TrimSilence(samples,channels,sampleRate,out leadMs,out tailMs,out origMs,out trimmedMs);
                            prepared=new Clip{Path=r.Path,Volume=r.Volume,Stamp=stamp,Samples=samples};
                            log("[音效引擎] 已预载："+r.Path+"；"+sampleRate+"Hz/"+channels+"声道；触发时不读磁盘；"+SilenceTrimmer.LogText(leadMs,tailMs,origMs,trimmedMs));
                        }
                    }
                }
                }
            }
            catch(Exception ex){prepared=null;bankPrepared=null;log("[音效引擎] 预载失败，保留原播放器兜底："+ex.Message);}
            changed.WaitOne(1000);
        }
    }
    static string DefaultOutputId()
    {
        AudioInterop.Enumerator e=null;AudioInterop.Device d=null;
        try{e=(AudioInterop.Enumerator)new AudioInterop.MMEnumerator();AudioInterop.Check(e.GetDefaultAudioEndpoint(0,0,out d));string id;AudioInterop.Check(d.GetId(out id));return id;}
        finally{AudioInterop.Release(d);AudioInterop.Release(e);}
    }
    internal static float[] Decode(byte[] data,int targetRate,int targetChannels,int volume)
    {
        if(data.Length<44 || Encoding.ASCII.GetString(data,0,4)!="RIFF" || Encoding.ASCII.GetString(data,8,4)!="WAVE")throw new InvalidDataException("WAV header");
        int format=0,bits=0,ch=0,rate=0,off=-1,len=0,align=0;
        for(int p=12;p+8<=data.Length;)
        {
            int n=BitConverter.ToInt32(data,p+4);if(n<0 || (long)p+8+n>data.Length)throw new InvalidDataException("WAV chunk");
            string id=Encoding.ASCII.GetString(data,p,4);
            if(id=="fmt " && n>=16)
            {format=BitConverter.ToUInt16(data,p+8);ch=BitConverter.ToUInt16(data,p+10);rate=BitConverter.ToInt32(data,p+12);align=BitConverter.ToUInt16(data,p+20);bits=BitConverter.ToUInt16(data,p+22);if(format==65534 && n>=40)format=BitConverter.ToUInt16(data,p+32);}
            if(id=="data"){off=p+8;len=n;}
            long next=(long)p+8+n+(n&1);if(next>int.MaxValue)break;p=(int)next;
        }
        if(off<0 || ch<1 || ch>8 || rate<8000 || rate>384000 || targetRate<8000 || targetChannels<1 || targetChannels>8 || align!=ch*(bits/8) || !((format==1 && (bits==8||bits==16||bits==24||bits==32)) || (format==3 && bits==32)))throw new InvalidDataException("Unsupported PCM WAV");
        int sourceFrames=len/align;if(sourceFrames<1)throw new InvalidDataException("Empty WAV");
        long count=(long)Math.Ceiling((double)sourceFrames*targetRate/rate);if(count*targetChannels>48000*120*8)throw new InvalidDataException("WAV too long");
        float[] result=new float[(int)count*targetChannels];float gain=Math.Max(0,Math.Min(100,volume))/100f;
        for(int f=0;f<count;f++)
        {
            double pos=(double)f*rate/targetRate;int a=Math.Min(sourceFrames-1,(int)pos),b=Math.Min(sourceFrames-1,a+1);float mix=(float)(pos-a);
            for(int c=0;c<targetChannels;c++)
            {
                float v;
                if(targetChannels==1 && ch>1){v=0;for(int s=0;s<ch;s++)v+=(ReadSample(data,off+a*align+s*(bits/8),bits,format)*(1-mix)+ReadSample(data,off+b*align+s*(bits/8),bits,format)*mix)/ch;}
                else {int s=ch==1?0:Math.Min(c,ch-1);v=ReadSample(data,off+a*align+s*(bits/8),bits,format)*(1-mix)+ReadSample(data,off+b*align+s*(bits/8),bits,format)*mix;}
                result[f*targetChannels+c]=float.IsNaN(v)||float.IsInfinity(v)?0:Math.Max(-1,Math.Min(1,v*gain));
            }
        }
        return result;
    }
    // 波形静音裁剪：统一走 SilenceTrimmer（开头 4ms 预卷/2ms 淡入，结尾 40ms 尾留/4ms 淡出）
    internal static float[] TrimSilence(float[] samples,int channels,int rate,out int leadMs,out int tailMs,out int origMs,out int trimmedMs)
    {
        return SilenceTrimmer.Trim(samples,channels,rate,out leadMs,out tailMs,out origMs,out trimmedMs);
    }
    internal static float[] TrimSilence(float[] samples,int channels,int rate,out int leadMs,out int tailMs)
    {
        int o,m;return SilenceTrimmer.Trim(samples,channels,rate,out leadMs,out tailMs,out o,out m);
    }
    static float ReadSample(byte[] b,int p,int bits,int format)
    {
        if(format==3)return BitConverter.ToSingle(b,p);
        if(bits==8)return (b[p]-128)/128f;
        if(bits==16)return (short)(b[p]|b[p+1]<<8)/32768f;
        if(bits==24){int v=b[p]|b[p+1]<<8|b[p+2]<<16;return (v<<8>>8)/8388608f;}
        return BitConverter.ToInt32(b,p)/2147483648f;
    }
    void RenderLoop()
    {
        while(running)
        {
            try{RenderSession();}
            catch(Exception ex){ready=false;prepared=null;Mode="fallback";log("[音效引擎] 设备不可用，原播放器兜底："+ex.Message);}
            if(running)System.Threading.Thread.Sleep(1000);
        }
    }
    unsafe void RenderSession()
    {
        AudioInterop.Enumerator enumerator=null;AudioInterop.Device device=null;AudioInterop.Client3 client=null;AudioInterop.Render render=null;
        IntPtr format=IntPtr.Zero,mmcss=IntPtr.Zero;var pulse=new System.Threading.AutoResetEvent(false);
        try
        {
            reopen=false;
            enumerator=(AudioInterop.Enumerator)new AudioInterop.MMEnumerator();
            AudioInterop.Check(enumerator.GetDefaultAudioEndpoint(0,0,out device));
            string outputId;AudioInterop.Check(device.GetId(out outputId));activeOutputId=outputId;
            Guid clientId=typeof(AudioInterop.Client3).GUID;object obj;AudioInterop.Check(device.Activate(ref clientId,23,IntPtr.Zero,out obj));client=(AudioInterop.Client3)obj;
            bool raw=false;IntPtr properties=Marshal.AllocHGlobal(16);
            try
            {
                Marshal.WriteInt32(properties,0,16);Marshal.WriteInt32(properties,4,0);Marshal.WriteInt32(properties,8,6);Marshal.WriteInt32(properties,12,1);
                raw=client.SetClientProperties(properties)>=0;
                if(!raw){Marshal.WriteInt32(properties,12,0);client.SetClientProperties(properties);}
            }
            finally{Marshal.FreeHGlobal(properties);}
            AudioInterop.Check(client.GetMixFormat(out format));
            int tag=(ushort)Marshal.ReadInt16(format),ch=(ushort)Marshal.ReadInt16(format,2),rate=Marshal.ReadInt32(format,4),block=(ushort)Marshal.ReadInt16(format,12),bits=(ushort)Marshal.ReadInt16(format,14);
            int sub=tag==65534?(ushort)Marshal.ReadInt16(format,24):tag;
            if(!((sub==3 && bits==32) || (sub==1 && (bits==16 || bits==32))) || block!=ch*bits/8)throw new NotSupportedException("Output mix format "+sub+"/"+bits);
            uint def,fund,min,max;int init=-1;
            if(client.GetSharedModeEnginePeriod(format,out def,out fund,out min,out max)>=0)
            {
                // Minimum engine period is negotiated; do not change the device's exclusive mode or global sample rate.
                init=client.InitializeSharedAudioStream(0x40000,min,format,IntPtr.Zero);PeriodFrames=(int)min;Mode="WASAPI shared/minimum"+(raw?"/RAW":"");
            }
            if(init<0)
            {
                AudioInterop.Release(client);client=null;
                AudioInterop.Check(device.Activate(ref clientId,23,IntPtr.Zero,out obj));client=(AudioInterop.Client3)obj;
                AudioInterop.Check(client.Initialize(0,0x40000,200000,0,format,IntPtr.Zero));
                long period,minimum;AudioInterop.Check(client.GetDevicePeriod(out period,out minimum));PeriodFrames=(int)(rate*period/10000000);Mode="WASAPI shared/default";
            }
            AudioInterop.Check(client.SetEventHandle(pulse.SafeWaitHandle.DangerousGetHandle()));
            uint capacity;AudioInterop.Check(client.GetBufferSize(out capacity));BufferFrames=(int)capacity;Rate=rate;
            Guid renderId=typeof(AudioInterop.Render).GUID;AudioInterop.Check(client.GetService(ref renderId,out obj));render=(AudioInterop.Render)obj;
            IntPtr output;AudioInterop.Check(render.GetBuffer(capacity,out output));AudioInterop.Check(render.ReleaseBuffer(capacity,2));
            sampleRate=rate;channels=ch;ready=true;changed.Set();
            uint task=0;try{mmcss=AudioInterop.AvSetMmThreadCharacteristics("Audio",ref task);}catch{}
            AudioInterop.Check(client.Start());
            long streamLatency;int latencyResult=client.GetStreamLatency(out streamLatency);
            log("[音效引擎] "+Mode+"；周期="+((double)PeriodFrames*1000/rate).ToString("0.00")+"ms 缓冲="+((double)capacity*1000/rate).ToString("0.00")+"ms 设备报告延迟="+(latencyResult>=0?(streamLatency/10000.0).ToString("0.00"):"未知")+"ms；设备保持打开，共享输出。");
            Clip active=null;float activeGain=1f;int offset=0,seenCancel=cancelVersion;
            while(running && !reopen)
            {
                if(!pulse.WaitOne(200))continue;
                uint padding;AudioInterop.Check(client.GetCurrentPadding(out padding));uint available=capacity-padding;if(available==0)continue;
                Cue cue=System.Threading.Interlocked.Exchange(ref pending,null);
                if(seenCancel!=cancelVersion){active=null;seenCancel=cancelVersion;}
                if(cue!=null && cue.CancelVersion!=cancelVersion)cue=null;
                if(cue!=null){active=cue.Audio;activeGain=cue.Gain;offset=0;System.Threading.Interlocked.Exchange(ref SubmittedRequest,cue.At);}
                AudioInterop.Check(render.GetBuffer(available,out output));
                bool sound=active!=null;
                if(sound)
                {
                    int n=(int)available*ch;byte* dst=(byte*)output;
                    for(int i=0;i<n;i++)
                    {
                        float v=offset<active.Samples.Length?active.Samples[offset++]:0;
                        if(activeGain!=1f)v=Math.Max(-1f,Math.Min(1f,v*activeGain));
                        if(sub==3)((float*)dst)[i]=v;
                        else if(bits==16)((short*)dst)[i]=(short)(v*32767f);
                        else ((int*)dst)[i]=(int)(v*2147483000.0);
                    }
                    if(offset>=active.Samples.Length)active=null;
                }
                AudioInterop.Check(render.ReleaseBuffer(available,sound?0u:2u));
                if(cue!=null)
                {
                    long sent=System.Diagnostics.Stopwatch.GetTimestamp();System.Threading.Interlocked.Exchange(ref SubmittedAt,sent);
                    log("[音效引擎提交] 请求到送入系统缓冲="+((sent-System.Threading.Interlocked.Read(ref SubmittedRequest))*1000.0/System.Diagnostics.Stopwatch.Frequency).ToString("0.00")+"ms；提交前排队="+((double)padding*1000/rate).ToString("0.00")+"ms（非耳机实测）。");
                }
            }
        }
        finally
        {
            ready=false;prepared=null;System.Threading.Interlocked.Exchange(ref pending,null);
            if(client!=null)try{client.Stop();}catch{}
            if(mmcss!=IntPtr.Zero)try{AudioInterop.AvRevertMmThreadCharacteristics(mmcss);}catch{}
            AudioInterop.Release(render);AudioInterop.Release(client);AudioInterop.Release(device);AudioInterop.Release(enumerator);
            if(format!=IntPtr.Zero)Marshal.FreeCoTaskMem(format);pulse.Dispose();
        }
    }
    public void Dispose(){running=false;Cancel();changed.Set();renderThread.Join(500);loadThread.Join(1500);}
}

static class AudioInterop
{
    public static void Check(int hr){if(hr<0)Marshal.ThrowExceptionForHR(hr);}
    public static void Release(object obj){if(obj!=null && Marshal.IsComObject(obj))Marshal.ReleaseComObject(obj);}
    [DllImport("avrt.dll",CharSet=CharSet.Unicode)]public static extern IntPtr AvSetMmThreadCharacteristics(string task,ref uint index);
    [DllImport("avrt.dll")]public static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
    [ComImport,Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]public class MMEnumerator{}
    [ComImport,Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Enumerator
    {
        [PreserveSig]int EnumAudioEndpoints(int flow,uint state,out IntPtr collection);
        [PreserveSig]int GetDefaultAudioEndpoint(int flow,int role,out Device device);
        [PreserveSig]int GetDevice([MarshalAs(UnmanagedType.LPWStr)]string id,out Device device);
        [PreserveSig]int RegisterEndpointNotificationCallback(IntPtr callback);
        [PreserveSig]int UnregisterEndpointNotificationCallback(IntPtr callback);
    }
    [ComImport,Guid("D666063F-1587-4E43-81F1-B948E807363F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Device
    {
        [PreserveSig]int Activate(ref Guid iid,uint context,IntPtr parameters,[MarshalAs(UnmanagedType.IUnknown)]out object obj);
        [PreserveSig]int OpenPropertyStore(uint access,out IntPtr properties);
        [PreserveSig]int GetId([MarshalAs(UnmanagedType.LPWStr)]out string id);
        [PreserveSig]int GetState(out uint state);
    }
    [ComImport,Guid("7ED4EE07-8E67-4CD4-8C1A-2B7A5987AD42"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Client3
    {
        [PreserveSig]int Initialize(int share,uint flags,long duration,long periodicity,IntPtr format,IntPtr session);
        [PreserveSig]int GetBufferSize(out uint frames);
        [PreserveSig]int GetStreamLatency(out long latency);
        [PreserveSig]int GetCurrentPadding(out uint frames);
        [PreserveSig]int IsFormatSupported(int share,IntPtr format,out IntPtr closest);
        [PreserveSig]int GetMixFormat(out IntPtr format);
        [PreserveSig]int GetDevicePeriod(out long normal,out long minimum);
        [PreserveSig]int Start();
        [PreserveSig]int Stop();
        [PreserveSig]int Reset();
        [PreserveSig]int SetEventHandle(IntPtr handle);
        [PreserveSig]int GetService(ref Guid iid,[MarshalAs(UnmanagedType.IUnknown)]out object obj);
        [PreserveSig]int IsOffloadCapable(int category,[MarshalAs(UnmanagedType.Bool)]out bool capable);
        [PreserveSig]int SetClientProperties(IntPtr props);
        [PreserveSig]int GetBufferSizeLimits(IntPtr format,[MarshalAs(UnmanagedType.Bool)]bool eventDriven,out long minimum,out long maximum);
        [PreserveSig]int GetSharedModeEnginePeriod(IntPtr format,out uint normal,out uint fundamental,out uint minimum,out uint maximum);
        [PreserveSig]int GetCurrentSharedModeEnginePeriod(out IntPtr format,out uint period);
        [PreserveSig]int InitializeSharedAudioStream(uint flags,uint period,IntPtr format,IntPtr session);
    }
    [ComImport,Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Render
    {
        [PreserveSig]int GetBuffer(uint frames,out IntPtr data);
        [PreserveSig]int ReleaseBuffer(uint frames,uint flags);
    }
    [ComImport,Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface Capture
    {
        [PreserveSig]int GetBuffer(out IntPtr data,out uint frames,out uint flags,out ulong position,out ulong qpc);
        [PreserveSig]int ReleaseBuffer(uint frames);
        [PreserveSig]int GetNextPacketSize(out uint frames);
    }
}

sealed partial class LatencyAudio
{
    sealed class BankRequest { public string[] Paths;public int[] Volumes; }
    volatile BankRequest bankRequested;
    volatile Clip[] bankPrepared;
    readonly Dictionary<string,string> bankErrors=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    int bankRate,bankChannels;

    public void UpdateBank(string[] paths,int[] volumes)
    {
        if(paths==null || volumes==null || paths.Length!=volumes.Length)throw new ArgumentException("Audio bank");
        BankRequest old=bankRequested;bool same=old!=null && old.Paths.Length==paths.Length;
        if(same)for(int i=0;i<paths.Length;i++)if(old.Paths[i]!=paths[i] || old.Volumes[i]!=volumes[i]){same=false;break;}
        if(same)return;
        requested=null;prepared=null;
        bankRequested=new BankRequest{Paths=(string[])paths.Clone(),Volumes=(int[])volumes.Clone()};
        changed.Set();
    }

    void LoadBank()
    {
        BankRequest req=bankRequested;if(!ready || req==null)return;
        string current=DefaultOutputId();
        if(!string.Equals(current,activeOutputId,StringComparison.Ordinal))
        {ready=false;prepared=null;bankPrepared=null;reopen=true;log("[音效引擎] 默认输出设备变化，正在重新预开。");return;}
        int rate=sampleRate,ch=channels;
        Clip[] previous=bankRate==rate && bankChannels==ch?bankPrepared:null;
        List<Clip> clips=new List<Clip>();
        for(int i=0;i<req.Paths.Length;i++)
        {
            string path=req.Paths[i];int volume=req.Volumes[i];
            if(string.IsNullOrEmpty(path))continue;
            if(!path.EndsWith(".wav",StringComparison.OrdinalIgnoreCase) && !MediaDecoder.IsNonWavSupported(path))continue;
            string stamp="missing";
            try
            {
                FileInfo f=new FileInfo(path);if(!f.Exists)continue;
                stamp=f.Length+"|"+f.LastWriteTimeUtc.Ticks;Clip cached=null;
                if(previous!=null)foreach(Clip c in previous)if(c.Path==path && c.Volume==volume && c.Stamp==stamp){cached=c;break;}
                if(cached==null)
                {
                    string failed;if(bankErrors.TryGetValue(path,out failed) && failed==stamp+"|"+rate+"|"+ch+"|"+volume)continue;
                    byte[] raw;
                    if(path.EndsWith(".wav",StringComparison.OrdinalIgnoreCase))raw=File.ReadAllBytes(path);
                    else raw=MediaDecoder.DecodeToWavBytes(path);
                    float[] decoded=Decode(raw,rate,ch,volume);int leadMs,tailMs,origMs,trimmedMs;decoded=TrimSilence(decoded,ch,rate,out leadMs,out tailMs,out origMs,out trimmedMs);
                    cached=new Clip{Path=path,Volume=volume,Stamp=stamp,Samples=decoded};
                    bankErrors.Remove(path);log("[音效引擎] 已预载 "+path+"；触发不读磁盘；"+SilenceTrimmer.LogText(leadMs,tailMs,origMs,trimmedMs));
                }
                clips.Add(cached);
            }
            catch(Exception ex){bankErrors[path]=stamp+"|"+rate+"|"+ch+"|"+volume;log("[音效引擎] 预载失败 "+path+"："+ex.Message);}
        }
        if(object.ReferenceEquals(req,bankRequested) && ready && rate==sampleRate && ch==channels)
        {bankRate=rate;bankChannels=ch;bankPrepared=clips.ToArray();}
    }

    bool TryPlayBank(string path,int volume)
    {
        BankRequest req=bankRequested;Clip[] clips=bankPrepared;
        if(!ready || req==null || clips==null || bankRate!=sampleRate || bankChannels!=channels)return false;
        bool configured=false;
        for(int i=0;i<req.Paths.Length;i++)if(req.Volumes[i]==volume && string.Equals(path,req.Paths[i],StringComparison.OrdinalIgnoreCase)){configured=true;break;}
        if(!configured)return false;
        foreach(Clip c in clips)
        {
            if(c.Volume!=volume || !string.Equals(path,c.Path,StringComparison.OrdinalIgnoreCase))continue;
            Cue cue=new Cue{Audio=c,CancelVersion=cancelVersion,At=System.Diagnostics.Stopwatch.GetTimestamp()};
            System.Threading.Interlocked.Exchange(ref pending,cue);return true;
        }
        return false;
    }
}

// ============================================================================
// 识别引擎（从原版 v1 原样移植：准星红叉 / 爆头 / 击杀栏兜底 / 瞄具兼容）
// ============================================================================

sealed class MpMarkerLatch
{
    const int ContinuationMs=280;
    const int MintSightMemoryMs=240;
    int lastSeen,lastAccepted,confirmFrames,mintSightAt;
    bool armed,accepted,hasMintSight;

    public void Reset(int now,bool armed)
    {
        this.armed=armed;
        lastSeen=now;
        confirmFrames=0;
        accepted=hasMintSight=false;
    }

    // The muzzle or kill effect can briefly cover the dot as the red X appears.
    public bool TrackMintSight(bool visible,int now)
    {
        if(visible)
        {
            hasMintSight=true;
            mintSightAt=now;
        }
        return hasMintSight && unchecked((uint)(now-mintSightAt))<=MintSightMemoryMs;
    }

    public bool CheckContinuation(int now)
    {
        return !armed && accepted && unchecked(now-lastAccepted)<=ContinuationMs;
    }

    public bool Observe(bool hit,bool stillVisible,int now,int confirm,int rearmMs,bool supplemental=false)
    {
        if(hit)
        {
            lastSeen=now;
            if(confirmFrames<confirm)confirmFrames++;
            if(!armed || confirmFrames<confirm)return false;
            // The lower contrast ADS fallback can match the fading tail of a
            // recent flash. Keep the main and headshot paths available for a new kill.
            if(supplemental && accepted && unchecked(now-lastAccepted)<ContinuationMs)return false;
            armed=false;
            accepted=true;
            lastAccepted=now;
            return true;
        }
        confirmFrames=0;
        if(stillVisible && CheckContinuation(now))lastSeen=now;
        else if(!armed && unchecked(now-lastSeen)>=rearmMs)armed=true;
        return false;
    }
}

struct MpHudRowKey
{
    public int BadgeX;
    public ulong Digit, VictimUpper, VictimLower;
    static int Count(ulong value)
    {
        int count=0;
        while(value!=0){value&=value-1;count++;}
        return count;
    }
    public bool Matches(MpHudRowKey other)
    {
        if(BadgeX==0 || other.BadgeX==0 || Math.Abs(other.BadgeX-BadgeX)>2)return false;
        if(other.BadgeX<BadgeX)return other.Matches(this);
        if(other.BadgeX>BadgeX)
        {
            other.Digit=(other.Digit & 0x7f7f7f7f7f7f7f7fUL)<<1;
            other.VictimUpper<<=1;other.VictimLower<<=1;
        }
        int digitUnion=Count(Digit|other.Digit);
        int textUnion=Count(VictimUpper|other.VictimUpper)+Count(VictimLower|other.VictimLower);
        return digitUnion>=5 && textUnion>=8 &&
            Count(Digit&other.Digit)*4>=digitUnion*3 &&
            (Count(VictimUpper&other.VictimUpper)+Count(VictimLower&other.VictimLower))*10>=textUnion*7;
    }
}

struct MpHudKillSample
{
    public bool Own, Skull, Highlighted, Defeated;
    public MpHudRowKey RowKey;
    public int ScoreX,ScoreRadius;
    public ulong Name0, Name1, Name2, Name3;

    static int Bits(ulong value)
    {
        int count=0;
        while(value!=0){value&=value-1;count++;}
        return count;
    }

    public void IntersectName(MpHudKillSample other)
    {
        Name0&=other.Name0;Name1&=other.Name1;
        Name2&=other.Name2;Name3&=other.Name3;
    }
    public void IncludeName(MpHudKillSample other)
    {
        Name0|=other.Name0;Name1|=other.Name1;
        Name2|=other.Name2;Name3|=other.Name3;
    }
    public int NameColumns()
    {
        return Bits(Name0)+Bits(Name1)+Bits(Name2)+Bits(Name3);
    }

    public bool Similar(MpHudKillSample previous)
    {
        int common=Bits(Name0&previous.Name0)+Bits(Name1&previous.Name1)+
                   Bits(Name2&previous.Name2)+Bits(Name3&previous.Name3);
        int union=Bits(Name0|previous.Name0)+Bits(Name1|previous.Name1)+
                  Bits(Name2|previous.Name2)+Bits(Name3|previous.Name3);
        return common*10>=union*7;
    }
}

static class MpHudKillVision
{
    public const int FeedWidth=535, FeedHeight=60;
    public const int ScoreWidth=136, ScoreHeight=72;

    unsafe struct View
    {
        public byte* Pixels;
        public int Stride, W, H, RefW, RefH;
        public byte* At(int x,int y)
        {
            if(W!=RefW)x=(x*W+RefW/2)/RefW;
            if(H!=RefH)y=(y*H+RefH/2)/RefH;
            return Pixels+Math.Max(0,Math.Min(y,H-1))*Stride+Math.Max(0,Math.Min(x,W-1))*3;
        }
    }

    static unsafe View From(BitmapData data,Rectangle relative,int w,int h)
    {
        return new View{Pixels=(byte*)data.Scan0+relative.Y*data.Stride+relative.X*3,
            Stride=data.Stride,W=relative.Width,H=relative.Height,RefW=w,RefH=h};
    }

    static unsafe int Level(byte* p){return (2*p[1]+p[2]+p[0])/4;}
    static unsafe bool Red(byte* p){return p[2]>=132 && p[2]-p[1]>=34 && p[2]-p[0]>=27 && p[1]>=p[0]-22;}
    static unsafe bool Rim(byte* p){return p[2]>=91 && p[2]-p[1]>=25 && p[2]-p[0]>=21;}
    static unsafe bool Warm(byte* p)
    {return p[2]>=165 && p[1]>=145 && p[1]-p[0]>=33 && p[2]-p[0]>=45 && Math.Abs(p[2]-p[1])<=58;}

    static unsafe bool Edge(View view,int x,int y,byte* p,int contrast)
    {return Level(p)-Math.Min(Level(view.At(x,y-2)),Level(view.At(x,y+2)))>=contrast;}

    public static unsafe bool SupportingCross(Bitmap image)
    {
        if(image==null || image.Width<40 || image.Height<40)return false;
        var bounds=new Rectangle(Point.Empty,image.Size);
        var data=image.LockBits(bounds,ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            var view=From(data,bounds,120,120);
            int count=0;
            for(int arm=0;arm<4;arm++)
            {
                int dx=(arm&1)==0?-1:1,dy=arm<2?-1:1,hit=0;
                for(int r=18;r<=52;r+=2)
                {
                    int x=60+dx*r,y=60+dy*r;
                    for(int s=-4;s<=4;s++)
                    {
                        byte* p=view.At(x,y+s);
                        if(p[2]<100 || p[2]-p[1]<29 || p[2]-p[0]<18 || p[1]-p[0]>29)continue;
                        int red=p[2]-p[1];
                        byte* a=view.At(x,y+s-4);byte* b=view.At(x,y+s+4);
                        if(red-Math.Max(a[2]-a[1],b[2]-b[1])<15)continue;
                        hit++;
                        break;
                    }
                    if(hit>=3){count++;break;}
                }
                if(count>=2)return true;
                if(count+3-arm<2)return false;
            }
            return false;
        }
        finally{image.UnlockBits(data);}
    }

    public static unsafe MpHudKillSample Scan(Bitmap image,Rectangle feed,Rectangle score)
    {
        var result=new MpHudKillSample();
        if(image==null || feed.Width<220 || feed.Height<28 || score.Width<60 || score.Height<28)return result;
        var bounds=new Rectangle(Point.Empty,image.Size);
        if(!bounds.Contains(feed) || !bounds.Contains(score))return result;
        var data=image.LockBits(bounds,ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            ReadFeed(From(data,feed,FeedWidth,FeedHeight),ref result);
            if(!result.Own)result.Defeated=PersonalDeathRow(From(data,feed,FeedWidth,FeedHeight));
            ReadScore(From(data,score,ScoreWidth,ScoreHeight),ref result);
        }
        finally {image.UnlockBits(data);}
        return result;
    }

    // A personal death row reverses the attacker and victim text colours.
    static unsafe bool PersonalDeathRow(View view)
    {
        int redColumns=0,goldColumns=0,redInk=0,goldInk=0;
        for(int x=25;x<490;x++)
        {
            if(x>=195 && x<220)continue;
            int strokes=0;
            for(int y=16;y<=36;y++)
            {
                byte* pixel=view.At(x,y);
                if(x<195 ? Red(pixel) && Edge(view,x,y,pixel,36) :
                    Warm(pixel) && Edge(view,x,y,pixel,62))strokes++;
            }
            if(x<195){redInk+=strokes;if(strokes>=2)redColumns++;}
            else {goldInk+=strokes;if(strokes>=2)goldColumns++;}
            if(x==194 && (redInk<80 || redColumns<31))return false;
        }
        return goldInk>=105 && goldColumns>=31;
    }

    // Locate the count badge from its four light corners around a dark centre.
    // Keep both the digit and the preceding victim glyphs in the identity.
    static unsafe MpHudRowKey ReadRowKey(View view)
    {
        var key=new MpHudRowKey();
        int bestContrast=36,at=0;
        for(int x=210;x<FeedWidth-15;x++)
        {
            // Average the corner ridge to keep a single moving background pixel
            // from shifting the badge to a letter in the victim name.
            int top=Math.Min(BoxLevel(view,x-11,16,1,1),BoxLevel(view,x+11,16,1,1))-
                Math.Max(BoxLevel(view,x-5,16,1,1),BoxLevel(view,x+5,16,1,1));
            if(top<=bestContrast)continue;
            int bottom=Math.Min(BoxLevel(view,x-11,36,1,1),BoxLevel(view,x+11,36,1,1))-
                Math.Max(BoxLevel(view,x-6,36,1,1),BoxLevel(view,x+6,36,1,1));
            int contrast=Math.Min(top,bottom);
            if(contrast<=bestContrast)continue;
            int ink=0;
            for(int y=21;y<=35;y+=2)
                for(int dx=-6;dx<=6;dx+=2)
                {
                    byte* p=view.At(x+dx,y);
                    if(p[2]>120 && p[1]>95 && p[2]-p[0]>30 && p[1]-p[0]>15)ink++;
                }
            if(ink<5)continue;
            if(contrast>bestContrast){at=x;bestContrast=contrast;}
        }
        if(at==0)return key;
        int origin=at/2*2;
        key.BadgeX=origin;
        for(int row=0;row<8;row++)
            for(int col=0;col<8;col++)
            {
                byte* p=view.At(origin-7+2*col,20+2*row);
                if(p[2]>120 && p[1]>95 && p[2]-p[0]>30 && p[1]-p[0]>15)
                    key.Digit|=1UL<<(8*row+col);
            }
        for(int col=0;col<64;col++)
        {
            int x=origin-148+2*col;
            for(int y=16;y<=35;y++)
            {
                byte* p=view.At(x,y);
                if(!Red(p) || !Edge(view,x,y,p,36))continue;
                if(y<26)key.VictimUpper|=1UL<<col;
                else key.VictimLower|=1UL<<col;
            }
        }
        return key;
    }

    static unsafe void ReadFeed(View view,ref MpHudKillSample result)
    {
        int left=0,columns=0,anchor=0;
        for(int x=25;x<195;x++)
        {
            int strokes=0;
            for(int y=15;y<=37;y++)
            {
                byte* p=view.At(x,y);
                if(Warm(p) && Edge(view,x,y,p,62))strokes++;
            }
            left+=strokes;
            if(strokes>=2){columns++;if(x<49)anchor++;}
        }
        if(left<105 || columns<31 || anchor<5)return;

        int right=0;
        for(int x=190;x<490;x++)
        {
            int strokes=0;
            for(int y=16;y<=36;y++)
            {
                byte* p=view.At(x,y);
                if(Red(p) && Edge(view,x,y,p,36))strokes++;
            }
            right+=strokes;
            if(strokes<2 || x<220 || x>=476)continue;
            int bit=x-220;
            ulong mask=1UL<<(bit%64);
            if(bit<64)result.Name0|=mask;
            else if(bit<128)result.Name1|=mask;
            else if(bit<192)result.Name2|=mask;
            else result.Name3|=mask;
        }
        if(right<80)return;
        result.Own=true;
        result.RowKey=ReadRowKey(view);
        // A continuous high-chroma underlay is additional ownership evidence.
        // Plain or foreign rows still require an independently accepted X.
        for(int y=6;y<=14 && !result.Highlighted;y++)
        {
            int lit=0;
            for(int x=26;x<206;x++)
            {
                byte* p=view.At(x,y);
                if(p[1]>=120 && p[0]>=115 && p[1]-p[2]>=20 && p[0]-p[2]>=17)lit++;
            }
            result.Highlighted=lit>=100;
        }
        for(int x=136;x<522;x++)
            for(int y=23;y<=28;y++)
                if(SkullAt(view,x,y)){result.Skull=true;return;}
    }

    static unsafe int BoxLevel(View view,int x,int y,int halfWidth,int halfHeight)
    {
        int sum=0;
        for(int dy=-halfHeight;dy<=halfHeight;dy++)
            for(int dx=-halfWidth;dx<=halfWidth;dx++)sum+=Level(view.At(x+dx,y+dy));
        return sum/((2*halfWidth+1)*(2*halfHeight+1));
    }

    static readonly int[] RingX={-10,10,0,0,-7,7,-7,7},RingY={0,0,-10,10,-7,-7,7,7};

    static unsafe bool SkullAt(View view,int x,int y)
    {
        byte* forehead=view.At(x,y-5);
        if(forehead[1]<135 || forehead[0]<122 || Level(forehead)<151)return false;
        int top=BoxLevel(view,x,y-5,4,1),chin=BoxLevel(view,x,y+5,4,1);
        int eyes=(BoxLevel(view,x-3,y,1,1)+BoxLevel(view,x+3,y,1,1))/2;
        int contrast=Math.Min(top,chin)-eyes;
        if(top<149 || chin<126 || contrast<31)return false;
        int ring=0;
        for(int i=0;i<RingX.Length;i++)
        {
            int px=x+RingX[i],py=y+RingY[i],ink=0;
            for(int dy=-1;dy<=1;dy++)
                for(int dx=-1;dx<=1;dx++)if(Rim(view.At(px+dx,py+dy)))ink++;
            if(ink>=3)ring++;
        }
        if(ring<(contrast>=62?5:7))return false;
        int nearbyName=0;
        for(int dx=-52;dx<=-16;dx+=2)
            for(int dy=-8;dy<=7;dy+=2)
            {
                byte* p=view.At(x+dx,y+dy);
                if(Red(p) && Edge(view,x+dx,y+dy,p,36) && ++nearbyName>=8)return true;
            }
        return false;
    }

    static unsafe bool Yellow(byte* p)
    {return p[2]>=175 && p[1]>=140 && p[2]-p[1]<=75 && p[1]-p[0]>=72 && p[2]-p[0]>=110;}

    static unsafe int YellowCore(View view,int x,int y)
    {
        int count=0;
        for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++)if(Yellow(view.At(x+dx,y+dy)))count++;
        return count;
    }

    static unsafe void ReadScore(View view,ref MpHudKillSample result)
    {
        for(int y=35;y<=43;y++)
            for(int x=26;x<=87;x++)
            {
                if(!Yellow(view.At(x,y)))continue;
                if(YellowCore(view,x,y)<6)continue;
                for(int r=26;r>=Math.Max(8,result.ScoreRadius+2);r-=2)
                {
                    if(YellowCore(view,x-r,y)<6 || YellowCore(view,x+r,y)<6 ||
                       YellowCore(view,x,y-r)<6 || YellowCore(view,x,y+r)<6)continue;
                    int d=r;
                    int corner=Math.Max(Math.Max(YellowCore(view,x-d,y-d),YellowCore(view,x+d,y-d)),
                                        Math.Max(YellowCore(view,x-d,y+d),YellowCore(view,x+d,y+d)));
                    if(corner>=5)continue;
                    result.ScoreX=x;result.ScoreRadius=r;
                    break;
                }
            }
    }


}

sealed class MpHudKillLatch
{
    const int FeedMemoryMs=50000, FeedStabilityMs=34, AssociationMs=192;
    MpHudKillSample pendingRow,committedRow;
    int pendingAt,rowSeen,contextAt,lastPlayed,scoreAt,scoreLast,markerAt,headAt,softAt;
    int wideStart,wideSeen,wideSamples,scoreX,skullSamples;
    bool pending,committed,context,played,scorePending,scoreActive,marker,head,soft;
    public string Source {get;private set;}

    public void Reset()
    {
        pending=committed=context=played=scorePending=scoreActive=marker=head=soft=false;
        associateKey=reuseCountedRow=false;countedKey=candidateKey=new MpHudRowKey();
        textSamples=0;sameVictim=newBadgeEvidence=acceptedSinceKill=scoreRestarted=false;
        consumedText=textEnvelope=new MpHudKillSample();associatedBadge=new MpHudRowKey();
        playedKill=trackedKillRow=EndedLife=false;deathSamples=0;lastObserved=new MpHudKillSample();FreshSkull=false;wideSamples=skullSamples=0;
        evidenceCount=evidenceNext=afterSamples=0;CandidateEvidence=null;
        Source=null;
    }

    // The count badge may be unreadable while the victim text is still stable.
    // Only columns present throughout the association identify a consumed row.
    MpHudKillSample consumedText,textEnvelope;
    int textSamples,textSince,textSeen;
    bool sameVictim,acceptedSinceKill,scoreRestarted;
    void ObserveConsumedText(MpHudKillSample sample,int now)
    {
        sameVictim=false;
        if(!playedKill)return;
        if(unchecked(now-confirmedAt)<=AssociationMs)
        {
            if(!sample.Own)return;
            if(textSamples==0){textEnvelope=consumedText=sample;textSince=now;}
            else
            {
                consumedText.IntersectName(sample);
                textEnvelope.IncludeName(sample);
            }
            textSamples++;textSeen=now;
            return;
        }
        if(textSamples<2 || unchecked(textSeen-textSince)<FeedStabilityMs)return;
        if(unchecked(now-textSeen)>AssociationMs){textSamples=0;return;}
        if(!sample.Own)return;
        MpHudKillSample common=consumedText;
        common.IntersectName(sample);
        int core=consumedText.NameColumns();
        // Both the persistent strokes and the current text must support identity.
        int overlap=common.NameColumns();
        MpHudKillSample supported=sample;
        supported.IntersectName(textEnvelope);
        int columns=sample.NameColumns();
        // Reuse the existing row-key minimum and overlap. Require the common
        // strokes to cover at least one third of the current name as well.
        sameVictim=core>=8 && overlap*10>=core*7 && supported.NameColumns()*10>=columns*7 &&
            overlap*3>=columns;

        if(sameVictim)textSeen=now;
    }

    MpHudRowKey countedKey, candidateKey;
    int candidateSince, lastKeyMatch;
    bool associateKey, reuseCountedRow, newBadgeEvidence;
    MpHudRowKey associatedBadge;

    void ObserveCountedRow(MpHudKillSample sample,int now)
    {
        MpHudRowKey key=sample.RowKey;
        reuseCountedRow=false;newBadgeEvidence=false;
        if(!sample.Own)
        {
            countedKey=new MpHudRowKey();candidateKey=new MpHudRowKey();
            if(unchecked(now-confirmedAt)>AssociationMs)associateKey=false;
            return;
        }
        bool continuous=candidateKey.Matches(key);
        if(!continuous){candidateSince=now;candidateKey=key;}
        bool stable=continuous && unchecked(now-candidateSince)>=FeedStabilityMs;
        if(associateKey && unchecked(now-confirmedAt)>AssociationMs)associateKey=false;
        if(associateKey && stable)
        {
            associatedBadge=countedKey=key;lastKeyMatch=now;associateKey=false;
        }
        // The count may first become readable after the red cross is gone.
        // Bind it only while the independently matched victim text is visible.
        if(associatedBadge.BadgeX==0 && sameVictim && stable)associatedBadge=key;
        newBadgeEvidence=associatedBadge.BadgeX!=0 && key.BadgeX!=0 &&
            (stable && !associatedBadge.Matches(key) ||
             scoreRestarted && Math.Abs(associatedBadge.BadgeX-key.BadgeX)>2);
        if(countedKey.Matches(key))
        {
            lastKeyMatch=now;reuseCountedRow=stable;
        }
        else if(stable || unchecked(now-lastKeyMatch)>AssociationMs)
            countedKey=new MpHudRowKey();
    }

    bool playedKill,trackedKillRow;
    int confirmedAt,matchedAt,deathSamples;
    MpHudKillSample lastObserved,playedRow;
    public bool EndedLife {get;private set;}
    public void NoteConfirmedKill(int now)
    {
        countedKey=new MpHudRowKey();associateKey=true;reuseCountedRow=false;
        textSamples=0;sameVictim=newBadgeEvidence=acceptedSinceKill=scoreRestarted=false;
        consumedText=textEnvelope=new MpHudKillSample();associatedBadge=new MpHudRowKey();
        confirmedAt=now;playedKill=true;deathSamples=0;EndedLife=false;
        trackedKillRow=lastObserved.Own;
        if(trackedKillRow){playedRow=lastObserved;matchedAt=now;}
    }
    void TrackKillRow(MpHudKillSample sample,int now)
    {
        lastObserved=sample;
        if(sample.Defeated)
        {
            if(deathSamples==0)
                trackedKillRow=trackedKillRow && unchecked(now-matchedAt)<=AssociationMs;
            if(deathSamples<2)deathSamples++;
            EndedLife=trackedKillRow && deathSamples>=2;
            return;
        }
        deathSamples=0;EndedLife=false;
        if(sample.Own && playedKill && unchecked(now-confirmedAt)<=AssociationMs)
        {playedRow=sample;trackedKillRow=true;matchedAt=now;}
        else if(trackedKillRow && sample.Own && sample.Similar(playedRow))
            matchedAt=now;
        else if(trackedKillRow && unchecked(now-matchedAt)>AssociationMs)
            trackedKillRow=false;
    }
    struct HudEvidence
    {
        public int Tick, Badge, Score, MarkerFlags;
        public ulong Digit, Name0, Name1, Name2, Name3;
        public override string ToString()
        {
            return Tick+"/"+Badge+"/"+Digit.ToString("X")+"/"+Score+"/"+MarkerFlags+"/"+
                Name0.ToString("X")+"."+Name1.ToString("X")+"."+Name2.ToString("X")+"."+Name3.ToString("X");
        }
    }
    readonly HudEvidence[] evidence=new HudEvidence[8];
    int evidenceNext,evidenceCount,afterSamples;
    public string CandidateEvidence {get;private set;}
    string EvidenceHistory()
    {
        var text=new StringBuilder();
        for(int i=0;i<evidenceCount;i++)
        {
            if(i!=0)text.Append(' ');
            text.Append(evidence[(evidenceNext+evidence.Length-evidenceCount+i)%evidence.Length].ToString());
        }
        return text.ToString();
    }
    void RecordEvidence(MpHudKillSample sample,int now,bool markerAccepted,bool softCross,bool wideShape)
    {
        CandidateEvidence=null;
        var entry=new HudEvidence{Tick=now,Badge=sample.RowKey.BadgeX,Digit=sample.RowKey.Digit,
            Score=sample.ScoreX,MarkerFlags=(sample.Own?1:0)|(markerAccepted?2:0)|(softCross?4:0)|(wideShape?8:0),
            Name0=sample.Name0,Name1=sample.Name1,Name2=sample.Name2,Name3=sample.Name3};
        evidence[evidenceNext]=entry;evidenceNext=(evidenceNext+1)%evidence.Length;
        if(evidenceCount<evidence.Length)evidenceCount++;
        if(afterSamples>0 && --afterSamples==0)CandidateEvidence="候选后采样="+EvidenceHistory();
    }
    public bool FreshSkull {get;private set;}
    public bool ScorePending {get{return scorePending;}}

    public int Observe(MpHudKillSample sample,int now,bool markerAccepted,bool markerHead,bool softCross,bool wideShape)
    {
        RecordEvidence(sample,now,markerAccepted,softCross,wideShape);
        TrackKillRow(sample,now);
        ObserveConsumedText(sample,now);
        ObserveCountedRow(sample,now);
        if(sample.Own && (sample.ScoreX!=0 || scorePending || sample.Highlighted || context && unchecked(now-contextAt)<=FeedMemoryMs))
        {
            rowSeen=now;
            if(!pending || !sample.Similar(pendingRow))
            {pendingRow=sample;pendingAt=now;pending=true;skullSamples=0;}
            if(sample.Skull)skullSamples++;
            else skullSamples=0;
        }
        else if(pending && unchecked(now-rowSeen)>100)
        {pending=false;}
        if(committed && unchecked(now-rowSeen)>900)committed=false;

        bool stable=pending && sample.Own && unchecked(now-pendingAt)>=FeedStabilityMs;
        if(stable && (sample.ScoreX!=0 || scorePending || sample.Highlighted)){contextAt=now;context=true;}

        if(sample.ScoreX!=0)
        {
            // A new score after the previous score has cleared can corroborate
            // a changed row even during the transition into its new badge.
            if(playedKill && unchecked(scoreLast-confirmedAt)>=0 && unchecked(now-scoreLast)>AssociationMs)
                scoreRestarted=true;
            if(!scorePending && (!scoreActive || sample.ScoreX+13<=scoreX))
            {scoreAt=now;scorePending=true;wideSamples=0;}
            scoreActive=true;scoreLast=now;scoreX=sample.ScoreX;
        }
        else if(scoreActive && unchecked(now-scoreLast)>60)scoreActive=false;
        if(scorePending && unchecked(now-scoreAt)>AssociationMs)scorePending=false;

        if(markerAccepted){acceptedSinceKill=true;markerAt=now;marker=true;}
        if(markerHead){headAt=now;head=true;}
        if(softCross){softAt=now;soft=true;}
        if(wideShape && scorePending)
        {
            if(wideSamples==0 || unchecked(now-wideSeen)>58){wideSamples=0;wideStart=now;}
            wideSeen=now;wideSamples++;
        }
        bool recentMarker=marker && unchecked(now-markerAt)<=AssociationMs;
        bool recentHead=head && unchecked(now-headAt)<=AssociationMs;
        bool recentSoft=soft && unchecked(now-softAt)<=155;
        bool recentWide=wideSamples!=0 && unchecked(now-wideSeen)<=115;
        bool cross=recentMarker || recentSoft || recentWide;
        FreshSkull=sample.Own && sample.Skull && skullSamples>=2 && pending && unchecked(now-pendingAt)<=AssociationMs && (!committed || !sample.Similar(committedRow));
        bool recentlyPlayed=played && unchecked(now-lastPlayed)<AssociationMs;
        bool newRow=stable && (!committed || !pendingRow.Similar(committedRow));
        // The new row slides across the preceding one. Give a clear long X
        // time to acquire its skull before committing it as a body kill.
        bool settledType=sample.Skull?skullSamples>=2:(!recentWide || unchecked(now-pendingAt)>=75);
        if(newRow && cross && scorePending && settledType)
        {
            committedRow=pendingRow;
            committed=true;
            if(recentlyPlayed)return 0;
            return Fire(now,sample.Skull,"本人击杀栏");
        }

        // Practice or an unrecognized feed layout keeps the reticle-only path.
        if(!pending && (!context || unchecked(now-contextAt)>FeedMemoryMs))
            return markerAccepted?Fire(now,markerHead,"准星"):0;

        // A streak banner can temporarily replace the personal feed. In that
        // case a new score plus and a sustained long X can confirm a headshot.
        bool wideHead=wideSamples>=3 && unchecked(wideSeen-wideStart)>=60 && unchecked(now-wideSeen)<=68;
        if(EndedLife){scorePending=false;wideSamples=0;}
        if(scorePending && (recentMarker || recentWide) && !recentlyPlayed && unchecked(now-scoreAt)>=100)
        {
            bool isHead=recentHead || wideHead;
            if(sample.Own)isHead=sample.Skull && (skullSamples>=2 || isHead);
            return Fire(now,isHead,"本次得分和准星");
        }
        return 0;
    }

    int Fire(int now,bool isHead,string source)
    {
        marker=scorePending=head=soft=false;
        wideSamples=0;
        Source=source;
        bool independentMarker=unchecked(markerAt-confirmedAt)>AssociationMs &&
            unchecked(now-markerAt)<=AssociationMs && acceptedSinceKill;
        if(source=="本人击杀栏" || source=="本次得分和准星")
        {
            bool duplicateText=sameVictim && !newBadgeEvidence && !independentMarker && (source=="本人击杀栏" || source=="本次得分和准星");
            bool blocked=duplicateText || reuseCountedRow;
            string reason=reuseCountedRow?"已播计数行":duplicateText?"已播目标字形":
                independentMarker?"独立准星候选":newBadgeEvidence?"新行或计数证据":"无已播行匹配";
            CandidateEvidence=source+" "+(blocked?"拒绝":"送交红叉优先判定")+" 原因="+reason+
                " 已播字形列="+consumedText.NameColumns()+" 关联采样="+textSamples+
                " 上次确认="+confirmedAt+" 候选采样="+EvidenceHistory();
            afterSamples=2;
            if(blocked)return 0;
        }
        played=true;lastPlayed=now;
        return isHead?2:1;
    }
}

// Four radial profiles: compact body/head, then tilted body/head. Each row
// samples five transverse positions every two reference pixels. Coefficients
// come from median onset-minus-background crops, pooled across the four arms.
static class ReticleGeometry
{
    static readonly short[][] Profiles = {
        new short[] {
            7,-22,41,-2,-24,-2,24,39,-25,-37,3,6,15,0,-24,31,23,46,-35,
            -66,77,59,68,-98,-105,-75,20,154,22,-122,-69,54,220,-64,-142,-87,39,194,
            -18,-127,-153,80,255,22,-204,-119,77,260,2,-220,-118,114,266,-46,-216,-157,52,
            229,29,-152,-201,100,220,83,-201,-120,82,128,22,-113,-112,41,93,50,-71,-12,
            -7,34,31,-45,17,29,-14,-21,-11,22,19,2,-24,-18,7,7,1,-7,-7
        },
        new short[] {
            56,-4,-3,-12,-37,53,72,65,-75,-116,103,112,95,-124,-186,16,131,99,-88,
            -158,-2,77,123,-57,-142,13,101,85,-67,-132,24,84,96,-78,-126,47,92,102,
            -89,-152,43,103,105,-95,-156,25,142,123,-107,-182,10,162,128,-104,-197,-52,192,
            100,-63,-177,-85,146,125,-26,-160,-34,146,85,-66,-131,-46,111,120,-65,-121,-79,
            164,134,-93,-126,-67,74,159,-52,-114,-16,63,97,-60,-84,33,33,52,-59,-59
        },
        new short[] {
            0,-24,12,0,12,-3,-12,-8,5,19,-15,-19,-5,20,19,3,20,0,-11,
            -11,3,10,-2,-4,-7,-4,5,10,1,-12,29,0,15,-17,-27,33,47,17,
            -47,-50,113,51,49,-109,-104,92,94,39,-104,-121,112,164,34,-142,-168,116,178,
            -6,-120,-168,235,126,-44,-131,-186,198,148,69,-189,-227,194,166,50,-200,-210,188,
            181,-9,-162,-198,130,206,-36,-137,-163,80,148,-4,-106,-118,13,13,7,-15,-17
        },
        new short[] {
            -7,1,-1,-7,14,-9,1,4,2,3,-11,2,1,9,-1,9,-9,3,4,
            -7,46,25,-5,-32,-35,66,64,48,-92,-85,99,120,38,-120,-136,133,149,18,
            -133,-167,115,126,17,-118,-139,123,137,26,-134,-151,127,100,35,-117,-144,130,124,
            24,-123,-155,146,153,33,-151,-181,163,134,27,-160,-165,183,164,-38,-151,-158,163,
            151,-36,-128,-150,164,146,-60,-119,-131,121,108,-35,-95,-99,79,79,-18,-71,-71
        }
    };
    static readonly int[] CoreThreshold=new int[4],CoreCount=new int[4];
    const int Samples=95;
    static readonly int[,] SampleX=new int[8,Samples],SampleY=new int[8,Samples];
    static ReticleGeometry()
    {
        for(int k=0;k<4;k++)
        {
            int peak=0;
            foreach(short v in Profiles[k])peak=Math.Max(peak,(int)v);
            CoreThreshold[k]=(peak+1)/2;
            foreach(short v in Profiles[k])if(v>=CoreThreshold[k])CoreCount[k]++;
        }
        for(int i=0;i<Samples;i++)
        {
            double r=6+2*(i/5),side=-6+3*(i%5);
            int x=(int)Math.Round(44.5+r-side/2), y=(int)Math.Round(44.5+r+side/2);
            for(int arm=0;arm<4;arm++)
            {
                SampleX[arm,i]=Clip(x);SampleY[arm,i]=Clip(y);
                SampleX[arm+4,i]=Clip(89-x);SampleY[arm+4,i]=Clip(y);
                int previous=x;x=89-y;y=previous;
            }
        }
    }
    static int Clip(int n){return Math.Max(0,Math.Min(89,n));}

    // Compare a stroke to its own flanks. A pale hit marker over a red wall
    // brightens green and blue while losing red chroma along the stroke.
    static readonly Point[,,,] ContrastSamples=MakeContrastSamples();
    static Point[,,,] MakeContrastSamples()
    {
        int[] offsets={-6,-5,5,6,-2,-1,0,1,2};
        var points=new Point[7,4,40,offsets.Length];
        for(int tilt=0;tilt<7;tilt++)
        for(int arm=0;arm<4;arm++)
        {
            double angle=(45+90*arm+4*(tilt-3))*Math.PI/180;
            double dx=Math.Cos(angle),dy=Math.Sin(angle);
            for(int i=0;i<40;i++)
            for(int s=0;s<offsets.Length;s++)
            {
                double radius=(3+i)*Math.Sqrt(2);
                int x=Clip((int)Math.Round(44.5+dx*radius-dy*offsets[s]));
                int y=Clip((int)Math.Round(44.5+dy*radius+dx*offsets[s]));
                points[tilt,arm,i,s]=new Point(2*x+1,2*y+1);
            }
        }
        return points;
    }

    static unsafe bool PaleStrokeOnRed(BitmapData data,int width,int height)
    {
        bool paleCross=false;
        for(int tilt=0;tilt<7;tilt++)
        {
            int paleArms=0,redArms=0;
            for(int arm=0;arm<4;arm++)
            {
                int paleRadii=0,redRadii=0;
                for(int i=0;i<16;i++)
                {
                    int flankR=0,flankG=0,flankB=0,flankChroma=0;
                    for(int s=0;s<4;s++)
                    {
                        Point at=ContrastSamples[tilt,arm,7+2*i,s];
                        byte* p=(byte*)data.Scan0+(at.Y*height/180)*data.Stride+(at.X*width/180)*3;
                        flankB+=p[0];flankG+=p[1];flankR+=p[2];
                        flankChroma+=p[2]-Math.Max(p[1],p[0]);
                    }
                    bool pale=false,red=false;
                    for(int s=4;s<9;s++)
                    {
                        Point at=ContrastSamples[tilt,arm,7+2*i,s];
                        byte* p=(byte*)data.Scan0+(at.Y*height/180)*data.Stride+(at.X*width/180)*3;
                        int chroma=4*(p[2]-Math.Max(p[1],p[0]))-flankChroma;
                        const int contrast=4*12; // Four flank samples in the sums above.
                        pale|=chroma<=-contrast && 4*p[1]-flankG>=contrast && 4*p[0]-flankB>=contrast;
                        red|=chroma>=contrast && 4*p[2]-flankR>=contrast;
                    }
                    if(pale)paleRadii++;
                    if(red)redRadii++;
                }
                if(paleRadii>=4)paleArms++;
                if(redRadii>=4)redArms++;
            }
            if(redArms>=3)return false;
            paleCross|=paleArms>=3;
        }
        return paleCross;
    }


    public static unsafe bool HasNeutralMarker(Bitmap image)
    {
        if(image==null || image.Width<40 || image.Height<40)return false;
        int width=image.Width,height=image.Height;
        var data=image.LockBits(new Rectangle(0,0,width,height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            for(int tilt=0;tilt<7;tilt++)
            {
                int arms=0;
                for(int arm=0;arm<4;arm++)
                {
                    int radii=0;
                    for(int i=0;i<16;i++)
                    {
                        int bgG=0,bgB=0;
                        for(int s=0;s<4;s++)
                        {
                            Point at=ContrastSamples[tilt,arm,7+2*i,s];
                            byte* p=(byte*)data.Scan0+(at.Y*height/180)*data.Stride+(at.X*width/180)*3;
                            bgG+=p[1];bgB+=p[0];
                        }
                        for(int s=4;s<9;s++)
                        {
                            Point at=ContrastSamples[tilt,arm,7+2*i,s];
                            byte* p=(byte*)data.Scan0+(at.Y*height/180)*data.Stride+(at.X*width/180)*3;
                            if(p[1]>=96 && p[0]>=96 && p[2]-Math.Max(p[1],p[0])<32 &&
                                4*p[1]-bgG>=4*64 && 4*p[0]-bgB>=4*64)
                            {radii++;break;}
                        }
                        if(radii>=4)break;
                    }
                    if(radii>=4)arms++;
                }
                if(arms>=3)return true;
            }
            return false;
        }
        finally{image.UnlockBits(data);}
    }


    public static int ResolveType(int confirmed,int profile,bool freshSkull)
    {
        if(confirmed==0 || profile==0 || confirmed==profile)return confirmed;
        return freshSkull?2:1;
    }

    public static int RefineConfirmedType(Bitmap image,int original)
    {
        var rect=new Rectangle(Point.Empty,image.Size);
        var pixels=image.LockBits(rect,ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try{return StrokeType(pixels,image.Width,image.Height,original);}
        finally{image.UnlockBits(pixels);}
    }

    static unsafe int StrokeType(BitmapData data,int width,int height,int original)
    {
        // Use the middle two arms at each radius so one muzzle flash or one
        // hidden arm cannot set the length of the cross.
        int* best=stackalloc int[40];
        int* line=stackalloc int[40];
        int* smooth=stackalloc int[40];
        int bestSupport=0;
        for(int tilt=0;tilt<7;tilt++)
        {
            int support=0;
            for(int radius=0;radius<40;radius++)
            {
                int total=0,low=101,high=0;
                for(int arm=0;arm<4;arm++)
                {
                    int bgR=0,bgChroma=0;
                    for(int s=0;s<4;s++)
                    {
                        Point at=ContrastSamples[tilt,arm,radius,s];
                        byte* p=(byte*)data.Scan0+(at.Y*height/180)*data.Stride+(at.X*width/180)*3;
                        bgR+=p[2];bgChroma+=p[2]-Math.Max(p[1],p[0]);
                    }
                    int strength=0;
                    for(int s=4;s<9;s++)
                    {
                        Point at=ContrastSamples[tilt,arm,radius,s];
                        byte* p=(byte*)data.Scan0+(at.Y*height/180)*data.Stride+(at.X*width/180)*3;
                        int chroma=4*(p[2]-Math.Max(p[1],p[0]))-bgChroma;
                        strength=Math.Max(strength,Math.Min(4*p[2]-bgR,chroma)/4);
                    }
                    strength=Math.Min(strength,100);
                    total+=strength;low=Math.Min(low,strength);high=Math.Max(high,strength);
                }
                line[radius]=(total-low-high)/2;
                if(radius>=10 && radius<28)support+=line[radius];
            }
            if(support<=bestSupport)continue;
            bestSupport=support;
            for(int i=0;i<40;i++)best[i]=line[i];
        }
        if(bestSupport==0)return original;
        int peak=0;
        for(int i=0;i<40;i++)
        {
            smooth[i]=(best[i]+(i>0?best[i-1]:0)+(i+1<40?best[i+1]:0))/3;
            if(i>=4 && i<37)peak=Math.Max(peak,smooth[i]);
        }
        if(peak<24)return original;
        int minimum=Math.Max(8,peak/3);
        int run=0,length=0,end=-1;
        for(int i=0;i<40;i++)
        {
            bool inside=smooth[i]>=minimum ||
                (i>0 && i+1<40 && smooth[i-1]>=minimum && smooth[i+1]>=minimum);
            run=inside?run+1:0;
            if(run>length){length=run;end=i;}
        }
        if(length>=30)return 2;
        // A stroke cut off by the capture boundary is only a lower bound.
        int first=end-length+1;
        if(length>=16 && length<=23 && first+3>=15 && end+3<=39)return 1;
        return original;
    }


    public static unsafe int Classify(Bitmap image,out bool colorCross,out int profileType,out double bodyFit,out double headFit)
    {
        profileType=0;bodyFit=headFit=0;
        colorCross=false;
        if(image==null || image.Width<40 || image.Height<40)return 0;
        int w=image.Width,h=image.Height;
        var data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            double* best=stackalloc double[2];best[0]=best[1]=0;
            Match(data,w,h,0,0,best,ref colorCross);
            if(colorCross && (Math.Max(best[0],best[1])<.75 || Math.Abs(best[0]-best[1])<.07))
            {
                Match(data,w,h,0,2,best,ref colorCross);
                Match(data,w,h,0,-2,best,ref colorCross);
                Match(data,w,h,2,0,best,ref colorCross);
                Match(data,w,h,-2,0,best,ref colorCross);
            }
            if(colorCross && PaleStrokeOnRed(data,w,h))
            {
                colorCross=false;
                return 0;
            }
            bodyFit=best[0];headFit=best[1];
            int winner=best[1]>best[0]?1:0;
            if(best[winner]<.59 || best[winner]-best[1-winner]<.032)return 0;
            profileType=winner+1;
            return StrokeType(data,w,h,profileType);
        }
        finally{image.UnlockBits(data);}
    }
    static unsafe void Match(BitmapData data,int w,int h,int ox,int oy,double* best,ref bool colorCross)
    {
        int* dots=stackalloc int[4];int* band=stackalloc int[5];
        int* inner=stackalloc int[4];int* outer=stackalloc int[4];
        int* core=stackalloc int[16];
        int* pink=stackalloc int[4];
        double* corr=stackalloc double[16];
        for(int mirror=0;mirror<2;mirror++)
        {
            for(int cell=0;cell<16;cell++)core[cell]=0;
            for(int arm=0;arm<4;arm++)
            {
                int index=4*mirror+arm,energy=0;pink[arm]=inner[arm]=outer[arm]=0;
                for(int shape=0;shape<4;shape++)dots[shape]=0;
                for(int i=0;i<Samples;i+=5)
                {
                    int sum=0;bool colored=false;
                    for(int j=0;j<5;j++)
                    {
                        int x=(2*Clip(SampleX[index,i+j]+ox)+1)*w/180,y=(2*Clip(SampleY[index,i+j]+oy)+1)*h/180;
                        byte* p=(byte*)data.Scan0+y*data.Stride+x*3;
                        int red=Math.Min(p[2]-p[1],p[2]-p[0]+5);
                        if(j>0 && j<4 && red>=39 && p[2]>=110 && p[1]-p[0]<=34)colored=true;
                        if(red>=38 && p[2]>=130 && p[1]-p[0]<=26)
                            for(int k=0;k<4;k++)
                                if(Profiles[k][i+j]>=CoreThreshold[k])core[4*k+arm]++;
                        band[j]=Math.Max(0,Math.Min(190,red));sum+=band[j];
                    }
                    if(colored)pink[arm]++;
                    int stripe=Math.Max(0,Math.Max(band[0],Math.Max(band[1],band[2]))-band[4]);
                    if(i>=25 && i<=35)inner[arm]+=stripe;
                    if(i>=50 && i<=70)outer[arm]+=stripe;
                    // Remove the local background separately at every radius.
                    for(int j=0;j<5;j++)
                    {
                        int value=band[j]-(sum+2)/5;
                        energy+=value*value;
                        for(int k=0;k<4;k++)dots[k]+=value*Profiles[k][i+j];
                    }
                }
                double norm=1000*Math.Max(45,Math.Sqrt(energy));
                for(int k=0;k<4;k++)corr[k*4+arm]=dots[k]/norm;
            }
            int coloredArms=0;
            for(int arm=0;arm<4;arm++)if(pink[arm]>=6)coloredArms++;
            if(coloredArms<3)continue;

            for(int k=0;k<4;k++)
            {
                int verified=0;
                for(int arm=0;arm<4;arm++)
                    if(3*core[4*k+arm]>=CoreCount[k])verified++;
                if(verified<3)continue;
                colorCross=true;
                double total=0,weakest=2,second=2;
                for(int j=0;j<4;j++)
                {
                    double c=corr[k*4+j];total+=c;
                    if(c<weakest){second=weakest;weakest=c;}else second=Math.Min(second,c);
                }
                double fit=(total-weakest)/3;
                if(k>=2 && fit>=.64)
                {
                    // Tilted shapes share their outer strokes. Compare the
                    // inner extension to the shaft within each individual arm.
                    int shortArms=0,longArms=0;
                    for(int arm=0;arm<4;arm++)
                    {
                        if(outer[arm]<100)continue;
                        int relative=500*inner[arm]/(3*outer[arm]);
                        if(relative<42)shortArms++;
                        if(relative>58)longArms++;
                    }
                    if(shortArms>=3)fit+=k==2?.08:-.05;
                    if(longArms>=3)fit+=k==3?.08:-.05;
                }
                if(second>=.41)best[k%2]=Math.Max(best[k%2],fit);
            }
        }
    }
}

sealed class ReticlePriority
{
    int kind,since,seen,lastFire,fallback,fallbackAt;
    bool fired,latched,started;
    int startAt,lastColor;
    bool sawColor;
    public string Source {get;private set;}
    string fallbackSource;
    int neutralSamples,neutralAt,lastShapeAt,previousSampleAt;
    bool hadShape;
    bool separated;
    public void DiscardScoreCandidate()
    {
        if(fallbackSource=="本次得分和准星")fallback=0;
    }
    public bool CheckNeutral(int now){return fired && !separated && unchecked(now-lastFire)<=400;}
    public void Reset(){kind=fallback=neutralSamples=0;hadShape=separated=false;fired=latched=started=sawColor=false;Source=null;}
    public int Observe(int shape,int now,int other,string source,int specialized,bool visible,bool neutral=false)
    {
        return Decide(shape,now,other,source,specialized,visible,neutral,false);
    }
    public int ObserveBattle(int shape,int now,bool feed,int specialized,bool visible,bool neutral)
    {
        if(!feed)fallback=0;
        return Decide(shape,now,feed?1:0,"本人淘汰栏",specialized,visible,neutral,true);
    }
    int Decide(int shape,int now,int other,string source,int specialized,bool visible,bool neutral,bool confirmedBattleFeed)
    {
        bool sampledContinuously=started && unchecked(now-previousSampleAt)<=64;
        previousSampleAt=now;
        if(!sampledContinuously)hadShape=false;
        if(neutral)
        {
            if(neutralSamples!=0 && unchecked(now-neutralAt)>64)neutralSamples=0;
            neutralAt=now;
            if(++neutralSamples>=2)separated=true;
        }
        else neutralSamples=0;
        if(!started){started=true;startAt=now;}
        if(visible){sawColor=true;lastColor=now;}
        if(!confirmedBattleFeed && (!sawColor || unchecked(now-lastColor)>170))other=0;
        if(latched && unchecked(now-seen)>155)latched=false;
        if(latched && visible && unchecked(now-lastFire)<400)seen=now;
        if(shape!=0 || specialized!=0) 
        {
            if(shape!=0)
            {
                if(latched && hadShape && unchecked(now-lastShapeAt)>155 && unchecked(now-lastFire)>=240)
                    separated=true;
                lastShapeAt=now;hadShape=true;
            }
            if(shape!=kind || unchecked(now-seen)>64){kind=shape;since=now;}
            seen=now;
        }
        if(unchecked(now-startAt)<120){latched=shape!=0;return 0;}
        if(latched || fired && unchecked(now-lastFire)<240)
        {
            fallback=0;
            // Only a separately confirmed red X may cross this guard. A HUD
            // proposal or a momentary loss of the previous X cannot reopen it.
            if(separated && shape!=0 && unchecked(now-since)>=12)
                return Finish(shape,now,"红叉形状");
            if(!separated)kind=0;
            return 0;
        }
        if(specialized!=0)return Finish(specialized,now,"准星红叉");
        // 低延迟快路径：红叉确认与其他通道同帧一致、且红叉形状已识别出普通/爆头轮廓时立即判定，
        // 不再等 12ms 的轮廓稳定窗口（未同时满足时仍走原来的稳定窗口，准确率逻辑不变）。
        if(other!=0 && shape!=0)return Finish(shape,now,"红叉形状");
        if(other!=0 && fallback==0){fallback=other;fallbackAt=now;fallbackSource=source;}
        if(shape!=0 && unchecked(now-since)>=12)return Finish(shape,now,"红叉形状");
        if(confirmedBattleFeed && shape!=0)return 0;
        if(fallback!=0 && unchecked(now-fallbackAt)>=90)return Finish(fallback,now,fallbackSource);
        return 0;
    }
    int Finish(int choice,int now,string source)
    {if(unchecked(now-lastShapeAt)>155)hadShape=false;neutralSamples=0;separated=false;Source=source;lastFire=now;seen=now;fired=latched=true;fallback=kind=0;return choice;}
}

static class HeadshotMarkerVision
{
    // Distances are in the existing 120 x 120 normalized center capture.
    // A lethal headshot has four colored strokes continuing toward the reticle.
    // The ordinary X leaves the inner sampling band empty.
    static unsafe int Bias(byte* p)
    {
        return Math.Min(p[2] - p[1], p[2] - p[0] + 9);
    }

    static unsafe byte* Pixel(byte* pixels, int stride, int width, int height, int x, int y)
    {
        if (width != 120) x = (x * width + 60) / 120;
        if ((uint)y >= 120) y = Math.Max(0,Math.Min(119,y));
        if (height != 120) y = Math.Min(height-1,(y * height + 60) / 120);
        return pixels + y * stride + x * 3;
    }

    // Score a scan across one diagonal stroke against the local color on its
    // two sides. Two colored pixels avoid single-pixel codec and muzzle noise.
    static unsafe int Stroke(byte* pixels, int stride, int width, int height, int x, int y, bool bothSides=false, int halfWidth=4)
    {
        int best = -90, second = -90;
        for (int offset = -halfWidth; offset <= halfWidth; offset++)
        {
            byte* p = Pixel(pixels, stride, width, height, x, y + offset);
            if (p[2] < 95 || p[2] - p[1] < 32 || p[2] - p[0] < 21) continue;
            if (bothSides && (p[1]-p[0]>48 || 2*(p[1]-p[0])>p[2]-p[1]+55)) continue;
            int bias = Bias(p);
            if (bias >= best) { second = best; best = bias; }
            else if (bias > second) second = bias;
        }
        if (second < 34) return 0;

        int left = 0, right = 0;
        for (int offset = 6; offset <= 10; offset += 2)
        {
            left += Bias(Pixel(pixels, stride, width, height, x, y - offset));
            right += Bias(Pixel(pixels, stride, width, height, x, y + offset));
        }
        return 3 * second - (bothSides ? Math.Max(left, right) : Math.Min(left, right));
    }

    public static bool Marker(Bitmap image)
    {
        bool mintSight;
        return Scan(image,out mintSight);
    }

    public static unsafe bool Scan(Bitmap image,out bool mintSight)
    {
        mintSight=false;
        if (image == null || image.Width < 40 || image.Height < 40) return false;
        int width = image.Width, height = image.Height;
        var data = image.LockBits(new Rectangle(0, 0, width, height),
                                  ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            byte* pixels = (byte*)data.Scan0;
            mintSight=HasMintSight(pixels,data.Stride,width,height);
            int strongInner = 0;
            for (int arm = 0; arm < 4; arm++)
            {
                int dx = (arm & 1) == 0 ? -1 : 1;
                int dy = arm < 2 ? -1 : 1;
                int supported = 0;
                for (int radius = 10; radius <= 17; radius++)
                {
                    int contrast = Stroke(pixels, data.Stride, width, height,
                                          60 + dx * radius, 60 + dy * radius);
                    if (contrast >= 3 * 16) supported++;
                    if (contrast >= 3 * 28) strongInner++;
                }
                if (supported < 5) return false;
            }
            if (strongInner < 20) return false;
            // Permit one partially obscured outer arm when the four inner
            // strokes are exceptionally clear.
            int required = strongInner >= 26 ? 3 : 4, outerArms = 0, longArms = 0;
            for (int arm = 0; arm < 4; arm++)
            {
                int dx = (arm & 1) == 0 ? -1 : 1;
                int dy = arm < 2 ? -1 : 1;
                int supported = 0;
                for (int radius = 19; radius <= 38; radius++)
                {
                    if (Stroke(pixels, data.Stride, width, height,
                               60 + dx * radius, 60 + dy * radius) >= 3 * 16) supported++;
                    if (supported >= 10) break;
                }
                if (supported >= 5) outerArms++;
                if (supported >= 10) longArms++;
                // A broad red light over the reticle can cover the inner samples.
                // Two longer outer strokes make the red X distinguishable there.
                if (outerArms >= required && longArms >= 2) return HasOutlinedOuterArms(pixels,data.Stride,width,height);
                if (outerArms + 3 - arm < required || longArms + 3 - arm < 2) return false;
            }
            return false;
        }
        finally { image.UnlockBits(data); }
    }

    // A red surface with white lettering can look redder than one flank.
    // Require an actual narrow red line against both sides on three arms.
    static unsafe bool HasOutlinedOuterArms(byte* pixels,int stride,int width,int height)
    {
        int confirmed=0;
        for(int arm=0;arm<4;arm++)
        {
            int dx=(arm&1)==0?-1:1,dy=arm<2?-1:1;
            int supported=0;
            for(int radius=12;radius<=38;radius++)
                if(Stroke(pixels,stride,width,height,60+dx*radius,60+dy*radius,true)>=50 && ++supported>=6)
                {
                    if(++confirmed>=3)return true;
                    break;
                }
            if(confirmed+3-arm<3)return false;
        }
        return false;
    }

    // Offline evidence only. Apply the existing two-flank outline measurement
    // independently to all four arms, using the shared reticle center.
    public static unsafe int[] MeasureSightArms(Bitmap image)
    {
        int[] support=new int[4];
        var bits=image.LockBits(new Rectangle(Point.Empty,image.Size),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            for(int arm=0;arm<4;arm++)
            {
                int dx=(arm&1)==0?-1:1,dy=arm<2?-1:1;
                for(int radius=12;radius<=38;radius++)
                    if(Stroke((byte*)bits.Scan0,bits.Stride,image.Width,image.Height,
                        60+dx*radius,60+dy*radius,true)>=50)support[arm]++;
            }
        }
        finally{image.UnlockBits(bits);}
        return support;
    }
    static unsafe bool HasMintSight(byte* pixels,int stride,int width,int height)
    {
        int dot=0;
        for(int y=56;y<=64;y++)
            for(int x=56;x<=64;x++)
            {
                byte* p=Pixel(pixels,stride,width,height,x,y);
                if(IsMintPixel(p) && ++dot>=7)return true;
            }
        return false;
    }

    static unsafe bool IsMintPixel(byte* pixel)
    {
        int b=pixel[0],g=pixel[1],r=pixel[2];
        return g>=178 && g-r>=34 && g-b<=65 && b-r>=16;
    }

    static unsafe bool HasDisplacedMintSight(byte* pixels,int stride,int width,int height)
    {
        // The localized dot follows recoil, while the X stays at screen center.
        for(int y=38;y<=82;y+=2)
            for(int x=50;x<=70;x+=2)
            {
                if(!IsMintPixel(Pixel(pixels,stride,width,height,x,y)))continue;
                int core=0;
                for(int dy=-1;dy<=1;dy++)
                    for(int dx=-1;dx<=1;dx++)
                        if(IsMintPixel(Pixel(pixels,stride,width,height,x+dx,y+dy)))core++;
                if(core<7)continue;
                if(!IsMintPixel(Pixel(pixels,stride,width,height,x,y-6)) &&
                   !IsMintPixel(Pixel(pixels,stride,width,height,x,y+6)))return true;
            }
        return false;
    }

    // A wide X can miss the ordinary detector's fixed center bands. Confirm
    // narrow red strokes on both flanks before it may independently fire.
    public static unsafe bool OutlinedWideMarker(Bitmap image,bool recentMintSight)
    {
        if (image == null || image.Width < 40 || image.Height < 40) return false;
        int width=image.Width,height=image.Height;
        var data=image.LockBits(new Rectangle(0,0,width,height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
        try
        {
            byte* pixels=(byte*)data.Scan0;
            if(!recentMintSight && !HasDisplacedMintSight(pixels,data.Stride,width,height))return false;
            int compactArms=0;
            for(int arm=0;arm<4;arm++)
            {
                int dx=(arm&1)==0?-1:1,dy=arm<2?-1:1;
                if(OutlinedWideBand(pixels,data.Stride,width,height,60,60,dx,dy,14,23,5) && ++compactArms>=3)return false;
            }
            if(OutlinedWideAt(pixels,data.Stride,width,height,60,60))return true;
            for(int y=57;y<=63;y+=3)
                for(int x=57;x<=63;x+=3)
                    if((x!=60 || y!=60) && OutlinedWideAt(pixels,data.Stride,width,height,x,y))return true;
            return false;
        }
        finally { image.UnlockBits(data); }
    }

    static unsafe bool OutlinedWideAt(byte* pixels,int stride,int width,int height,int cx,int cy)
    {
        int middle=0,outer=0,filledInner=0;
        for(int arm=0;arm<4;arm++)
        {
            int dx=(arm&1)==0?-1:1,dy=arm<2?-1:1;
            if(OutlinedWideBand(pixels,stride,width,height,cx,cy,dx,dy,16,24,6) && ++filledInner>=2)return false;
            if(OutlinedWideBand(pixels,stride,width,height,cx,cy,dx,dy,22,27,5) &&
               OutlinedWideBand(pixels,stride,width,height,cx,cy,dx,dy,19,34,9))
            {
                middle++;
                if(OutlinedWideBand(pixels,stride,width,height,cx,cy,dx,dy,40,52,4))outer++;
            }
            int remaining=3-arm;
            if(middle+remaining<3 || outer+remaining<2)return false;
        }
        return middle>=3 && outer>=2;
    }

    static unsafe bool OutlinedWideBand(byte* pixels,int stride,int width,int height,
        int cx,int cy,int dx,int dy,int start,int end,int needed)
    {
        int supported=0;
        for(int radius=start;radius<=end;radius++)
        {
            int x=cx+dx*radius,y=cy+dy*radius;
            for(int offset=-2;offset<=2;offset++)
            {
                if(Stroke(pixels,stride,width,height,x,y+offset,true,3)<46)continue;
                if(++supported>=needed)return true;
                break;
            }
            if(supported+end-radius<needed)return false;
        }
        return false;
    }

    // Called only after a regular red X is already confirmed.
    // The sight is evidence for the wider rendering, never evidence of a kill.
    public static bool WideMarker(Bitmap image)
    {
        return WideMarkerAfterKill(image,false);
    }

    public static unsafe bool WideMarkerAfterKill(Bitmap image,bool recentMintSight)
    {
        if (image == null || image.Width < 40 || image.Height < 40) return false;
        int width = image.Width, height = image.Height;
        var data = image.LockBits(new Rectangle(0, 0, width, height),
                                  ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            byte* pixels = (byte*)data.Scan0;
            if(!recentMintSight && !HasDisplacedMintSight(pixels,data.Stride,width,height))return false;

            int middleArms = 0, outerArms = 0;
            for (int arm = 0; arm < 4; arm++)
            {
                int dx = (arm & 1) == 0 ? -1 : 1;
                int dy = arm < 2 ? -1 : 1;
                if (WideBand(pixels, data.Stride, width, height, dx, dy, 19, 34, 11))
                    middleArms++;
                if (WideBand(pixels, data.Stride, width, height, dx, dy, 43, 52, 8))
                    outerArms++;
                if (middleArms >= 3 && outerArms >= 2) return true;
                int remaining = 3 - arm;
                if (middleArms + remaining < 3 || outerArms + remaining < 2) return false;
            }
            return false;
        }
        finally { image.UnlockBits(data); }
    }

    static unsafe bool WideBand(byte* pixels, int stride, int width, int height,
                                int dx, int dy, int start, int end, int needed)
    {
        int supported = 0;
        for (int radius = start; radius <= end; radius++)
        {
            int x = 60 + dx * radius, y = 60 + dy * radius;
            for (int offset = -2; offset <= 2; offset++)
            {
                if (Stroke(pixels, stride, width, height, x, y + offset) < 48) continue;
                if (++supported >= needed) return true;
                break;
            }
            if (supported + end - radius < needed) return false;
        }
        return false;
    }
}

// ==================== 精准识别 v1：红叉评分 / 新帧哈希 ====================
// 来自 CODM 模拟器实机样本（纯净/带特效/快射速/实战）的细红 X：
// 四臂细线 + 中心空隙，颜色偏红/浅红；按臂覆盖率、连续性、细度、红度评分，
// 白环/中心黄点为加分而不是必需；大片红色块、圆形实心块会被降分。
public static class RedEnhance
    {
        // 红度曲线：redness=R-max(G,B)，低红压黑、高红拉亮，输出纯红强度图（供红叉扫描专用）
        public static void Apply(Bitmap src, ref Bitmap dst)
        {
            if (src == null) return;
            int w = src.Width, h = src.Height;
            if (dst == null || dst.Width != w || dst.Height != h) { if (dst != null) dst.Dispose(); dst = new Bitmap(w, h, PixelFormat.Format24bppRgb); }
            BitmapData sdata = null, ddata = null;
            try
            {
                sdata = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                ddata = dst.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                unsafe
                {
                    byte* sp = (byte*)sdata.Scan0, dp = (byte*)ddata.Scan0;
                    for (int y = 0; y < h; y++)
                    {
                        byte* sr = sp + (long)y * sdata.Stride, dr = dp + (long)y * ddata.Stride;
                        for (int x = 0; x < w; x++)
                        {
                            int b = sr[x * 3], g = sr[x * 3 + 1], r = sr[x * 3 + 2];
                            int mx = Math.Max(g, b); int red = r - mx;
                            int v = red <= 8 ? 0 : Math.Min(255, (red - 8) * 4);
                            dr[x * 3] = 0; dr[x * 3 + 1] = 0; dr[x * 3 + 2] = (byte)v;
                        }
                    }
                }
            }
            finally { if (sdata != null) src.UnlockBits(sdata); if (ddata != null) dst.UnlockBits(ddata); }
        }
    }

class PrecisionMarker
{
    public const int StrongScore=62;
    // v1.4：实训素材重训——靶场/特效遮挡下真实击杀红叉可低至 22~30 分，仍按“新帧确认”放行；
    // <20 分仍忽略（命中特效/红色杂讯）。
    public const int MediumScore=20;

    static unsafe bool Ink(byte* pixels,int stride,int w,int h,int rx,int ry)
    {
        if(w!=120)rx=(rx*w+60)/120;
        if(h!=120)ry=(ry*h+60)/120;
        if((uint)rx>=(uint)w || (uint)ry>=(uint)h)return false;
        byte* p=pixels+(long)ry*stride+rx*3;
        int r=p[2],g=p[1],b=p[0];
        return r>=142 && r-g>=38 && r-b>=30 && b<=g+95;
    }
    static unsafe bool WarmInk(byte* pixels,int stride,int w,int h,int rx,int ry)
    {
        if(w!=120)rx=(rx*w+60)/120;
        if(h!=120)ry=(ry*h+60)/120;
        if((uint)rx>=(uint)w || (uint)ry>=(uint)h)return false;
        byte* p=pixels+(long)ry*stride+rx*3;
        int r=p[2],g=p[1],b=p[0];
        return r>=185 && g>=160 && b<=150 && r-b>=45 && g-b>=25 && r-g<=45;
    }
    static unsafe int MaxRed(byte* pixels,int stride,int w,int h,int rx,int ry)
    {
        if(w!=120)rx=(rx*w+60)/120;
        if(h!=120)ry=(ry*h+60)/120;
        if((uint)rx>=(uint)w || (uint)ry>=(uint)h)return 0;
        byte* p=pixels+(long)ry*stride+rx*3;
        return p[2];
    }
    static unsafe bool Neutral(byte* pixels,int stride,int w,int h,int rx,int ry)
    {
        if(w!=120)rx=(rx*w+60)/120;
        if(h!=120)ry=(ry*h+60)/120;
        if((uint)rx>=(uint)w || (uint)ry>=(uint)h)return false;
        byte* p=pixels+(long)ry*stride+rx*3;
        int r=p[2],g=p[1],b=p[0];
        int mx=Math.Max(r,Math.Max(g,b)),mn=Math.Min(r,Math.Min(g,b));
        return mn>=178 && mx-mn<=38;
    }

    // 返回 0..100 的击杀红叉形状评分。markBuf 是归一化 120x120 的准星裁剪。
    public static double LastContinuity; // v1.20：最近一次 ScoreCore 四臂连续性 Σbest/Σhits
    public static unsafe int Score(Bitmap image) { return ScoreCore(image, false); }

    // v1.6 严格档（仅用于“无旧检测佐证的纯精准候选”）：四臂都必须是稀疏细红笔画（每臂薄度≥15%），
    // 中心/环带不能是红底（环带红密度<24%）。红集装箱/红墙的两臂斜纹即使拼出高分也会被拒绝。
    public static unsafe int ScoreStrict(Bitmap image) { return ScoreCore(image, true); }

    static unsafe int ScoreCore(Bitmap image, bool strict)
    {
        if(image==null || image.Width<40 || image.Height<40)return 0;
        int w=image.Width,h=image.Height;
        BitmapData data=null;
        try
        {
            data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            byte* pixels=(byte*)data.Scan0;int stride=data.Stride;
            double[] q=new double[4];bool weakArm=false;double minThin=1.0;int sumHits=0,sumBest=0;
            for(int arm=0;arm<4;arm++)
            {
                int sx=(arm&1)==0?-1:1,sy=arm<2?-1:1;
                int hits=0,thin=0,run=0,best=0,strong=0;
                int nx=-sy,ny=sx; // 垂直于对角线臂的方向
                for(int r=15;r<=49;r++)
                {
                    int core=0,flank=0,mr=0;
                    for(int k=-2;k<=2;k++)
                    {
                        int x=60+sx*r+nx*k,y=60+sy*r+ny*k;
                        if(Ink(pixels,stride,w,h,x,y)){core++;int v=MaxRed(pixels,stride,w,h,x,y);if(v>mr)mr=v;}
                    }
                    for(int k=-6;k<=6;k++)
                    {
                        int kk=Math.Abs(k);if(kk<4)continue;
                        int x=60+sx*r+nx*k,y=60+sy*r+ny*k;
                        if(Ink(pixels,stride,w,h,x,y))flank++;
                    }
                    if(core>=1)
                    {
                        hits++;run++;if(run>best)best=run;
                        if(core>=2 || mr>=182)strong++;
                        if(flank<=1)thin++;
                    }
                    else run=0;
                }
                double cover=Math.Min(1.0,hits/21.0);
                double thinRatio=(double)thin/Math.Max(1,hits);
                double qq=0.42*cover+0.30*Math.Min(1.0,best/10.0)+0.18*thinRatio+0.10*Math.Min(1.0,strong/12.0);
                if(hits<4){qq=Math.Min(qq,0.12);weakArm=true;}
                if(thinRatio<minThin)minThin=thinRatio;
                sumHits+=hits; sumBest+=best;
                q[arm]=Math.Max(0,Math.Min(1,qq));
            }
            double avg=(q[0]+q[1]+q[2]+q[3])/4.0;
            double min=q[0];for(int i=1;i<4;i++)if(q[i]<min)min=q[i];
            double balance=avg>1e-6?min/avg:0;
            // v1.6：平衡权重加大，缺臂/两臂斜纹不再靠 55% 底分混过中档
            double score=100.0*avg*(0.20+0.80*balance);
            if(min<0.24)score=Math.Min(score,44.0);

            // 中心与外围红色密度：抑制红色实心块/大片红墙，但不误伤红叉压红底
            int centerN=0,centerRed=0,outerN=0,outerRed=0,whiteArcs=0,yellowDots=0,fieldN=0,fieldRed=0;
            for(int y=60-58;y<=60+58;y+=2)for(int x=60-58;x<=60+58;x+=2)
            {
                int dx=x-60,dy=y-60,rr=dx*dx+dy*dy;
                if(rr<=12*12){centerN++;if(Ink(pixels,stride,w,h,x,y))centerRed++;}
                if(rr>=50*50 && rr<=62*62){outerN++;if(Ink(pixels,stride,w,h,x,y))outerRed++;}
                if(rr>=14*14 && rr<=54*54){fieldN++;if(Ink(pixels,stride,w,h,x,y))fieldRed++;}
                if(rr<=7*7 && WarmInk(pixels,stride,w,h,x,y))yellowDots++;
                if(rr>=26*26 && rr<=48*48 && Neutral(pixels,stride,w,h,x,y))whiteArcs++;
            }
            double cd=centerN>0?(double)centerRed/centerN:0, od=outerN>0?(double)outerRed/outerN:0;
            if(cd>0.62)score-=12;                  // 中心实心红
            if(od>0.58)score-=10;                  // 外围大片红（红物体/红墙）
            // v1.6：环带整体红色密度——红色集装箱/红墙上的纹理也能凑出“四臂”，但整片红密度 50~70%；
            // 真红叉是稀疏细线，环带红密度通常 2~20%。高密度直接否决（≤6 分），中密度重罚。
            double fd=fieldN>0?(double)fieldRed/fieldN:0;
            // v1.10：红墙前真红叉 vs 红墙波纹——真红叉四臂是连续直线（best/hits≥0.80），
            // 红墙竖条/波纹沿对角线断断续续（best/hits 0.5~0.73）。高红密度但连续笔直的红叉保留分数，
            // 断续纹理仍压到 6 分。
            double cont=sumHits>0?(double)sumBest/sumHits:0;
            LastContinuity=cont;
            if(fd>=0.42)
            {
                if(cont>=0.80)score-=18.0;
                else score=Math.Min(score,6.0);
            }
            else if(fd>=0.24)score-=(fd-0.24)*160.0;
            if(weakArm)score=Math.Min(score,12);
            if(strict)
            {
                if(weakArm || min<0.24 || minThin<0.15) return 0;
                if(fd>=0.075) return 0; // v1.7：独立大框要求近纯背景（红集装箱/红墙环带密度 0.09~0.23 全拒绝）
                // v1.6：敌方头顶红色血条/红名排字是长水平红条（实测连续 30px，真红叉最长≤15px）；
                // 纯精准严格档拒绝水平红条≥22px 的候选。
                int maxHRun=0;
                for(int yy=4;yy<h-4;yy++)
                {
                    int runX=0;
                    for(int xx=4;xx<w-4;xx++)
                    {
                        if(Ink(pixels,stride,w,h,xx,yy)){runX++;if(runX>maxHRun)maxHRun=runX;}
                        else runX=0;
                    }
                }
                if(maxHRun>=22) return 0;
            }
            if(score>=24)
            {
                score+=Math.Min(7.0,whiteArcs/14.0);   // 白色分段弧环辅助
                score+=Math.Min(5.0,yellowDots/2.0);   // 中心黄点群辅助
            }
            if(score<0)score=0;if(score>100)score=100;
            if(strict && score<PrecisionMarker.MediumScore) return 0;
            return (int)Math.Round(score);
        }
        finally {if(data!=null)image.UnlockBits(data);}
    }

    // v1.11：粉色/洋红瞄准镜环（特效枪镜片）检测：环带 35~60 基准半径内洋红像素占比。
    public static unsafe double PinkRingDensity(Bitmap image)
    {
        if(image==null || image.Width<40 || image.Height<40)return 0;
        BitmapData data=null;
        try
        {
            int w=image.Width,h=image.Height;data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            byte* pixels=(byte*)data.Scan0;int stride=data.Stride;int hit=0,total=0;
            for(int y=8;y<h-8;y+=2)for(int x=8;x<w-8;x+=2)
            {
                double dx=(x-w/2.0)*120.0/w,dy=(y-h/2.0)*120.0/h,rr=dx*dx+dy*dy;
                if(rr<35*35||rr>60*60)continue;
                byte* q=pixels+(long)y*stride+x*3;int b=q[0],g=q[1],r=q[2];total++;
                if(r>=150 && b>=120 && r-g>=40 && b-g>=25)hit++;
            }
            return total>0?(double)hit/total:0;
        }
        finally {if(data!=null)image.UnlockBits(data);}
    }

    // v1.7：高亮特效覆盖密度（中心区域 max(R,G,B)≥210 的像素占比）。白闪/紫爆等爆炸特效覆盖大面积，
    // 其中的红色放射线不是击杀红叉；真红叉在白底纯色场景严格档仍能通过，不会触发本否决。
    public static unsafe double BrightDensity(Bitmap image)
    {
        if(image==null || image.Width<40 || image.Height<40)return 0;
        BitmapData data=null;
        try
        {
            int w=image.Width,h=image.Height;data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            byte* pixels=(byte*)data.Scan0;int stride=data.Stride;int hit=0,total=0;
            for(int y=2;y<h-2;y+=2)for(int x=2;x<w-2;x+=2)
            {
                byte* q=pixels+(long)y*stride+x*3;int b=q[0],g=q[1],r=q[2];int mx=Math.Max(r,Math.Max(g,b));total++;
                if(mx>=210)hit++;
            }
            return total>0?(double)hit/total:0;
        }
        finally {if(data!=null)image.UnlockBits(data);}
    }

    // 新画面判定用的轻量哈希（同帧重复采样不重复计数）
    public static unsafe ulong FrameHash(Bitmap image)
    {
        if(image==null || image.Width<16 || image.Height<16)return 0;
        BitmapData data=null;
        try
        {
            int w=image.Width,h=image.Height;
            data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            byte* pixels=(byte*)data.Scan0;int stride=data.Stride;
            ulong hash=1469598103934665603UL;
            int stepX=Math.Max(1,w/40),stepY=Math.Max(1,h/40);
            for(int y=0;y<h;y+=stepY)for(int x=0;x<w;x+=stepX)
            {
                byte* p=pixels+(long)y*stride+x*3;
                hash^=p[0];hash*=1099511628211UL;hash^=p[1];hash*=1099511628211UL;hash^=p[2];hash*=1099511628211UL;
            }
            return hash;
        }
        finally {if(data!=null)image.UnlockBits(data);}
    }
}

static class MultiplayerVision
{
    public static bool Marker(Bitmap image,int minimum,int maxCenter,int[] arms,out int center)
    {
        bool stillVisible;
        return MarkerWithContinuation(image,minimum,maxCenter,arms,out center,false,out stillVisible);
    }

    public static bool MarkerWithContinuation(Bitmap image,int minimum,int maxCenter,int[] arms,
        out int center,bool checkContinuation,out bool stillVisible)
    {
        string detector;
        return MarkerWithEvidence(image,minimum,maxCenter,arms,out center,checkContinuation,out stillVisible,out detector);
    }
    public static bool MarkerWithEvidence(Bitmap image,int minimum,int maxCenter,int[] arms,
        out int center,bool checkContinuation,out bool stillVisible,out string detector)
    {
        detector=null;
        stillVisible=false;
        int continuationCenter=checkContinuation?maxCenter+20:maxCenter;
        bool fourArms=MarkerLegacy(image,minimum,continuationCenter,arms,out center);
        if(fourArms)
        {
            double area=image.Width*image.Height/14400.0;
            if(!checkContinuation || center<=Math.Max(8,maxCenter*area)){detector="四臂几何";return true;}
            // The arms still fit the established cross. Center noise may keep
            // an accepted flash visible; this evidence cannot start a new one.
            stillVisible=true;
        }
        if(image==null || image.Width<40 || image.Height<40)return false;
        bool scoped=ScopeMarkerVision.Marker(image,minimum,maxCenter,arms,center);
        if(scoped)detector="瞄镜红叉";
        return scoped;
    }

    public static unsafe bool MarkerLegacy(Bitmap image,int minimum,int maxCenter,int[] arms,out int center)
    {
        center=0;Array.Clear(arms,0,4);if(image==null || image.Width<40 || image.Height<40)return false;
        int* diagonal=stackalloc int[4];
        double* sx=stackalloc double[4],sy=stackalloc double[4],sxx=stackalloc double[4],syy=stackalloc double[4],sxy=stackalloc double[4];
        for(int ai=0;ai<4;ai++){diagonal[ai]=0;sx[ai]=sy[ai]=sxx[ai]=syy[ai]=sxy[ai]=0;}
        int outside=0;BitmapData data=null;
        try
        {
            data=image.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            for(int y=0;y<image.Height;y++)for(int x=0;x<image.Width;x++)
            {
                byte* q=(byte*)data.Scan0+(long)y*data.Stride+x*3;
                if(q[2]<150 || q[2]-q[1]<55 || q[2]-q[0]<55)continue;
                double dx=(x-image.Width/2)*120.0/image.Width,dy=(y-image.Height/2)*120.0/image.Height,ax=Math.Abs(dx),ay=Math.Abs(dy);
                if(ax<=14 && ay<=14){center++;continue;}
                if(ax>=19 && ax<=47 && ay>=19 && ay<=49)
                {
                    int k=(dy<0?0:2)+(dx>0?1:0);arms[k]++;
                    if(Math.Abs(ax-ay)<=9)diagonal[k]++;
                    sx[k]+=ax;sy[k]+=ay;sxx[k]+=ax*ax;syy[k]+=ay*ay;sxy[k]+=ax*ay;
                }
                else if(ax>=19 && ax<=49 && ay<=49 || ay>=19 && ay<=49 && ax<=49)outside++;
            }
        }
        finally {if(data!=null)image.UnlockBits(data);}
        int min=int.MaxValue,max=0,total=0;
        double scale=image.Width*image.Height/14400.0;
        for(int k=0;k<4;k++)
        {
            int n=arms[k];min=Math.Min(min,n);max=Math.Max(max,n);total+=n;
            if(n<Math.Max(12,minimum*scale) || diagonal[k]<n*.60)return false;
            double vx=sxx[k]-sx[k]*sx[k]/n,vy=syy[k]-sy[k]*sy[k]/n,cov=sxy[k]-sx[k]*sy[k]/n;
            if(vx<=0 || vy<=0 || cov/Math.Sqrt(vx*vy)<.45)return false;
        }
        return center<=Math.Max(8,maxCenter*scale) && max<=min*4 && outside<=total*.4;
    }
}

// The original detector remains the first path. The additional path measures
// thin diagonal strokes locally so enemy labels do not bend the arm statistics.
static class ScopeMarkerVision
{
    static unsafe bool Red(byte* pixels,int stride,int w,int h,int x,int y)
    {
        if(w!=120)x=(x*w+60)/120;
        if(h!=120)y=(y*h+60)/120;
        if((uint)x>=(uint)w || (uint)y>=(uint)h)return false;
        byte* p=pixels+(long)y*stride+x*3;
        return p[2]>=150 && p[2]-p[1]>=55 && p[2]-p[0]>=55;
    }

    public static unsafe bool Marker(Bitmap image,int minimum,int maxCenter,int[] arms,int center)
    {
        double scale=image.Width*image.Height/14400.0;
        for(int k=0;k<4;k++)if(arms[k]<Math.Max(12,minimum*scale))return false;
        if(center>Math.Max(8,maxCenter*scale))return false;
        BitmapData data=null;
        try
        {
            data=image.LockBits(new Rectangle(0,0,image.Width,image.Height),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            byte* pixels=(byte*)data.Scan0;
            int* measured=stackalloc int[4];
            for(int mi=0;mi<4;mi++)measured[mi]=0;
            bool upperStroke=false;
            for(int k=0;k<4;k++)
            {
                int sx=(k%2==0?-1:1),sy=(k<2?-1:1);
                bool accepted=false;
                for(int shift=-3;shift<=3;shift++)
                {
                    int hits=0,thin=0,run=0,bestRun=0,pixelCount=0,near=0,far=0;
                    for(int radius=20;radius<=44;radius++)
                    {
                        int x=60+sx*radius,y=60+sy*(radius+shift),inside=0,sides=0;
                        for(int j=-3;j<=3;j++)if(Red(pixels,data.Stride,image.Width,image.Height,x,y+sy*j))inside++;
                        for(int j=7;j<=11;j++)
                        {
                            if(Red(pixels,data.Stride,image.Width,image.Height,x,y+sy*j))sides++;
                            if(Red(pixels,data.Stride,image.Width,image.Height,x,y-sy*j))sides++;
                        }
                        bool hit=inside>=2,clean=hit && sides<=4;
                        if(hit){hits++;pixelCount+=inside;if(radius<36)near++;else far++;}
                        if(clean){thin++;run++;if(run>bestRun)bestRun=run;}else run=0;
                    }
                    bool supported=hits>=(k<2?15:12) && near>=4 && far>=4 && pixelCount>=Math.Max(12,minimum);
                    bool shape=thin>=10 && bestRun>=8;
                    if(supported && (k<2 || shape))
                    {
                        accepted=true;measured[k]=Math.Max(measured[k],pixelCount);
                        if(k<2 && thin>=5 && bestRun>=3)upperStroke=true;
                        if(k>=2)break;
                    }
                }
                if(!accepted)return false;
            }
            // Both lower arms and at least one upper arm must be narrow strokes;
            // only one upper arm may be merged into an enemy label.
            if(!upperStroke)return false;
            for(int mi=0;mi<4;mi++)arms[mi]=measured[mi];
            return true;
        }
        finally {if(data!=null)image.UnlockBits(data);}
    }
}

static class AimHudVision
{
    struct Glyph {public int X,Y,W,H,N;public double CX{get{return X+W*.5;}}public double CY{get{return Y+H*.5;}}}
    [ThreadStatic]static byte[] mask;
    [ThreadStatic]static int[] queue;
    [ThreadStatic]static List<Glyph> glyphs;
    public static unsafe bool Live(Bitmap image)
    {
        if(image==null || image.Width<100 || image.Height<30)return false;
        int w=image.Width,h=image.Height,total=w*h;
        if(mask==null || mask.Length<total){mask=new byte[total];queue=new int[total];}
        if(glyphs==null)glyphs=new List<Glyph>();else glyphs.Clear();
        BitmapData data=null;
        try
        {
            data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)
            {
                byte* p=(byte*)data.Scan0+(long)y*data.Stride+x*3;
                mask[y*w+x]=(byte)(p[2]>=160 && p[1]>=145 && p[0]<150 && p[2]-p[0]>=50 && p[1]-p[0]>=40 && Math.Abs(p[2]-p[1])<65?1:0);
            }
        }
        finally {if(data!=null)image.UnlockBits(data);}
        for(int i=0;i<total;i++)
        {
            if(mask[i]!=1)continue;
            int head=0,tail=1;queue[0]=i;mask[i]=2;
            int minX=i%w,maxX=minX,minY=i/w,maxY=minY;
            while(head<tail)
            {
                int n=queue[head++],x=n%w,y=n/w;
                minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
                for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++)
                {
                    int xx=x+dx,yy=y+dy;if((uint)xx>=(uint)w || (uint)yy>=(uint)h)continue;
                    int k=yy*w+xx;if(mask[k]!=1)continue;mask[k]=2;queue[tail++]=k;
                }
            }
            if(tail>=2)glyphs.Add(new Glyph{X=minX,Y=minY,W=maxX-minX+1,H=maxY-minY+1,N=tail});
        }
        double sx=w/360.0,sy=h/110.0,area=sx*sy;
        for(int a=0;a<glyphs.Count;a++)
        {
            Glyph up=glyphs[a];if(!Dot(up,sx,sy,area))continue;
            for(int b=0;b<glyphs.Count;b++)
            {
                Glyph down=glyphs[b];if(down.Y<=up.Y || !Dot(down,sx,sy,area))continue;
                if(Math.Abs(up.CX-down.CX)>Math.Max(2*sx,(up.W+down.W)*.25) || down.CY-up.CY<5*sy || down.CY-up.CY>30*sy)continue;
                double left=Math.Min(up.X,down.X),right=Math.Max(up.X+up.W,down.X+down.W),mid=(up.CY+down.CY)*.5;
                bool haveLeft=false,haveRight=false;
                foreach(Glyph g in glyphs)
                {
                    if(g.N<12*area || g.W<3*sx || g.W>35*sx || g.H<8*sy || g.H>55*sy || g.N>g.W*g.H*.96 || Math.Abs(g.CY-mid)>Math.Max(5*sy,g.H*.4))continue;
                    if(g.X+g.W<=left+sx && left-(g.X+g.W)<=24*sx)haveLeft=true;
                    if(g.X>=right-sx && g.X-right<=24*sx)haveRight=true;
                }
                if(haveLeft && haveRight)return true;
            }
        }
        return false;
    }
    static bool Dot(Glyph g,double sx,double sy,double area)
    {return g.N>=2*area && g.N<=80*area && g.W>=sx && g.H>=sy && g.W<=10*sx && g.H<=10*sy && g.W<=g.H*2.5 && g.H<=g.W*2.5;}
}

static class AimMarkerVision
{
    // Every arm is tested at the same rotation. Rounding is done once at startup.
    static readonly int[][][] taps=BuildTaps();
    static int[][][] BuildTaps()
    {
        int[][][] all=new int[7][][];
        for(int k=0;k<7;k++)
        {
            double angle=(k*4-12)*Math.PI/180,c=Math.Cos(angle),s=Math.Sin(angle);
            all[k]=new int[4][];
            for(int arm=0;arm<4;arm++)
            {
                int sx=arm%2==0?-1:1,sy=arm<2?-1:1;
                double vx=sx*c-sy*s,vy=sx*s+sy*c,nx=-vy/Math.Sqrt(2),ny=vx/Math.Sqrt(2);
                int[] p=new int[33*13*2];int at=0;
                for(int r=20;r<=52;r++)foreach(int offset in new[]{-3,-2,-1,0,1,2,3,-10,-9,-8,8,9,10})
                {p[at++]=(int)Math.Round(60+vx*r+nx*offset);p[at++]=(int)Math.Round(60+vy*r+ny*offset);}
                all[k][arm]=p;
            }
        }
        return all;
    }
    static unsafe bool Ink(byte* pixels,int stride,int w,int h,int x,int y)
    {
        if(w!=120)x=(x*w+60)/120;if(h!=120)y=(y*h+60)/120;
        if((uint)x>=(uint)w || (uint)y>=(uint)h)return false;
        byte* p=pixels+(long)y*stride+x*3;
        return p[2]>=95 && p[2]-p[1]>=25 && (p[2]-p[1])*100>=p[2]*28 && (p[2]-p[0])*100>=p[2]*21 && p[0]-p[1]>=1;
    }
    // A white hitmarker can borrow red chroma from the wall behind it. Test
    // the brightest stroke itself, so the red fringe cannot pass as a kill.
    static unsafe bool HasWhiteCross(byte* pixels,int stride,int w,int h)
    {
        if(WhiteCross(pixels,stride,w,h,3))return true;
        for(int rotation=0;rotation<7;rotation++)if(rotation!=3 && WhiteCross(pixels,stride,w,h,rotation))return true;
        return false;
    }
    static unsafe bool WhiteCross(byte* pixels,int stride,int w,int h,int rotation)
    {
        int whiteArms=0;
        for(int arm=0;arm<4;arm++)
        {
            int[] points=taps[rotation][arm];int whiteRadii=0;
            for(int radius=0;radius<33;radius++)
            {
                int whitePeak=0,redPeak=0;
                for(int j=0;j<7;j++)
                {
                    int i=(radius*13+j)*2,x=points[i],y=points[i+1];
                    if(w!=120)x=(x*w+60)/120;if(h!=120)y=(y*h+60)/120;
                    if((uint)x>=(uint)w || (uint)y>=(uint)h)continue;
                    byte* p=pixels+(long)y*stride+x*3;int r=p[2],g=p[1],b=p[0];
                    if(r>=95 && (r-g)*100<r*24 && (r-b)*100<r*20)whitePeak=Math.Max(whitePeak,r);
                    if(r>=95 && (r-g)*100>=r*28 && (r-b)*100>=r*21 && b>g)redPeak=Math.Max(redPeak,r);
                }
                if(whitePeak>=redPeak+8)whiteRadii++;
            }
            if(whiteRadii>=8)whiteArms++;
        }
        return whiteArms==4;
    }
    public static unsafe bool Marker(Bitmap image,int minimum,int maxCenter,int[] arms,out int center)
    {
        center=0;if(image==null || image.Width<40 || image.Height<40)return false;
        int w=image.Width,h=image.Height;double scale=w*h/14400.0;BitmapData data=null;
        try
        {
            data=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format24bppRgb);byte* pixels=(byte*)data.Scan0;
            // Cheap probes keep the full stencil off normal non-marker frames.
            for(int side=-1;side<=1;side+=2)
            {
                int hits=0;
                for(int r=24;r<=52;r+=4)
                {bool hit=false;for(int j=-5;j<=5;j+=5)if(Ink(pixels,data.Stride,w,h,60+side*r,60+r+j))hit=true;if(hit)hits++;}
                if(hits<3)return false;
            }
            int inside=0,outside=0;
            int cx=w/2,cy=h/2;
            for(int y=Math.Max(0,cy-(int)Math.Ceiling(14*h/120.0));y<=Math.Min(h-1,cy+(int)Math.Ceiling(14*h/120.0));y++)
            for(int x=Math.Max(0,cx-(int)Math.Ceiling(14*w/120.0));x<=Math.Min(w-1,cx+(int)Math.Ceiling(14*w/120.0));x++)
            {
                double dx=(x-cx)*120.0/w,dy=(y-cy)*120.0/h;if(Math.Abs(dx)>14 || Math.Abs(dy)>14)continue;
                byte* p=pixels+(long)y*data.Stride+x*3;
                bool red=p[2]>=150 && p[2]-p[1]>=55 && p[2]-p[0]>=55;
                bool pink=p[2]>=95 && p[2]-p[1]>=25 && (p[2]-p[1])*100>=p[2]*28 && (p[2]-p[0])*100>=p[2]*21 && p[0]-p[1]>=1;
                if(!red && !pink)continue;
                if(Math.Abs(dx)<=6 && Math.Abs(dy)<=6)inside++;else outside++;
            }
            int limit=(int)Math.Max(8,maxCenter*scale);
            if(outside>limit || (inside+outside>limit && (inside<8*scale || inside>110*scale)))return false;
            center=inside+outside<=limit?inside+outside:outside;
            int* measuredRot=stackalloc int[4];
            for(int rotation=0;rotation<taps.Length;rotation++)
            {
                for(int mi=0;mi<4;mi++)measuredRot[mi]=0;
                int strong=0;bool pass=true;
                for(int arm=0;arm<4;arm++)
                {
                    int[] p=taps[rotation][arm];int at=0,thin=0,run=0,best=0,count=0;
                    for(int r=20;r<=52;r++)
                    {
                        int core=0,flank=0;
                        for(int j=0;j<13;j++){bool ink=Ink(pixels,data.Stride,w,h,p[at],p[at+1]);at+=2;if(ink){if(j<7)core++;else flank++;}}
                        if(core>=2)count+=core;
                        if(core>=2 && flank<=3){thin++;run++;best=Math.Max(best,run);}else run=0;
                    }
                    if(thin<10 || best<6 || count<Math.Max(24,minimum)){pass=false;break;}
                    if(best>=10)strong++;measuredRot[arm]=count;
                }
                if(pass && strong>=2 && !HasWhiteCross(pixels,data.Stride,w,h)){for(int mi=0;mi<4;mi++)arms[mi]=measuredRot[mi];return true;}
            }
            return false;
        }
        finally {if(data!=null)image.UnlockBits(data);}
    }
}

sealed class CalibrationViewport
{
    readonly object gate=new object();
    Rectangle client,local,candidate;
    IntPtr window;
    bool busy,probed;
    int checkedAt;
    public Rectangle Current(Rectangle bounds)
    {lock(gate){if(bounds!=client)return bounds;Rectangle actual=local;actual.Offset(bounds.Location);return actual;}}
    public Rectangle ClientFor(Rectangle content)
    {
        lock(gate){Rectangle actual=local;actual.Offset(client.Location);return actual==content?client:content;}
    }
    public Rectangle Observe(IntPtr handle,Rectangle bounds)
    {
        lock(gate)
        {
            if(client!=bounds || window!=handle)
            {
                client=bounds;window=handle;local=new Rectangle(Point.Empty,bounds.Size);
                candidate=Rectangle.Empty;probed=false;
            }
            int now=Environment.TickCount;
            if(!busy && (!probed || unchecked(now-checkedAt)>=2200))
            {
                checkedAt=now;probed=busy=true;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        if(handle!=IntPtr.Zero && GetForegroundWindow()!=handle)return;
                        using(Bitmap shot=new Bitmap(bounds.Width,bounds.Height,PixelFormat.Format24bppRgb))
                        {
                            bool capturedFrame;
                            if (!new GdiScreenCapture().TryCapture(bounds, shot, out capturedFrame)) throw new ArgumentException("校准截图失败");
                            Rectangle detected=CalibrationBounds.ContentBounds(shot);
                            lock(gate)if(client==bounds && window==handle && (handle==IntPtr.Zero || GetForegroundWindow()==handle))
                            {
                                // Two observations prevent a fade or a transient panel moving all ROIs.
                                if(Math.Abs(candidate.Left-detected.Left)<=1 && Math.Abs(candidate.Top-detected.Top)<=1 &&
                                    Math.Abs(candidate.Right-detected.Right)<=1 && Math.Abs(candidate.Bottom-detected.Bottom)<=1 &&
                                    (Math.Abs(local.Left-detected.Left)>1 || Math.Abs(local.Top-detected.Top)>1 ||
                                    Math.Abs(local.Right-detected.Right)>1 || Math.Abs(local.Bottom-detected.Bottom)>1))local=detected;
                                candidate=detected;
                            }
                        }
                    }
                    catch(System.ComponentModel.Win32Exception){}catch(ArgumentException){}catch(System.Runtime.InteropServices.ExternalException){}
                    finally{lock(gate)busy=false;}
                });
            }
            Rectangle result=local;result.Offset(bounds.Location);return result;
        }
    }
    public Rectangle FromCapture(IntPtr handle,Rectangle bounds,Bitmap shot)
    {
        Rectangle found=CalibrationBounds.ContentBounds(shot);
        lock(gate){window=handle;client=bounds;local=candidate=found;probed=true;checkedAt=Environment.TickCount;}
        found.Offset(bounds.Location);return found;
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
}
static class CalibrationDpi
{
    [DllImport("user32.dll")]static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")]static extern bool SetProcessDPIAware();
    public static void Initialize()
    {
        try{if(SetProcessDpiAwarenessContext(new IntPtr(-4)))return;}catch(EntryPointNotFoundException){}
        SetProcessDPIAware();
    }
}


sealed class CalibrationProfile
{
    readonly Dictionary<string, RectangleF> regions;
    readonly HashSet<string> clientKeys=new HashSet<string>();
    public bool UsesClient(int mode,string id){return clientKeys.Contains(mode+"."+id);}
    public HashSet<string> ClientKeys(){return new HashSet<string>(clientKeys);}
    public CalibrationProfile(Dictionary<string,RectangleF> source,IEnumerable<string> legacy):this(source)
    {foreach(string key in legacy)if(regions.ContainsKey(key))clientKeys.Add(key);}
    public bool IsEmpty {get{return regions.Count==0;}}
    public CalibrationProfile() { regions=new Dictionary<string,RectangleF>(); }
    public CalibrationProfile(Dictionary<string,RectangleF> source) { regions=new Dictionary<string,RectangleF>(source); }
    public bool TryGet(int mode,string id,out RectangleF rect) { return regions.TryGetValue(mode+"."+id,out rect); }
    public Dictionary<string,RectangleF> Copy() { return new Dictionary<string,RectangleF>(regions); }
    public static RectangleF MarkAspect(RectangleF r,Size from,Size to)
    {
        if(from.IsEmpty || to.IsEmpty)return r;
        float w=(float)(r.Width*((double)from.Width/from.Height)/((double)to.Width/to.Height));
        return new RectangleF(r.X+(r.Width-w)/2,r.Y,w,r.Height);
    }
    public static readonly Size Reference=new Size(16,9);
    public static bool Valid(RectangleF r)
    { return !float.IsNaN(r.X+r.Y+r.Width+r.Height) && !float.IsInfinity(r.X+r.Y+r.Width+r.Height) && r.X>=0 && r.Y>=0 && r.Width>=.002f && r.Height>=.002f && r.Right<=1.00001f && r.Bottom<=1.00001f && r.Width*r.Height<=.25f; }
    public static Rectangle Map(RectangleF r,Rectangle bounds)
    {
        int x=bounds.X+(int)Math.Round(r.X*bounds.Width),y=bounds.Y+(int)Math.Round(r.Y*bounds.Height);
        int right=bounds.X+(int)Math.Round(r.Right*bounds.Width),bottom=bounds.Y+(int)Math.Round(r.Bottom*bounds.Height);
        return Rectangle.FromLTRB(x,y,Math.Max(x+1,right),Math.Max(y+1,bottom));
    }
    public static RectangleF Normalize(Rectangle r,Rectangle bounds)
    { return new RectangleF((float)(r.X-bounds.X)/bounds.Width,(float)(r.Y-bounds.Y)/bounds.Height,(float)r.Width/bounds.Width,(float)r.Height/bounds.Height); }
    public string Serialize()
    {
        StringBuilder s=new StringBuilder("# 本机可视化校准；坐标为游戏画面的比例。0=多人，1=战场。\r\n");
        s.AppendLine("# cal-v2");
        foreach(string key in new SortedSet<string>(clientKeys))s.AppendLine("# client="+key);
        List<string> keys=new List<string>(regions.Keys);keys.Sort(StringComparer.Ordinal);
        foreach(string key in keys){RectangleF r=regions[key];s.AppendLine(key+"="+r.X.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+r.Y.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+r.Width.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+r.Height.ToString("R",System.Globalization.CultureInfo.InvariantCulture));}
        return s.ToString();
    }
    public static CalibrationProfile Parse(string text)
    {
        Dictionary<string,RectangleF> d=new Dictionary<string,RectangleF>();
        bool v2=false;var clientIds=new HashSet<string>();
        foreach(string raw in text.Replace("\r","").Split('\n'))
        {
            string line=raw.Trim();
            if(line=="# cal-v2")v2=true;
            if(line.StartsWith("# client=",StringComparison.Ordinal))clientIds.Add(line.Substring(9));
            if(line.Length==0 || line.StartsWith("#"))continue;
            string[] pair=line.Split('=');if(pair.Length!=2)throw new InvalidDataException("校准文件有不完整的记录");
            string[] parts=pair[1].Split(',');if(parts.Length!=4)throw new InvalidDataException("校准坐标不完整");
            string key=pair[0];if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"^[01]\.(mark|feed[012]|armor|icon2|ult|death|medal|start1|knockhud|hudfeed|hudscore)$"))throw new InvalidDataException("未知校准项目："+key);
            float[] v=new float[4];for(int i=0;i<4;i++)v[i]=float.Parse(parts[i],System.Globalization.CultureInfo.InvariantCulture);
            RectangleF r=new RectangleF(v[0],v[1],v[2],v[3]);
            // A mark is stored about its centre at reference aspect. Its edges
            // can extend beyond that virtual canvas while fitting its real client.
            bool valid=Valid(r);
            if(!valid && v2 && key.EndsWith(".mark",StringComparison.Ordinal) && !clientIds.Contains(key))
            {
                float cx=r.X+r.Width/2;
                valid=cx>=0 && cx<=1 && r.Width>=.002f && r.Width<=1 && r.Height>=.002f &&
                    r.Y>=0 && r.Bottom<=1.00001f && r.Width*r.Height<=.25f;
            }
            if(!valid || d.ContainsKey(key))throw new InvalidDataException("校准范围无效："+key);d.Add(key,r);
        }
        return new CalibrationProfile(d,v2?(IEnumerable<string>)clientIds:d.Keys);
    }
    public static void SaveAtomic(string path,CalibrationProfile profile)
    {
        string text=profile.Serialize();Parse(text);string tmp=path+"."+Guid.NewGuid().ToString("N")+".new";
        try {File.WriteAllText(tmp,text,new UTF8Encoding(true));if(File.Exists(path))File.Replace(tmp,path,path+".bak");else File.Move(tmp,path);}
        finally {if(File.Exists(tmp))File.Delete(tmp);}
    }
}

#endif
