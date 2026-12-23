using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace CrosshairYolo
{
    /// <summary>
    /// ONNX Runtime detector for the two-class kill-marker model. Supports the
    /// original YOLO11s/YOLOv8n raw head and the single-scale FastestDet head. The input
    /// frame is already cropped to the configured ROI; this class only resizes,
    /// runs inference and decodes the raw detection head.
    /// </summary>
    public sealed class CrosshairDetector : IDisposable
    {
        private const float PadValue = 114f / 255f;
        private const int NumClasses = 2;

        private readonly YoloConfig _cfg;
        private readonly string _modelPath;
        private readonly Action<string> _log;
        private SessionOptions _sessionOptions;
        private InferenceSession _session;
        private string _inputName;
        private string _outputName;
        private int[] _inputDims;
        private int[] _outputDims;
        private bool _channelsFirst;
        private bool _fastestDet;
        private bool _yolov8n;
        private int _anchors;
        private int _gridW, _gridH;
        private float[] _input;
        private DenseTensor<float> _inputTensor;
        private NamedOnnxValue _inputValue;
        private NamedOnnxValue[] _inputValues;
        private string _backend;
        private string _backendNotes;
        private string _classNameSummary;
        private string _warmupBackend;
        private double _warmupMs;

        private int _prepW = -1, _prepH = -1;
        private int _newW, _newH, _padX, _padY;
        private float _scale;
        private int[] _x0, _x1, _y0, _y1;
        private float[] _wx, _wy;
        private bool _disposed;

        public string ActiveBackend { get { return _backend; } }
        public string ModelKindName { get { return _fastestDet ? "FastestDet" : (_yolov8n ? "YOLOv8n" : "YOLO11s"); } }
        public string BackendSummary
        {
            get
            {
                return _backend + (_backendNotes.Length > 0 ? "（" + _backendNotes + "）" : "")
                    + (_classNameSummary.Length > 0 ? "；" + _classNameSummary : "");
            }
        }
        public int InputSize { get { return _cfg.InputSize; } }
        public int Anchors { get { return _anchors; } }

        public CrosshairDetector(YoloConfig cfg, string modelPath, Action<string> log)
        {
            if (cfg == null) throw new YoloInitException("YOLO 配置为空");
            if (string.IsNullOrEmpty(modelPath)) throw new YoloInitException("YOLO 模型路径为空");
            if (!System.IO.File.Exists(modelPath)) throw new YoloInitException("YOLO 模型文件不存在：" + modelPath);
            _cfg = cfg;
            _modelPath = modelPath;
            _log = log ?? delegate { };

            string runtimeStack = OrtNativeRuntime.Select(cfg.Device, _log);
            string gpuNote = null;
            bool wantsGpu = !string.Equals(cfg.Device, "cpu", StringComparison.OrdinalIgnoreCase);
            if (wantsGpu && OrtNativeRuntime.CudaDevicesHiddenOnNvidia())
            {
                // DirectML can terminate the process in this NVIDIA configuration;
                // the CPU EP is the safe fallback (and preserves the old behavior of
                // CUDA_VISIBLE_DEVICES=-1 serving as a "no GPU" test switch).
                wantsGpu = false;
                gpuNote = "CUDA_VISIBLE_DEVICES 隐藏了 CUDA；为避免 NVIDIA 环境下 DirectML 异常，本次改用 CPU";
                _log(gpuNote);
            }
            if (wantsGpu)
            {
                // One native stack can be loaded per process. If config was changed
                // from cuda to dml (or back) after startup, keep the loaded stack until
                // restart; OrtNativeRuntime.Select already logged the pending change.
                string wantedProvider = runtimeStack == "cuda"
                    ? OrtNativeRuntime.CudaExecutionProviderName : OrtNativeRuntime.DmlExecutionProviderName;

                string[] providers = null;
                try { providers = OrtEnv.Instance().GetAvailableProviders(); }
                catch (Exception ex) { gpuNote = "无法读取可用执行后端：" + Short(ex); }
                bool providerListed = false;
                if (providers != null)
                {
                    for (int i = 0; i < providers.Length; i++)
                        if (string.Equals(providers[i], wantedProvider, StringComparison.OrdinalIgnoreCase))
                            providerListed = true;
                }
                if (gpuNote == null && !providerListed)
                    gpuNote = "ONNX Runtime 未包含 " + wantedProvider + "（当前原生运行库=" + runtimeStack + "）";
                if (gpuNote == null)
                {
                    try
                    {
                        InitializeBackend(wantedProvider);
                    }
                    catch (Exception ex)
                    {
                        gpuNote = wantedProvider + " 初始化失败：" + Short(ex);
                        CleanupSession();
                    }
                }
            }
            if (_session == null)
            {
                try
                {
                    InitializeBackend("CPUExecutionProvider");
                }
                catch (Exception ex)
                {
                    CleanupSession();
                    throw new YoloInitException("ONNX Runtime 初始化失败（CPU）：" + Short(ex) + (gpuNote != null ? "；" + gpuNote : ""), ex);
                }
            }
            _backendNotes = gpuNote ?? "";
            _log("YOLO 模型加载成功：" + _modelPath + "  " + _warmupBackend + "  预热=" + _warmupMs.ToString("F1") + "ms"
                + (_backendNotes.Length > 0 ? "  GPU说明=" + _backendNotes : ""));
        }

        private void InitializeBackend(string backendName)
        {
            try
            {
                _session = CreateSession(backendName);
                ValidateModel();
                _classNameSummary = ReadClassSummary();
                // Warm up once so GPU/CPU kernels and arenas are allocated
                // before the first live frame is timed.
                Stopwatch sw = Stopwatch.StartNew();
                using (IDisposableReadOnlyCollection<DisposableNamedOnnxValue> warm = _session.Run(_inputValues))
                {
                    for (int i = 0; i < warm.Count; i++) { }
                }
                sw.Stop();
                _warmupMs = sw.Elapsed.TotalMilliseconds;
                _backend = backendName;
                _warmupBackend = "后端=" + _backend + " 模型=" + ModelKindName + " 输入=" + _inputName + " 输出=" + _outputName
                    + " 输出形状=" + string.Join("x", Array.ConvertAll(_outputDims, delegate(int v) { return v.ToString(CultureInfo.InvariantCulture); }))
                    + "（class=0 普通 / class=1 爆头）";
            }
            catch
            {
                CleanupSession();
                throw;
            }
        }

        private void CleanupSession()
        {
            try { if (_session != null) { _session.Dispose(); } } catch { }
            _session = null;
            try { if (_sessionOptions != null) { _sessionOptions.Dispose(); } } catch { }
            _sessionOptions = null;
            _inputValue = null; _inputValues = null; _inputTensor = null; _input = null;
            _inputDims = null; _outputDims = null;
        }

        private static string Short(Exception ex)
        {
            Exception e = ex;
            while (e is System.Reflection.TargetInvocationException && e.InnerException != null) e = e.InnerException;
            if (e is TypeInitializationException && e.InnerException != null) e = e.InnerException;
            string msg = e.Message == null ? "" : e.Message.Replace("\r", " ").Replace("\n", " ");
            if (msg.Length > 360) msg = msg.Substring(0, 360) + "…";
            return e.GetType().Name + ": " + msg;
        }

        private SessionOptions CreateSessionOptions()
        {
            SessionOptions so = new SessionOptions();
            so.GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL;
            so.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
            so.EnableMemoryPattern = true;
            so.EnableCpuMemArena = true;
            // CPU fallback must leave headroom for the capture and audio threads.
            so.IntraOpNumThreads = Math.Max(1, Math.Min(4, Environment.ProcessorCount));
            so.InterOpNumThreads = 1;
            return so;
        }

        private InferenceSession CreateSession(string executionProvider)
        {
            SessionOptions so = CreateSessionOptions();
            _sessionOptions = so;
            if (string.Equals(executionProvider, OrtNativeRuntime.CudaExecutionProviderName, StringComparison.OrdinalIgnoreCase))
            {
                // Prefer CUDA device 0. If CUDA/cuDNN DLLs are missing the
                // constructor or this call throws and the caller retries on CPU.
                if (_cfg.CudaMemoryOptimized)
                {
                    // Quality-neutral memory limits: cap cuDNN's per-conv workspace
                    // to 32 MB instead of its maximum (which can reach several GB),
                    // and grow the CUDA arena only by the amount actually requested.
                    using (OrtCUDAProviderOptions cudaOptions = new OrtCUDAProviderOptions())
                    {
                        cudaOptions.UpdateOptions(new Dictionary<string, string>
                        {
                            { "cudnn_conv_use_max_workspace", "0" },
                            { "arena_extend_strategy", "kSameAsRequested" }
                        });
                        so.AppendExecutionProvider_CUDA(cudaOptions);
                    }
                    _log("CUDA 显存优化=开（cuDNN 卷积工作区上限 32MB，按需扩容；模型和阈值不变）");
                }
                else
                {
                    _log("CUDA 显存优化=关（使用 ORT 默认显存策略）");
                    so.AppendExecutionProvider_CUDA(0);
                }
            }
            else if (string.Equals(executionProvider, OrtNativeRuntime.DmlExecutionProviderName, StringComparison.OrdinalIgnoreCase))
            {
                // The DirectML native runtime also contains the CPU EP. A DML
                // initialization failure is handled by the same CPU fallback.
                // DirectML does not use memory-pattern / parallel execution features.
                so.EnableMemoryPattern = false;
                so.AppendExecutionProvider_DML(0);
            }
            return new InferenceSession(_modelPath, so);
        }

        private void ValidateModel()
        {
            IReadOnlyList<string> ins = _session.InputNames;
            IReadOnlyList<string> outs = _session.OutputNames;
            if (ins == null || ins.Count != 1) throw new InvalidOperationException("检测模型必须恰好有 1 个输入，实际=" + (ins == null ? 0 : ins.Count));
            if (outs == null || outs.Count != 1) throw new InvalidOperationException("检测模型必须恰好有 1 个输出（导出时关闭内嵌 NMS），实际=" + (outs == null ? 0 : outs.Count));
            _inputName = ins[0];
            _outputName = outs[0];
            _inputDims = _session.InputMetadata[_inputName].Dimensions;
            _outputDims = _session.OutputMetadata[_outputName].Dimensions;
            Type inType = _session.InputMetadata[_inputName].ElementType;
            Type outType = _session.OutputMetadata[_outputName].ElementType;
            if (inType != typeof(float) || outType != typeof(float))
                throw new InvalidOperationException("检测模型输入/输出必须是 float32，实际=" + inType + "/" + outType);
            if (_inputDims == null || _inputDims.Length != 4)
                throw new InvalidOperationException("检测模型输入必须是 4 维 NCHW");
            if (_inputDims[0] != 1) throw new InvalidOperationException("检测模型输入 batch 必须为 1，实际=" + _inputDims[0]);
            if (_inputDims[1] != 3) throw new InvalidOperationException("检测模型输入通道必须为 3，实际=" + _inputDims[1]);
            if (_inputDims[2] != _cfg.InputSize || _inputDims[3] != _cfg.InputSize)
                throw new InvalidOperationException("检测模型输入尺寸与配置不一致：模型=" + _inputDims[2] + "x" + _inputDims[3] + "，配置=" + _cfg.InputSize + "x" + _cfg.InputSize);
            if (_outputDims == null || _outputDims.Length < 3)
                throw new InvalidOperationException("检测模型输出维度不足：[" + DimsText(_outputDims) + "]");

            int expectedAnchors = ExpectedAnchors(_cfg.InputSize);
            int channels = 4 + NumClasses;
            bool yoloShape = _outputDims.Length == 3 &&
                ((_outputDims[0] == 1 && _outputDims[1] == channels && _outputDims[2] == expectedAnchors) ||
                 (_outputDims[0] == 1 && _outputDims[1] == expectedAnchors && _outputDims[2] == channels));
            int grid = _cfg.InputSize / 16;
            bool fastestShape = _outputDims.Length == 4 && _outputDims[0] == 1 &&
                _outputDims[1] == 5 + NumClasses && _outputDims[2] == grid && _outputDims[3] == grid;

            string requested = (_cfg.ModelArch ?? "auto").Trim().ToLowerInvariant();
            if (requested == "fastestdet" && !fastestShape)
                throw new InvalidOperationException("配置为 模型结构=fastestdet，但 ONNX 输出形状不匹配：[" + DimsText(_outputDims)
                    + "]，期望 [1," + (5 + NumClasses) + "," + grid + "," + grid + "]");
            if ((requested == "yolo11s" || requested == "yolov8n") && !yoloShape)
                throw new InvalidOperationException("配置为 模型结构=" + requested + "，但 ONNX 输出形状不匹配：[" + DimsText(_outputDims)
                    + "]，期望 [1," + channels + "," + expectedAnchors + "] 或 [1," + expectedAnchors + "," + channels + "]");
            if (requested == "auto")
            {
                if (!fastestShape && !yoloShape)
                    throw new InvalidOperationException("ONNX 输出形状不受支持：[" + DimsText(_outputDims)
                        + "]；需要 YOLO11s 的 [1,6,anchors] 或 FastestDet 的 [1,7," + grid + "," + grid + "]");
            }

            _fastestDet = requested == "fastestdet" || (requested == "auto" && fastestShape && !yoloShape);
            _yolov8n = requested == "yolov8n";
            if (_fastestDet)
            {
                _gridW = _outputDims[3];
                _gridH = _outputDims[2];
                _anchors = 0;
            }
            else
            {
                _anchors = expectedAnchors;
                if (_outputDims[1] == channels && _outputDims[2] == expectedAnchors)
                    _channelsFirst = true;
                else if (_outputDims[1] == expectedAnchors && _outputDims[2] == channels)
                    _channelsFirst = false;
                else
                    throw new InvalidOperationException("YOLO11s/YOLOv8n 输出形状不受支持：[" + DimsText(_outputDims) + "]；请用 export_onnx.py（nms=False, dynamic=False, imgsz=" + _cfg.InputSize + "）重新导出");
            }
            _input = new float[3 * _cfg.InputSize * _cfg.InputSize];
            _inputTensor = new DenseTensor<float>(_input, new[] { 1, 3, _cfg.InputSize, _cfg.InputSize });
            _inputValue = NamedOnnxValue.CreateFromTensor(_inputName, _inputTensor);
            _inputValues = new[] { _inputValue };
        }

        private static string DimsText(int[] dims)
        {
            if (dims == null) return "";
            return string.Join("x", Array.ConvertAll(dims, delegate(int v) { return v.ToString(CultureInfo.InvariantCulture); }));
        }

        private static int ExpectedAnchors(int size)
        {
            int a = size / 8, b = size / 16, c = size / 32;
            return a * a + b * b + c * c;
        }

        private string ReadClassSummary()
        {
            try
            {
                IDictionary<string, string> map = _session.ModelMetadata.CustomMetadataMap;
                if (map == null) return "";
                foreach (KeyValuePair<string, string> kv in map)
                {
                    if (kv.Key == null) continue;
                    if (kv.Key.IndexOf("name", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string v = (kv.Value ?? "").Replace("\r", " ").Replace("\n", " ");
                        if (v.Length > 160) v = v.Substring(0, 160) + "…";
                        return "类别元数据=" + v;
                    }
                }
            }
            catch { }
            return "";
        }

        /// <summary>Thread-confined inference. Do not call concurrently on the same instance.</summary>
        public CrosshairDetection Detect(CrosshairFrame frame)
        {
            if (_disposed) throw new ObjectDisposedException("CrosshairDetector");
            if (frame == null || frame.Bgr == null) throw new ArgumentNullException("frame");
            if (frame.Width <= 0 || frame.Height <= 0) throw new ArgumentException("ROI 尺寸无效");
            if (frame.Bgr.Length < frame.Width * frame.Height * 3) throw new ArgumentException("ROI 像素缓冲区长度不足");

            Preprocess(frame);
            CrosshairDetection result;
            using (IDisposableReadOnlyCollection<DisposableNamedOnnxValue> values = _session.Run(_inputValues))
            {
                if (values == null || values.Count != 1) throw new InvalidOperationException("YOLO 推理没有返回唯一输出");
                // Run() already hands back a DenseTensor over the native output. Reading
                // it directly avoids ToDenseTensor()'s ~200 KB clone into the LOH on
                // every inference. The tensor stays valid until this using block exits,
                // and Decode copies only the few scalars it actually needs.
                Tensor<float> tensor = values[0].AsTensor<float>();
                DenseTensor<float> output = tensor as DenseTensor<float>;
                if (output == null) output = tensor.ToDenseTensor();
                result = Decode(output, frame);
            }
            return result;
        }

        private void Preprocess(CrosshairFrame frame)
        {
            int S = _cfg.InputSize;
            if (_prepW != frame.Width || _prepH != frame.Height)
            {
                _prepW = frame.Width; _prepH = frame.Height;
                if (_fastestDet)
                {
                    // FastestDet training/export uses a direct square resize and
                    // BGR channel order; there is no letterbox padding.
                    _newW = S; _newH = S; _padX = 0; _padY = 0; _scale = 1f;
                }
                else
                {
                    _scale = Math.Min((float)S / frame.Width, (float)S / frame.Height);
                    _newW = Math.Max(1, (int)Math.Round(frame.Width * _scale));
                    _newH = Math.Max(1, (int)Math.Round(frame.Height * _scale));
                    if (_newW > S) _newW = S;
                    if (_newH > S) _newH = S;
                    _padX = (S - _newW) / 2;
                    _padY = (S - _newH) / 2;
                }
                _x0 = new int[_newW]; _x1 = new int[_newW]; _wx = new float[_newW];
                _y0 = new int[_newH]; _y1 = new int[_newH]; _wy = new float[_newH];
                for (int x = 0; x < _newW; x++)
                {
                    float sx = (x + 0.5f) * frame.Width / _newW - 0.5f;
                    if (sx < 0f) sx = 0f;
                    int x0 = (int)sx;
                    if (x0 >= frame.Width - 1) { x0 = frame.Width - 1; _x0[x] = x0; _x1[x] = x0; _wx[x] = 0f; }
                    else { _x0[x] = x0; _x1[x] = x0 + 1; _wx[x] = sx - x0; }
                }
                for (int y = 0; y < _newH; y++)
                {
                    float sy = (y + 0.5f) * frame.Height / _newH - 0.5f;
                    if (sy < 0f) sy = 0f;
                    int y0 = (int)sy;
                    if (y0 >= frame.Height - 1) { y0 = frame.Height - 1; _y0[y] = y0; _y1[y] = y0; _wy[y] = 0f; }
                    else { _y0[y] = y0; _y1[y] = y0 + 1; _wy[y] = sy - y0; }
                }
                // Reset the tensor once whenever geometry changes; the padding
                // areas are then valid for every frame with this ROI size.
                for (int i = 0; i < _input.Length; i++) _input[i] = PadValue;
            }

            byte[] src = frame.Bgr;
            int stride = frame.Width * 3;
            int plane = S * S;
            for (int y = 0; y < _newH; y++)
            {
                int srcRow0 = _y0[y] * stride;
                int srcRow1 = _y1[y] * stride;
                float wy = _wy[y];
                int dstRow = (_padY + y) * S + _padX;
                for (int x = 0; x < _newW; x++)
                {
                    int xa = _x0[x] * 3, xb = _x1[x] * 3;
                    float wx = _wx[x];
                    int o00 = srcRow0 + xa, o10 = srcRow0 + xb, o01 = srcRow1 + xa, o11 = srcRow1 + xb;
                    float b0 = src[o00] + (src[o10] - src[o00]) * wx;
                    float b1 = src[o01] + (src[o11] - src[o01]) * wx;
                    float g0 = src[o00 + 1] + (src[o10 + 1] - src[o00 + 1]) * wx;
                    float g1 = src[o01 + 1] + (src[o11 + 1] - src[o01 + 1]) * wx;
                    float r0 = src[o00 + 2] + (src[o10 + 2] - src[o00 + 2]) * wx;
                    float r1 = src[o01 + 2] + (src[o11 + 2] - src[o01 + 2]) * wx;
                    float b = (b0 + (b1 - b0) * wy) / 255f;
                    float g = (g0 + (g1 - g0) * wy) / 255f;
                    float r = (r0 + (r1 - r0) * wy) / 255f;
                    int di = dstRow + x;
                    if (_fastestDet)
                    {
                        _input[di] = b;
                        _input[di + plane] = g;
                        _input[di + plane + plane] = r;
                    }
                    else
                    {
                        _input[di] = r;
                        _input[di + plane] = g;
                        _input[di + plane + plane] = b;
                    }
                }
            }
        }

        private CrosshairDetection Decode(DenseTensor<float> output, CrosshairFrame frame)
        {
            if (_fastestDet) return DecodeFastestDet(output, frame);
            int expected = (4 + NumClasses) * _anchors;
            if (output.Length != expected)
                throw new InvalidOperationException("YOLO 输出元素数与校验时不一致：" + output.Length + " vs " + expected);
            // DenseTensor owns its buffer; use its span directly (no extra copy).
            ReadOnlySpan<float> span = output.Buffer.Span;
            float best0 = -1f, best1 = -1f;
            int idx0 = -1, idx1 = -1, bestIdx = -1, bestClass = -1, n = _anchors;
            int N = n;
            for (int i = 0; i < N; i++)
            {
                float s0, s1;
                if (_channelsFirst) { s0 = span[(4) * N + i]; s1 = span[(5) * N + i]; }
                else { s0 = span[i * 6 + 4]; s1 = span[i * 6 + 5]; }
                if (float.IsNaN(s0) && float.IsNaN(s1)) continue;
                if (!float.IsNaN(s0) && s0 > best0) { best0 = s0; idx0 = i; }
                if (!float.IsNaN(s1) && s1 > best1) { best1 = s1; idx1 = i; }
            }
            float best = -1f;
            if (_yolov8n)
            {
                // YOLOv8n exposes independent class scores; allow the two classes
                // to use separately calibrated thresholds and pick the strongest
                // class that actually passes its threshold.
                bool ok0 = idx0 >= 0 && best0 >= _cfg.ConfidenceThreshold;
                bool ok1 = idx1 >= 0 && best1 >= _cfg.HeadshotConfidenceThreshold;
                if (!ok0 && !ok1) return CrosshairDetection.None();
                if (ok0 && (!ok1 || best0 >= best1)) { best = best0; bestIdx = idx0; bestClass = 0; }
                else { best = best1; bestIdx = idx1; bestClass = 1; }
            }
            else
            {
                if (idx0 < 0 && idx1 < 0) return CrosshairDetection.None();
                if (idx0 >= 0 && (idx1 < 0 || best0 >= best1)) { best = best0; bestIdx = idx0; bestClass = 0; }
                else { best = best1; bestIdx = idx1; bestClass = 1; }
                if (best < _cfg.ConfidenceThreshold) return CrosshairDetection.None();
            }
            if (bestIdx < 0 || best < 0f) return CrosshairDetection.None();

            float cx, cy, w, h;
            if (_channelsFirst)
            {
                cx = span[bestIdx]; cy = span[N + bestIdx]; w = span[2 * N + bestIdx]; h = span[3 * N + bestIdx];
            }
            else
            {
                int b = bestIdx * 6; cx = span[b]; cy = span[b + 1]; w = span[b + 2]; h = span[b + 3];
            }
            if (float.IsNaN(cx) || float.IsNaN(cy) || float.IsNaN(w) || float.IsNaN(h) || w <= 0f || h <= 0f)
                return CrosshairDetection.None();
            float x1 = ((cx - w * 0.5f) - _padX) / _scale;
            float y1 = ((cy - h * 0.5f) - _padY) / _scale;
            float x2 = ((cx + w * 0.5f) - _padX) / _scale;
            float y2 = ((cy + h * 0.5f) - _padY) / _scale;
            if (x1 < 0f) x1 = 0f; if (y1 < 0f) y1 = 0f;
            if (x2 > frame.Width) x2 = frame.Width; if (y2 > frame.Height) y2 = frame.Height;
            if (x2 <= x1 || y2 <= y1) return CrosshairDetection.None();
            return new CrosshairDetection
            {
                Detected = true,
                ClassId = bestClass,
                Confidence = best,
                BBox = new RectangleF(x1, y1, x2 - x1, y2 - y1)
            };
        }

        private CrosshairDetection DecodeFastestDet(DenseTensor<float> output, CrosshairFrame frame)
        {
            int W = _gridW, H = _gridH;
            int plane = W * H;
            int expected = (5 + NumClasses) * plane;
            if (output.Length != expected)
                throw new InvalidOperationException("FastestDet 输出元素数与校验时不一致：" + output.Length + " vs " + expected);
            ReadOnlySpan<float> span = output.Buffer.Span;
            double best = -1.0; int bestIdx = -1, bestClass = -1;
            for (int i = 0; i < plane; i++)
            {
                float obj = span[i];
                if (float.IsNaN(obj) || float.IsInfinity(obj) || obj <= 0f) continue;
                float c0 = span[5 * plane + i];
                float c1 = span[6 * plane + i];
                if (float.IsNaN(c0) || float.IsNaN(c1)) continue;
                float cls; int clsId;
                if (c0 >= c1) { cls = c0; clsId = 0; } else { cls = c1; clsId = 1; }
                if (cls <= 0f) continue;
                // FastestDet score: objectness^0.6 * max(class_probability)^0.4.
                // First select the same single highest-scoring cell/class as the
                // official post-process, then apply the class-appropriate threshold.
                // This keeps the one-detection-per-frame semantics; the headshot
                // threshold only accepts the frame's best class-1 detection.
                double score = Math.Pow(obj, 0.6) * Math.Pow(cls, 0.4);
                if (score > best) { best = score; bestIdx = i; bestClass = clsId; }
            }
            if (bestIdx < 0) return CrosshairDetection.None();
            double threshold = bestClass == 1
                ? _cfg.HeadshotConfidenceThreshold
                : _cfg.ConfidenceThreshold;
            if (best < threshold) return CrosshairDetection.None();

            int gy = bestIdx / W;
            int gx = bestIdx - gy * W;
            float rx = span[plane + bestIdx];
            float ry = span[2 * plane + bestIdx];
            float rw = span[3 * plane + bestIdx];
            float rh = span[4 * plane + bestIdx];
            if (float.IsNaN(rx) || float.IsNaN(ry) || float.IsNaN(rw) || float.IsNaN(rh)) return CrosshairDetection.None();
            float cx = ((float)Math.Tanh(rx) + gx) / W;
            float cy = ((float)Math.Tanh(ry) + gy) / H;
            float bw = 1f / (1f + (float)Math.Exp(-rw));
            float bh = 1f / (1f + (float)Math.Exp(-rh));
            float x1 = (cx - 0.5f * bw) * frame.Width;
            float y1 = (cy - 0.5f * bh) * frame.Height;
            float x2 = (cx + 0.5f * bw) * frame.Width;
            float y2 = (cy + 0.5f * bh) * frame.Height;
            if (x1 < 0f) x1 = 0f; if (y1 < 0f) y1 = 0f;
            if (x2 > frame.Width) x2 = frame.Width; if (y2 > frame.Height) y2 = frame.Height;
            if (x2 <= x1 || y2 <= y1) return CrosshairDetection.None();
            return new CrosshairDetection
            {
                Detected = true,
                ClassId = bestClass,
                Confidence = (float)best,
                BBox = new RectangleF(x1, y1, x2 - x1, y2 - y1)
            };
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CleanupSession();
        }
    }
}
