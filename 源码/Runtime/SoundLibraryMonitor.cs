using System;
using System.IO;
using System.Text;
using System.Threading;

/// <summary>
/// Replaces the UI 1-second full-library traversal. FileSystemWatcher events
/// trigger a debounced background fingerprint scan, with a 8-second background
/// polling fallback in case watcher events are lost. The callback runs on a
/// background thread; callers must marshal UI work themselves.
/// </summary>
sealed class SoundLibraryMonitor : IDisposable
{
    readonly string root;
    readonly Action<string> onChanged;
    readonly object gate = new object();
    FileSystemWatcher watcher;
    Timer timer;
    string confirmed;
    string pending;
    int scanning;
    int disposed;

    public SoundLibraryMonitor(string root, string initialFingerprint, Action<string> onChanged)
    {
        this.root = root;
        this.onChanged = onChanged;
        confirmed = initialFingerprint;
        pending = initialFingerprint;
    }

    public void Start()
    {
        if (disposed != 0) return;
        timer = new Timer(OnTimer, null, 8000, 8000);
        try
        {
            if (!Directory.Exists(root)) return;
            FileSystemWatcher w = new FileSystemWatcher(root);
            w.IncludeSubdirectories = true;
            w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                             NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime;
            w.Changed += delegate { ScheduleDebouncedScan(); };
            w.Created += delegate { ScheduleDebouncedScan(); };
            w.Deleted += delegate { ScheduleDebouncedScan(); };
            w.Renamed += delegate { ScheduleDebouncedScan(); };
            w.Error += delegate { try { w.Dispose(); } catch { } lock (gate) { if (watcher == w) watcher = null; } };
            w.EnableRaisingEvents = true;
            lock (gate) { watcher = w; }
        }
        catch
        {
            // Fallback polling still covers environments where FSW cannot start.
        }
    }

    void ScheduleDebouncedScan()
    {
        Timer t = timer;
        if (disposed != 0 || t == null) return;
        try { t.Change(600, 8000); } catch { }
    }

    void OnTimer(object state)
    {
        if (disposed != 0) return;
        if (Interlocked.Exchange(ref scanning, 1) != 0) return;
        try
        {
            string fp = ComputeFingerprint(root);
            bool changed = false;
            string stable = null;
            lock (gate)
            {
                if (confirmed == null)
                {
                    confirmed = pending = fp;
                }
                else if (fp == confirmed)
                {
                    pending = fp;
                }
                else if (fp == pending)
                {
                    confirmed = pending = fp;
                    changed = true;
                    stable = fp;
                }
                else
                {
                    // Wait for a second identical scan before reporting a change.
                    pending = fp;
                    Timer t = timer;
                    try { if (t != null && disposed == 0) t.Change(450, 8000); } catch { }
                }
            }
            if (changed && stable != null)
            {
                Action<string> cb = onChanged;
                if (cb != null) { try { cb(stable); } catch { } }
            }
        }
        catch { }
        finally { Interlocked.Exchange(ref scanning, 0); }
    }

    public static string ComputeFingerprint(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return "missing";
            StringBuilder sb = new StringBuilder();
            string[] dirs = Directory.GetDirectories(root);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            foreach (string d in dirs)
            {
                sb.Append('[').Append(Path.GetFileName(d)).Append(']');
                try
                {
                    string[] files = Directory.GetFiles(d, "*", SearchOption.AllDirectories);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    foreach (string f in files)
                    {
                        try
                        {
                            FileInfo fi = new FileInfo(f);
                            sb.Append(fi.Name).Append('|').Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append(';');
                        }
                        catch { }
                    }
                }
                catch { }
            }
            return sb.ToString();
        }
        catch { return "error"; }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        FileSystemWatcher w;
        Timer t;
        lock (gate) { w = watcher; watcher = null; t = timer; timer = null; }
        try { if (w != null) { w.EnableRaisingEvents = false; w.Dispose(); } } catch { }
        try { if (t != null) t.Dispose(); } catch { }
    }
}
