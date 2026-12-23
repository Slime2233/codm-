using System;
using System.IO;
using System.Runtime.InteropServices;

namespace CrosshairYolo
{
    /// <summary>
    /// Chooses one packaged ONNX Runtime native stack before the first ORT call.
    /// The native runtime is loaded through the application's managed wrapper
    /// from either runtime\cuda or runtime\dml. Windows resolves the DLL search
    /// path at that point, so the choice cannot be changed later in the same
    /// process. The directories are kept free of native ORT DLLs in the app root.
    /// </summary>
    internal static class OrtNativeRuntime
    {
        private const string CudaProvider = "CUDAExecutionProvider";
        private const string DmlProvider = "DmlExecutionProvider";

        private static readonly object Sync = new object();
        private static string _selectedStack;

        // Current YOLOv8n/YOLO11s models do not use cuDNN advanced ops or NVRTC
        // runtime compilation; those optional files are not shipped. Keep the
        // precompiled/runtime-compiled engine packs and heuristic loader because
        // removing them slows fixed-shape convolution inference from ~10ms to ~35ms.
        private static readonly string[] CudaRequired =
        {
            "onnxruntime.dll", "onnxruntime_providers_cuda.dll", "onnxruntime_providers_shared.dll",
            "concrt140.dll", "cublas64_12.dll", "cublasLt64_12.dll", "cudart64_12.dll",
            "cudnn64_9.dll", "cudnn_cnn64_9.dll",
            "cudnn_engines_precompiled64_9.dll", "cudnn_engines_runtime_compiled64_9.dll",
            "cudnn_graph64_9.dll", "cudnn_heuristic64_9.dll", "cudnn_ops64_9.dll",
            "cufft64_11.dll", "msvcp140.dll", "msvcp140_1.dll", "msvcp140_2.dll",
            "msvcp140_atomic_wait.dll", "msvcp140_codecvt_ids.dll",
            "vccorlib140.dll", "vcruntime140.dll", "vcruntime140_1.dll", "zlibwapi.dll"
        };

        private static readonly string[] DmlRequired =
        {
            "onnxruntime.dll", "onnxruntime_providers_shared.dll", "DirectML.dll"
        };

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        // CUDA driver API. These calls are made before ONNX Runtime is loaded
        // and let auto mode pick CUDA only when the driver can actually see a
        // supported GPU. Missing nvcuda.dll is expected on AMD/Intel machines.
        [DllImport("nvcuda.dll")]
        private static extern int cuInit(uint flags);

        [DllImport("nvcuda.dll")]
        private static extern int cuDriverGetVersion(out int driverVersion);

        [DllImport("nvcuda.dll")]
        private static extern int cuDeviceGetCount(out int count);

        [DllImport("nvcuda.dll")]
        private static extern int cuDeviceGet(out int device, int ordinal);

        [DllImport("nvcuda.dll")]
        private static extern int cuDeviceComputeCapability(out int major, out int minor, int device);

        public static string CudaExecutionProviderName { get { return CudaProvider; } }
        public static string DmlExecutionProviderName { get { return DmlProvider; } }

        /// <summary>
        /// Returns "cuda" or "dml" and sets the native DLL directory the first
        /// time it is called. Repeated calls keep the already loaded stack.
        /// </summary>
        public static string Select(string device, Action<string> log)
        {
            log = log ?? delegate { };
            string requested = NormalizeDevice(device);
            lock (Sync)
            {
                if (_selectedStack != null)
                {
                    if ((requested == "cuda" || requested == "dml") && requested != _selectedStack)
                        log("YOLO 原生运行库已加载为 " + DisplayName(_selectedStack) + "；执行设备=" + requested +
                            " 需要重启程序后生效，本次继续使用 " + DisplayName(_selectedStack));
                    return _selectedStack;
                }

                string appBase = AppDomain.CurrentDomain.BaseDirectory;
                string rootOrt = Path.Combine(appBase, "onnxruntime.dll");
                if (File.Exists(rootOrt))
                    log("⚠ 检测到程序根目录存在旧版 onnxruntime.dll：根目录原生运行库会优先于 runtime 子目录加载。"
                        + "通用 GPU 版请使用全新文件夹，不要覆盖旧版。");

                string probeNote;
                bool cudaProbe = false;
                bool probed = requested == "auto" || requested == "cpu";
                if (probed) cudaProbe = ProbeCuda(out probeNote);
                else probeNote = "未探测（配置显式指定）";
                bool cudaLoad = IsLoadable(appBase, "cuda");
                bool dmlLoad = IsLoadable(appBase, "dml");
                bool cudaGpu = IsComplete(appBase, "cuda", CudaRequired);
                bool dmlGpu = IsComplete(appBase, "dml", DmlRequired);

                string chosen;
                string reason;
                if (requested == "cuda")
                {
                    if (cudaGpu) { chosen = "cuda"; reason = "配置指定 CUDA，运行库完整"; }
                    else if (cudaLoad) { chosen = "cuda"; reason = "配置指定 CUDA，但运行库不完整；交由会话初始化回退 CPU"; }
                    else if (dmlGpu) { chosen = "dml"; reason = "CUDA 运行库缺失，改用 DirectML 原生目录"; }
                    else if (dmlLoad) { chosen = "dml"; reason = "CUDA 运行库缺失，改用 DirectML 原生目录（仅能用于 CPU 回退）"; }
                    else throw new YoloInitException("CUDA 与 DirectML 原生运行库都不存在；请使用完整便携包或补齐 runtime\\cuda、runtime\\dml。");
                }
                else if (requested == "dml")
                {
                    if (dmlGpu) { chosen = "dml"; reason = "配置指定 DirectML，运行库完整"; }
                    else if (dmlLoad) { chosen = "dml"; reason = "配置指定 DirectML，但运行库不完整；交由会话初始化回退 CPU"; }
                    else if (cudaGpu) { chosen = "cuda"; reason = "DirectML 运行库缺失，改用 CUDA 原生目录"; }
                    else if (cudaLoad) { chosen = "cuda"; reason = "DirectML 运行库缺失，改用 CUDA 原生目录（仅能用于 CPU 回退）"; }
                    else throw new YoloInitException("DirectML 与 CUDA 原生运行库都不存在；请使用完整便携包或补齐 runtime\\cuda、runtime\\dml。");
                }
                else
                {
                    // auto 和 cpu 都按硬件选择同一套原生运行库，便于运行中
                    // 把 执行设备 从 cpu 改回 auto 后，重启前也能使用同一后端。
                    if (cudaProbe && cudaGpu) { chosen = "cuda"; reason = "自动：检测到可用 NVIDIA CUDA"; }
                    else if (dmlGpu) { chosen = "dml"; reason = "自动：未选用 CUDA（" + probeNote + "），使用 DirectML"; }
                    else if (cudaProbe && cudaLoad) { chosen = "cuda"; reason = "自动：CUDA 运行库不完整；交由会话初始化回退 CPU"; }
                    else if (cudaLoad) { chosen = "cuda"; reason = "自动：运行库不完整；交由会话初始化回退 CPU（" + probeNote + "）"; }
                    else if (dmlLoad) { chosen = "dml"; reason = "自动：运行库不完整；交由会话初始化回退 CPU（" + probeNote + "）"; }
                    else throw new YoloInitException("未找到 ONNX Runtime 原生运行库：请保持便携包的 runtime\\cuda 或 runtime\\dml 完整。");
                }

                string dir = Path.Combine(appBase, "runtime", chosen);
                if (!SetDllDirectory(dir))
                {
                    int err = Marshal.GetLastWin32Error();
                    throw new YoloInitException("无法设置 ONNX Runtime 原生运行库目录：" + dir + "（Win32=" + err + "）");
                }

                _selectedStack = chosen;
                log("YOLO 原生运行库=" + DisplayName(chosen) + "  目录=" + dir + "  配置 执行设备=" + requested +
                    "  说明=" + reason + (probed ? "；CUDA探测=" + probeNote : ""));
                return chosen;
            }
        }

        /// <summary>
        /// NVIDIA's DirectML path has been observed to crash the process when the
        /// CUDA driver is explicitly hidden (CUDA_VISIBLE_DEVICES=-1/NoDevFiles).
        /// Returning true lets the caller use the CPU EP instead of entering that
        /// native DirectML path. Non-NVIDIA systems are unaffected.
        /// </summary>
        public static bool CudaDevicesHiddenOnNvidia()
        {
            try
            {
                if (!File.Exists(Path.Combine(Environment.SystemDirectory, "nvcuda.dll"))) return false;
                string value = Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES");
                if (string.IsNullOrEmpty(value)) return false;
                value = value.Trim();
                return value == "-1" || string.Equals(value, "NoDevFiles", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static string NormalizeDevice(string device)
        {
            if (string.IsNullOrEmpty(device)) return "auto";
            if (string.Equals(device, "cpu", StringComparison.OrdinalIgnoreCase)) return "cpu";
            if (string.Equals(device, "cuda", StringComparison.OrdinalIgnoreCase)) return "cuda";
            if (string.Equals(device, "dml", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(device, "directml", StringComparison.OrdinalIgnoreCase)) return "dml";
            return "auto";
        }

        private static string DisplayName(string stack)
        {
            return stack == "cuda" ? "CUDA" : "DirectML";
        }

        private static bool IsLoadable(string appBase, string stack)
        {
            return File.Exists(Path.Combine(appBase, "runtime", stack, "onnxruntime.dll"));
        }

        private static bool IsComplete(string appBase, string stack, string[] required)
        {
            string dir = Path.Combine(appBase, "runtime", stack);
            for (int i = 0; i < required.Length; i++)
            {
                if (!File.Exists(Path.Combine(dir, required[i]))) return false;
            }
            return true;
        }

        private static bool ProbeCuda(out string note)
        {
            try
            {
                if (!File.Exists(Path.Combine(Environment.SystemDirectory, "nvcuda.dll")))
                {
                    note = "无 nvcuda.dll（非 NVIDIA 驱动）";
                    return false;
                }
                int rc = cuInit(0);
                if (rc != 0) { note = "cuInit=" + rc; return false; }
                int driver;
                rc = cuDriverGetVersion(out driver);
                if (rc != 0) { note = "cuDriverGetVersion=" + rc; return false; }
                if (driver < 12080)
                {
                    note = "NVIDIA 驱动 CUDA=" + (driver / 1000) + "." + ((driver % 1000) / 10) + " 低于 12.8";
                    return false;
                }
                int count;
                rc = cuDeviceGetCount(out count);
                if (rc != 0 || count <= 0) { note = "CudaDeviceCount=" + (rc != 0 ? rc.ToString() : count.ToString()); return false; }
                int dev;
                rc = cuDeviceGet(out dev, 0);
                if (rc != 0) { note = "cuDeviceGet=" + rc; return false; }
                int major, minor;
                rc = cuDeviceComputeCapability(out major, out minor, dev);
                if (rc != 0) { note = "cuDeviceComputeCapability=" + rc; return false; }
                if (major < 5)
                {
                    note = "GPU 计算能力 " + major + "." + minor + "（CUDA 12.8 需要 5.0+）";
                    return false;
                }
                note = "NVIDIA 驱动 CUDA=" + (driver / 1000) + "." + ((driver % 1000) / 10) +
                       "，设备0计算能力=" + major + "." + minor;
                return true;
            }
            catch (DllNotFoundException)
            {
                note = "无 nvcuda.dll（非 NVIDIA 驱动）";
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                note = "nvcuda.dll 版本过旧或接口缺失";
                return false;
            }
            catch (Exception ex)
            {
                note = "CUDA 探测异常：" + ex.GetType().Name;
                return false;
            }
        }
    }
}
