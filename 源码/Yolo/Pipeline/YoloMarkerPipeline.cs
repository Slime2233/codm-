using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace CrosshairYolo
{
    public sealed class YoloTriggerInfo
    {
        public int Epoch;
        public int Generation;
        public int ClassId;
        public string ClassName;
        public float Confidence;
        public RectangleF? BBox;
        public int WindowSize;
        public int WindowHits;
        public double QueueWaitMs;
        public double InferMs;
        public double WindowSpanMs;
        public int NowMs;
        public string TimingText;
    }

    /// <summary>
    /// Owns the bounded capture->inference queue, the dedicated inference thread,
    /// the ONNX detector and the 2-of-3 trigger gate. The capture thread only
    /// calls PublishFrame; it never waits for inference.
    /// </summary>
    public sealed class YoloMarkerPipeline
    {
        private const int StateNotStarted = 0;
        private const int StateInitializing = 1;
        private const int StateReady = 2;
        private const int StateFailed = 3;
        private const int StateStopped = 4;
        private const int MaxConsecutiveFailures = 5;

        private readonly YoloConfig _cfg;
        private readonly string _modelPath;
        private readonly int _epoch;
        private readonly Action<string> _log;
        private readonly Action<int, string> _onReady;
        private readonly Action<int, string> _onFailed;
        private readonly Action<YoloTriggerInfo> _onTrigger;
        private readonly YoloFrameQueue _queue;
        private readonly object _lifecycle = new object();
        private readonly long _clockZero = Stopwatch.GetTimestamp();
        private readonly Stats _stats = new Stats();

        private Thread _thread;
        private CrosshairDetector _detector;
        private volatile int _state = StateNotStarted;
        private volatile bool _stopRequested;
        private volatile int _latestGeneration;
        private volatile bool _gateResetPending;
        private volatile bool _lastDetected;
        private long _lastDetectedTicks;
        private long _sequence;
        private long _lastAcceptedCaptureTicks;
        private int _lastAcceptedGeneration = -1;

        public int Epoch { get { return _epoch; } }
        public int State { get { return _state; } }
        public bool LastDetected { get { return _lastDetected; } }
        public long LastDetectionTicks { get { return Interlocked.Read(ref _lastDetectedTicks); } }
        public bool IsReady { get { return _state == StateReady; } }
        public string BackendSummary { get { CrosshairDetector d = _detector; return d != null ? d.BackendSummary : ""; } }
        public string ModelKindName { get { CrosshairDetector d = _detector; return d != null ? d.ModelKindName : ""; } }
        public int QueueCapacity { get { return _queue.Capacity; } }
        public int QueueDepth { get { return _queue.Depth; } }

        public YoloMarkerPipeline(YoloConfig cfg, string modelPath, int epoch, int initialGeneration,
            Action<string> log, Action<int, string> onReady, Action<int, string> onFailed, Action<YoloTriggerInfo> onTrigger)
        {
            _cfg = cfg;
            _modelPath = modelPath;
            _epoch = epoch;
            _latestGeneration = initialGeneration;
            _log = log ?? delegate { };
            _onReady = onReady ?? delegate { };
            _onFailed = onFailed ?? delegate { };
            _onTrigger = onTrigger ?? delegate { };
            _queue = new YoloFrameQueue(cfg.QueueCapacity);
        }

        public void Start()
        {
            lock (_lifecycle)
            {
                if (_thread != null) return;
                _state = StateInitializing;
                _thread = new Thread(Worker);
                _thread.IsBackground = true;
                _thread.Name = "YOLO推理";
                _thread.Priority = ThreadPriority.Normal;
                _thread.Start();
            }
        }

        public void Stop()
        {
            _stopRequested = true;
            _queue.Stop();
            Thread t;
            lock (_lifecycle) { t = _thread; }
            if (t != null && t != Thread.CurrentThread)
            {
                try
                {
                    if (!t.Join(4000)) _log("⚠ YOLO 推理线程停止超时（继续后台退出）");
                }
                catch { }
            }
        }

        public void NotifyGeneration(int generation)
        {
            _latestGeneration = generation;
            _gateResetPending = true;
            _queue.Clear();
        }

        private double Ms(long fromTicks, long toTicks)
        {
            return (toTicks - fromTicks) * 1000.0 / Stopwatch.Frequency;
        }

        /// <summary>
        /// Called by the capture thread while it owns the captured Bitmap. The
        /// configured ROI is copied directly from that bitmap (no second crop).
        /// </summary>
        public unsafe bool PublishFrame(Bitmap capture, Rectangle captureOrigin, Rectangle roi, long captureTicks, int generation)
        {
            if (_stopRequested || _state != StateReady || capture == null) return false;
            if (roi.Width <= 0 || roi.Height <= 0) return false;
            // Capture-rate cap deliberately drops frames before the queue.
            // Returning true here means "handled, intentionally skipped" so the
            // capture loop does not report this as an enqueue failure.
            int captureFps = _cfg.CaptureFps;
            if (captureFps > 0)
            {
                long minInterval = Math.Max(1L, Stopwatch.Frequency / captureFps);
                if (generation == _lastAcceptedGeneration &&
                    captureTicks - _lastAcceptedCaptureTicks < minInterval)
                    return true;
            }
            int bytes = checked(roi.Width * roi.Height * 3);
            YoloFrameSlot slot = _queue.Acquire(bytes);
            if (slot == null) return false;
            try
            {
                Rectangle full = new Rectangle(0, 0, capture.Width, capture.Height);
                int sx = roi.X - captureOrigin.X, sy = roi.Y - captureOrigin.Y;
                if (sx < 0 || sy < 0 || sx + roi.Width > full.Width || sy + roi.Height > full.Height)
                {
                    _queue.Release(slot);
                    return false;
                }
                BitmapData bd = capture.LockBits(full, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = bd.Stride;
                    int rowBytes = roi.Width * 3;
                    IntPtr basePtr = bd.Scan0;
                    for (int y = 0; y < roi.Height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(basePtr, (sy + y) * stride + sx * 3), slot.Buffer, y * rowBytes, rowBytes);
                    }
                }
                finally { capture.UnlockBits(bd); }
                slot.Width = roi.Width;
                slot.Height = roi.Height;
                slot.CaptureTicks = captureTicks;
                slot.Generation = generation;
                slot.Sequence = Interlocked.Increment(ref _sequence);
            }
            catch
            {
                _queue.Release(slot);
                return false;
            }
            bool published = _queue.Publish(slot);
            if (published)
            {
                _lastAcceptedCaptureTicks = captureTicks;
                _lastAcceptedGeneration = generation;
            }
            return published;
        }

        /// <summary>
        /// Same as PublishFrame but reuses an already-locked capture view, so
        /// the hot capture buffer is locked once for both fingerprinting/scaling
        /// and YOLO ROI copy.
        /// </summary>
        internal unsafe bool PublishFrame(global::FrameSource source, Rectangle captureOrigin, Rectangle roi, long captureTicks, int generation)
        {
            if (_stopRequested || _state != StateReady || source == null) return false;
            if (roi.Width <= 0 || roi.Height <= 0) return false;
            int captureFps = _cfg.CaptureFps;
            if (captureFps > 0)
            {
                long minInterval = Math.Max(1L, Stopwatch.Frequency / captureFps);
                if (generation == _lastAcceptedGeneration &&
                    captureTicks - _lastAcceptedCaptureTicks < minInterval)
                    return true;
            }
            int bytes = checked(roi.Width * roi.Height * 3);
            YoloFrameSlot slot = _queue.Acquire(bytes);
            if (slot == null) return false;
            try
            {
                int sx = roi.X - captureOrigin.X, sy = roi.Y - captureOrigin.Y;
                if (sx < 0 || sy < 0 || sx + roi.Width > source.Width || sy + roi.Height > source.Height)
                {
                    _queue.Release(slot);
                    return false;
                }
                int stride = source.Stride;
                byte* basePtr = source.Scan0;
                int rowBytes = roi.Width * 3;
                for (int y = 0; y < roi.Height; y++)
                    Marshal.Copy((IntPtr)(basePtr + (long)(sy + y) * stride + sx * 3), slot.Buffer, y * rowBytes, rowBytes);
                slot.Width = roi.Width;
                slot.Height = roi.Height;
                slot.CaptureTicks = captureTicks;
                slot.Generation = generation;
                slot.Sequence = Interlocked.Increment(ref _sequence);
            }
            catch
            {
                _queue.Release(slot);
                return false;
            }
            bool published = _queue.Publish(slot);
            if (published)
            {
                _lastAcceptedCaptureTicks = captureTicks;
                _lastAcceptedGeneration = generation;
            }
            return published;
        }

        private void Worker()
        {
            CrosshairDetector detector = null;
            bool failedReported = false;
            try
            {
                try
                {
                    detector = new CrosshairDetector(_cfg, _modelPath, _log);
                }
                catch (Exception ex)
                {
                    _state = StateFailed;
                    string msg = Friendly(ex);
                    _log("⚠ YOLO 模型加载失败：" + msg);
                    if (!_stopRequested)
                    {
                        failedReported = true;
                        SafeCallback(delegate { _onFailed(_epoch, msg); });
                    }
                    return;
                }
                _detector = detector;
                if (_stopRequested)
                {
                    _state = StateStopped;
                    return;
                }
                _state = StateReady;
                _log("YOLO 推理后端=" + detector.ActiveBackend + "；模型结构=" + detector.ModelKindName + "；模型=" + _modelPath
                    + "；阈值=" + _cfg.ConfidenceThreshold.ToString("0.000", CultureInfo.InvariantCulture)
                    + "；爆头阈值=" + _cfg.HeadshotConfidenceThreshold.ToString("0.000", CultureInfo.InvariantCulture)
                    + "；输入=" + _cfg.InputSize + "；窗口=" + _cfg.Hits + "/" + _cfg.Window
                    + "；冷却=" + _cfg.CooldownMs + "ms；再武装=" + _cfg.RearmMs + "ms；队列=" + _cfg.QueueCapacity);
                SafeCallback(delegate { _onReady(_epoch, detector.BackendSummary); });

                CrosshairTriggerGate gate = new CrosshairTriggerGate(_cfg.Window, _cfg.Hits, _cfg.CooldownMs, _cfg.RearmMs);
                int gateGeneration = -1;
                int consecutiveFailures = 0;
                long lastStatsTicks = Stopwatch.GetTimestamp();

                while (!_stopRequested)
                {
                    if (_gateResetPending)
                    {
                        gate.Reset();
                        _gateResetPending = false;
                        gateGeneration = _latestGeneration;
                    }
                    YoloFrameSlot slot;
                    if (!_queue.TryTake(250, out slot))
                    {
                        MaybeLogStats(ref lastStatsTicks);
                        continue;
                    }
                    try
                    {
                        if (slot.Generation != _latestGeneration)
                        {
                            _queue.Release(slot);
                            continue;
                        }
                        if (gateGeneration != slot.Generation)
                        {
                            gate.Reset();
                            gateGeneration = slot.Generation;
                            _gateResetPending = false;
                        }
                        long dequeueTicks = Stopwatch.GetTimestamp();
                        CrosshairFrame frame = new CrosshairFrame
                        {
                            Bgr = slot.Buffer,
                            Width = slot.Width,
                            Height = slot.Height,
                            Generation = slot.Generation,
                            CaptureTicks = slot.CaptureTicks
                        };
                        CrosshairDetection det;
                        try
                        {
                            det = detector.Detect(frame);
                            consecutiveFailures = 0;
                        }
                        catch (Exception ex)
                        {
                            consecutiveFailures++;
                            _log("⚠ YOLO 推理异常(" + consecutiveFailures + "/" + MaxConsecutiveFailures + ")：" + Friendly(ex));
                            _queue.Release(slot);
                            if (consecutiveFailures >= MaxConsecutiveFailures && !_stopRequested)
                            {
                                string msg = "连续推理失败 " + consecutiveFailures + " 次：" + Friendly(ex);
                                _state = StateFailed;
                                failedReported = true;
                                _log("⚠ YOLO 推理已停止：" + msg);
                                SafeCallback(delegate { _onFailed(_epoch, msg); });
                                break;
                            }
                            continue;
                        }
                        long inferDoneTicks = Stopwatch.GetTimestamp();
                        _lastDetected = det.Detected;
                        if (det.Detected) Interlocked.Exchange(ref _lastDetectedTicks, inferDoneTicks);
                        double queueWaitMs = Ms(slot.CaptureTicks, dequeueTicks);
                        double inferMs = Ms(dequeueTicks, inferDoneTicks);
                        _stats.RecordFrame(queueWaitMs, inferMs, det.Detected);

                        if (slot.Generation != _latestGeneration || _stopRequested)
                        {
                            _queue.Release(slot);
                            continue;
                        }
                        double nowMs = Ms(_clockZero, inferDoneTicks);
                        double captureMs = Ms(_clockZero, slot.CaptureTicks);
                        CrosshairTriggerGate.TriggerEvent ev = gate.Observe(det.Detected, det.ClassId, nowMs, slot.CaptureTicks);
                        if (ev != null)
                        {
                            double windowSpanMs = Ms(ev.FirstHitCaptureTicks, inferDoneTicks);
                            YoloTriggerInfo info = new YoloTriggerInfo
                            {
                                Epoch = _epoch,
                                Generation = slot.Generation,
                                ClassId = ev.ClassId,
                                ClassName = ev.ClassId == 1 ? "crosshair_headshot" : "crosshair_normal",
                                Confidence = det.Confidence,
                                BBox = det.BBox,
                                WindowSize = ev.WindowSize,
                                WindowHits = ev.WindowHits,
                                QueueWaitMs = queueWaitMs,
                                InferMs = inferMs,
                                WindowSpanMs = windowSpanMs,
                                NowMs = Environment.TickCount
                            };
                            info.TimingText = string.Format(CultureInfo.InvariantCulture,
                                "YOLO类别={0} 置信度={1:F3} bbox={2} 本帧推理={3:F2}ms 排队={4:F2}ms 窗口命中={5}/{6} 窗口首命中到本帧推理={7:F2}ms",
                                info.ClassName, info.Confidence, FormatBox(info.BBox), inferMs, queueWaitMs, ev.WindowHits, ev.WindowSize, windowSpanMs);
                            long submitStart = Stopwatch.GetTimestamp();
                            try { _onTrigger(info); }
                            catch (Exception ex) { _log("⚠ YOLO 触发回调异常：" + Friendly(ex)); }
                            long submitEnd = Stopwatch.GetTimestamp();
                            double e2eMs = Ms(ev.FirstHitCaptureTicks, submitEnd);
                            double submitMs = Ms(submitStart, submitEnd);
                            _stats.RecordTrigger(e2eMs, submitMs, ev.ClassId, det.Confidence);
                            _log(string.Format(CultureInfo.InvariantCulture,
                                "[YOLO] 触发 类别={0} 置信度={1:F3} bbox={2} 本帧推理={3:F2}ms 排队={4:F2}ms 窗口={5}/{6} 端到端提交={7:F2}ms（窗口首次命中帧抓屏→PlaySoundFile提交返回，回调={8:F2}ms）",
                                info.ClassName, info.Confidence, FormatBox(info.BBox), inferMs, queueWaitMs, ev.WindowHits, ev.WindowSize, e2eMs, submitMs));
                        }
                        _queue.Release(slot);
                        MaybeLogStats(ref lastStatsTicks);
                    }
                    catch (Exception ex)
                    {
                        _queue.Release(slot);
                        _log("⚠ YOLO 帧处理异常：" + Friendly(ex));
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_stopRequested)
                {
                    string msg = "推理线程异常退出：" + Friendly(ex);
                    _state = StateFailed;
                    _log("⚠ YOLO " + msg);
                    if (!failedReported)
                    {
                        failedReported = true;
                        SafeCallback(delegate { _onFailed(_epoch, msg); });
                    }
                }
            }
            finally
            {
                if (detector != null) { try { detector.Dispose(); } catch { } }
                _detector = null;
                if (_stopRequested) _state = StateStopped;
                else if (_state == StateReady) _state = StateFailed;
                _queue.Clear();
            }
        }

        private void SafeCallback(Action a)
        {
            try { a(); }
            catch (Exception ex) { _log("⚠ YOLO 状态回调异常：" + Friendly(ex)); }
        }

        private static string Friendly(Exception ex)
        {
            Exception e = ex;
            while (e is System.Reflection.TargetInvocationException && e.InnerException != null) e = e.InnerException;
            if (e is TypeInitializationException && e.InnerException != null) e = e.InnerException;
            string msg = e.Message == null ? "" : e.Message.Replace("\r", " ").Replace("\n", " ");
            if (msg.Length > 300) msg = msg.Substring(0, 300) + "…";
            return e.GetType().Name + ": " + msg;
        }

        private static string FormatBox(RectangleF? box)
        {
            if (!box.HasValue) return "none";
            RectangleF b = box.Value;
            return string.Format(CultureInfo.InvariantCulture, "({0:F1},{1:F1},{2:F1},{3:F1})", b.X, b.Y, b.Width, b.Height);
        }

        private void MaybeLogStats(ref long lastStatsTicks)
        {
            long now = Stopwatch.GetTimestamp();
            if (Ms(lastStatsTicks, now) < 5000.0) return;
            lastStatsTicks = now;
            int depth, peak, cap; long dropped, enq, deq;
            _queue.Snapshot(out depth, out peak, out cap, out dropped, out enq, out deq);
            long frames, detections, triggers;
            double inferAvg, inferP95, inferMax, waitAvg, waitP95, e2eAvg, e2eP95, e2eMax;
            _stats.Snapshot(out frames, out detections, out triggers,
                out inferAvg, out inferP95, out inferMax, out waitAvg, out waitP95,
                out e2eAvg, out e2eP95, out e2eMax);
            long ws = 0, managed = 0;
            try { ws = Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024); } catch { }
            try { managed = GC.GetTotalMemory(false) / (1024 * 1024); } catch { }
            string inf = frames > 0 ? string.Format(CultureInfo.InvariantCulture, "avg={0:F2} p95={1:F2} max={2:F2}", inferAvg, inferP95, inferMax) : "-";
            string wait = frames > 0 ? string.Format(CultureInfo.InvariantCulture, "avg={0:F2} p95={1:F2}", waitAvg, waitP95) : "-";
            string e2e = triggers > 0 ? string.Format(CultureInfo.InvariantCulture, "avg={0:F2} p95={1:F2} max={2:F2}", e2eAvg, e2eP95, e2eMax) : "-";
            _log(string.Format(CultureInfo.InvariantCulture,
                "[YOLO] 统计: 入队={0} 丢弃={1} 推理={2} 检出={3} 触发={4} 队列={5}/{6} 峰值={7} 推理ms({8}) 排队ms({9}) 端到端ms({10}) 工作集={11}MB 托管堆={12}MB",
                enq, dropped, frames, detections, triggers, depth, cap, peak, inf, wait, e2e, ws, managed));
        }

        private sealed class Stats
        {
            private readonly object _sync = new object();
            private const int Ring = 512;
            private readonly double[] _infer = new double[Ring];
            private readonly double[] _wait = new double[Ring];
            private readonly double[] _e2e = new double[Ring];
            private int _nInfer, _nextInfer, _nE2e, _nextE2e;
            private long _frames, _detections, _triggers;

            public void RecordFrame(double waitMs, double inferMs, bool detected)
            {
                lock (_sync)
                {
                    _frames++;
                    if (detected) _detections++;
                    _infer[_nextInfer] = inferMs;
                    _wait[_nextInfer] = waitMs;
                    _nextInfer = (_nextInfer + 1) % Ring;
                    if (_nInfer < Ring) _nInfer++;
                }
            }

            public void RecordTrigger(double e2eMs, double submitMs, int classId, float confidence)
            {
                lock (_sync)
                {
                    _triggers++;
                    _e2e[_nextE2e] = e2eMs;
                    _nextE2e = (_nextE2e + 1) % Ring;
                    if (_nE2e < Ring) _nE2e++;
                }
            }

            public void Snapshot(out long frames, out long detections, out long triggers,
                out double inferAvg, out double inferP95, out double inferMax,
                out double waitAvg, out double waitP95,
                out double e2eAvg, out double e2eP95, out double e2eMax)
            {
                lock (_sync)
                {
                    frames = _frames; detections = _detections; triggers = _triggers;
                    double[] inf = new double[_nInfer];
                    Array.Copy(_infer, inf, _nInfer);
                    double[] wait = new double[_nInfer];
                    Array.Copy(_wait, wait, _nInfer);
                    double[] e2e = new double[_nE2e];
                    Array.Copy(_e2e, e2e, _nE2e);
                    Summarize(inf, out inferAvg, out inferP95, out inferMax);
                    Summarize(wait, out waitAvg, out waitP95, out _);
                    Summarize(e2e, out e2eAvg, out e2eP95, out e2eMax);
                }
            }

            private static void Summarize(double[] values, out double avg, out double p95, out double max)
            {
                avg = 0; p95 = 0; max = 0;
                if (values == null || values.Length == 0) return;
                double sum = 0;
                for (int i = 0; i < values.Length; i++) { sum += values[i]; if (values[i] > max) max = values[i]; }
                avg = sum / values.Length;
                Array.Sort(values);
                int idx = (int)Math.Ceiling(values.Length * 0.95) - 1;
                if (idx < 0) idx = 0;
                if (idx >= values.Length) idx = values.Length - 1;
                p95 = values[idx];
            }
        }
    }
}
