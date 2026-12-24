using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

/// <summary>
/// Non-blocking, bounded, rotating log writer. Detection and UI threads only
/// enqueue formatted lines; one low-priority worker owns the file stream.
/// </summary>
sealed class AsyncLogWriter : IDisposable
{
    sealed class Entry
    {
        public string Text;
        public bool Debug;
    }

    const int MaxQueuedLines = 50000;
    static readonly Encoding Utf8 = new UTF8Encoding(false);

    readonly object gate = new object();
    readonly Queue<Entry> queue = new Queue<Entry>();
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    readonly Thread worker;
    readonly string logPath;
    readonly long maxBytes;
    readonly int backups;

    FileStream stream;
    StreamWriter writer;
    long currentBytes;
    volatile bool stopping;
    volatile bool debugEnabled;
    int disposed;

    public AsyncLogWriter(string directory, string fileName, long maxBytes, int backups)
    {
        if (string.IsNullOrEmpty(directory)) throw new ArgumentNullException("directory");
        if (string.IsNullOrEmpty(fileName)) throw new ArgumentNullException("fileName");
        Directory.CreateDirectory(directory);
        logPath = Path.Combine(directory, fileName);
        this.maxBytes = Math.Max(1024L * 1024L, maxBytes);
        this.backups = Math.Max(1, Math.Min(9, backups));

        worker = new Thread(WorkerLoop);
        worker.IsBackground = true;
        worker.Name = "异步日志";
        try { worker.Priority = ThreadPriority.BelowNormal; } catch { }
        worker.Start();
    }

    public bool DebugEnabled
    {
        get { return debugEnabled; }
        set { debugEnabled = value; }
    }

    /// <summary>Enqueue a line. Never performs file IO and never blocks on the disk.</summary>
    public void Write(string text, bool debug)
    {
        if (Volatile.Read(ref disposed) != 0) return;
        if (debug && !debugEnabled) return;
        if (text == null) return;

        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0) return;
            if (queue.Count >= MaxQueuedLines)
            {
                if (debug) return; // debug is disposable under pressure
                // Keep newest operational lines when an abnormal burst occurs.
                while (queue.Count > 0 && queue.Peek().Debug) queue.Dequeue();
                if (queue.Count >= MaxQueuedLines) queue.Dequeue();
            }
            queue.Enqueue(new Entry { Text = text, Debug = debug });
        }
        try { wake.Set(); } catch { }
    }

    /// <summary>Ask the worker to flush queued lines promptly.</summary>
    public void RequestFlush()
    {
        try { wake.Set(); } catch { }
    }

    public void Shutdown()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stopping = true;
        try { wake.Set(); } catch { }
        try { worker.Join(5000); } catch { }
        CloseWriter();
    }

    public void Dispose()
    {
        Shutdown();
        try { wake.Dispose(); } catch { }
    }

    void WorkerLoop()
    {
        try
        {
            while (true)
            {
                bool timedOut = false;
                try { timedOut = !wake.WaitOne(1000); } catch { }
                if (timedOut) { /* still a periodic flush opportunity */ }

                List<Entry> batch = new List<Entry>();
                bool stop;
                lock (gate)
                {
                    stop = stopping;
                    while (queue.Count > 0 && batch.Count < 4096) batch.Add(queue.Dequeue());
                }

                if (batch.Count > 0) AppendBatch(batch);
                FlushWriter();

                if (stop)
                {
                    lock (gate) { if (queue.Count == 0) break; }
                }
            }
        }
        catch
        {
            // Logging must never take the application down.
        }
        finally
        {
            CloseWriter();
        }
    }

    void AppendBatch(List<Entry> batch)
    {
        try
        {
            EnsureWriter();
            for (int i = 0; i < batch.Count; i++)
            {
                Entry e = batch[i];
                string line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + e.Text;
                int bytes = Utf8.GetByteCount(line) + 2;
                if (currentBytes > 0 && currentBytes + bytes > maxBytes) Rotate();
                writer.WriteLine(line);
                currentBytes += bytes;
            }
        }
        catch
        {
            CloseWriter();
        }
    }

    void EnsureWriter()
    {
        if (writer != null) return;
        stream = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.SequentialScan);
        currentBytes = stream.Length;
        writer = new StreamWriter(stream, Utf8, 4096, true);
        writer.AutoFlush = false;
    }

    void FlushWriter()
    {
        try { if (writer != null) writer.Flush(); } catch { CloseWriter(); }
    }

    void Rotate()
    {
        try { if (writer != null) { writer.Flush(); writer.Dispose(); } } catch { }
        writer = null;
        try { if (stream != null) stream.Dispose(); } catch { }
        stream = null;
        currentBytes = 0;

        try
        {
            for (int i = backups; i >= 1; i--)
            {
                string src = i == 1 ? logPath : logPath + "." + (i - 1);
                string dst = logPath + "." + i;
                if (File.Exists(dst)) File.Delete(dst);
                if (File.Exists(src)) File.Move(src, dst);
            }
        }
        catch { }
        EnsureWriter();
    }

    void CloseWriter()
    {
        try { if (writer != null) { writer.Flush(); writer.Dispose(); } } catch { }
        writer = null;
        try { if (stream != null) stream.Dispose(); } catch { }
        stream = null;
    }
}
