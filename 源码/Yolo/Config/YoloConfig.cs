using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CrosshairYolo
{
    /// <summary>
    /// Settings for the optional YOLO crosshair-marker detector. Every value is
    /// read from the [准星YOLO] section of config.ini; the defaults below are only
    /// used when a key is absent.
    /// </summary>
    public sealed class YoloConfig
    {
        public const string ModelPathYoloV8n = @"models\crosshair_yolov8n.onnx";
        public const string ModelPathYolo11s = @"models\crosshair_yolo11s.onnx";

        public string Engine = "yolo";                 // yolo | legacy
        public string ModelPath = ModelPathYolo11s;
        public string ModelArch = "yolo11s";            // auto | yolo11s (default) | yolov8n | fastestdet
        public string Device = "auto";                 // auto | cuda | dml | cpu
        public float ConfidenceThreshold = 0.70f;
        // Optional class-1 (headshot) threshold. Negative/zero means same as ConfidenceThreshold.
        // Used by FastestDet and YOLOv8n; the legacy YOLO11s path keeps its single threshold.
        public float HeadshotConfidenceThreshold = 0.70f;
        public int InputSize = 640;
        public int RoiWidth = 480;
        public int RoiHeight = 480;
        public int RoiOffsetX = 0;
        public int RoiOffsetY = 0;
        public int Window = 3;
        public int Hits = 2;
        public int CooldownMs = 200;
        public int RearmMs = 60;
        public int QueueCapacity = 2;
        // 0 = no extra screenshot-rate cap (adaptive capture cadence is unchanged).
        // 1..MaxCaptureFps = cap frames sent to the YOLO queue, and drive the
        // capture cadence for the YOLO path. The model, thresholds and gate are
        // not changed.
        public volatile int CaptureFps = 0;
        // true = keep cuDNN's convolution workspace at 32 MB and grow the CUDA arena
        // only as requested. Detection model, inputs and thresholds are unchanged.
        public bool CudaMemoryOptimized = true;
        // true = keep the YOLO session/GPU backend unloaded while no game window is
        // active, and release it again after IdleUnloadSeconds without a game window.
        // The model, input, thresholds and gate are unchanged; only load timing changes.
        public bool LazyLoad = true;
        public int IdleUnloadSeconds = 30;

        public const int MaxCaptureFps = 240;
        public const int LegacyLowUsageFps = 30;
        public const string SectionName = "准星YOLO";

        public bool IsYolo { get { return string.Equals(Engine, "yolo", StringComparison.OrdinalIgnoreCase); } }

        public static YoloConfig Parse(string[] lines)
        {
            YoloConfig c = new YoloConfig();
            if (lines == null) return c;
            bool inSection = false;
            bool captureFpsSeen = false;
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                if (raw == null) continue;
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    string sec = line.Substring(1, line.Length - 2).Trim();
                    inSection = string.Equals(sec, SectionName, StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inSection) continue;
                if (line[0] == '#' || line[0] == ';') continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                int hash = val.IndexOf(" #"); if (hash < 0) hash = val.IndexOf("\t#");
                if (hash > 0) val = val.Substring(0, hash).Trim();
                int iv; float fv;
                switch (key)
                {
                    case "引擎":
                        if (val.IndexOf("legacy", StringComparison.OrdinalIgnoreCase) >= 0 || val == "0") c.Engine = "legacy";
                        else if (val.IndexOf("yolo", StringComparison.OrdinalIgnoreCase) >= 0 || val == "1") c.Engine = "yolo";
                        break;
                    case "模型路径": if (val.Length > 0) c.ModelPath = val; break;
                    case "模型结构":
                        if (val.IndexOf("fastest", StringComparison.OrdinalIgnoreCase) >= 0) c.ModelArch = "fastestdet";
                        else if (val.IndexOf("yolov8", StringComparison.OrdinalIgnoreCase) >= 0) c.ModelArch = "yolov8n";
                        else if (val.IndexOf("yolo11", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 val.IndexOf("yolo", StringComparison.OrdinalIgnoreCase) >= 0) c.ModelArch = "yolo11s";
                        else c.ModelArch = "auto";
                        break;
                    case "执行设备":
                        if (val.IndexOf("cpu", StringComparison.OrdinalIgnoreCase) >= 0) c.Device = "cpu";
                        else if (val.IndexOf("cuda", StringComparison.OrdinalIgnoreCase) >= 0) c.Device = "cuda";
                        else if (val.IndexOf("dml", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 val.IndexOf("directml", StringComparison.OrdinalIgnoreCase) >= 0) c.Device = "dml";
                        else c.Device = "auto";
                        break;
                    case "置信度阈值":
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out fv)) c.ConfidenceThreshold = fv;
                        break;
                    case "爆头置信度阈值":
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out fv)) c.HeadshotConfidenceThreshold = fv;
                        break;
                    case "输入尺寸": if (int.TryParse(val, out iv)) c.InputSize = iv; break;
                    case "ROI宽": if (int.TryParse(val, out iv)) c.RoiWidth = iv; break;
                    case "ROI高": if (int.TryParse(val, out iv)) c.RoiHeight = iv; break;
                    case "ROI偏移X": if (int.TryParse(val, out iv)) c.RoiOffsetX = iv; break;
                    case "ROI偏移Y": if (int.TryParse(val, out iv)) c.RoiOffsetY = iv; break;
                    case "连续窗口": if (int.TryParse(val, out iv)) c.Window = iv; break;
                    case "窗口命中数": if (int.TryParse(val, out iv)) c.Hits = iv; break;
                    case "冷却毫秒": if (int.TryParse(val, out iv)) c.CooldownMs = iv; break;
                    case "再次武装毫秒": if (int.TryParse(val, out iv)) c.RearmMs = iv; break;
                    case "队列容量": if (int.TryParse(val, out iv)) c.QueueCapacity = iv; break;
                    case "截图速率":
                        if (int.TryParse(val, out iv)) { c.CaptureFps = iv; captureFpsSeen = true; }
                        break;
                    case "低占用模式":
                        // Legacy key: 1/low-usage meant 30fps; 0 meant no cap.
                        // A numeric value greater than 1 is treated as an FPS cap.
                        if (captureFpsSeen) break;
                        if (int.TryParse(val, out iv) && iv > 1)
                        {
                            c.CaptureFps = iv;
                        }
                        else
                        {
                            bool lowUsage = val == "1" || val.IndexOf("低占用", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                            val.Equals("true", StringComparison.OrdinalIgnoreCase) || val.Equals("on", StringComparison.OrdinalIgnoreCase) ||
                                            val.IndexOf("省", StringComparison.OrdinalIgnoreCase) >= 0;
                            c.CaptureFps = lowUsage ? LegacyLowUsageFps : 0;
                        }
                        break;
                    case "CUDA内存优化":
                        c.CudaMemoryOptimized = !(val == "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                                                  val.Equals("off", StringComparison.OrdinalIgnoreCase) || val.IndexOf("关", StringComparison.OrdinalIgnoreCase) >= 0);
                        break;
                    case "按需加载":
                        c.LazyLoad = !(val == "0" || val.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                                       val.Equals("off", StringComparison.OrdinalIgnoreCase) || val.IndexOf("关", StringComparison.OrdinalIgnoreCase) >= 0);
                        break;
                    case "空闲卸载秒": if (int.TryParse(val, out iv)) c.IdleUnloadSeconds = iv; break;
                }
            }
            c.Normalize();
            return c;
        }

        public void Normalize()
        {
            Engine = string.Equals(Engine, "legacy", StringComparison.OrdinalIgnoreCase) ? "legacy" : "yolo";
            if (string.IsNullOrEmpty(ModelPath)) ModelPath = ModelPathYolo11s;
            ModelArch = string.Equals(ModelArch, "fastestdet", StringComparison.OrdinalIgnoreCase) ? "fastestdet" :
                        (string.Equals(ModelArch, "yolo11s", StringComparison.OrdinalIgnoreCase) ? "yolo11s" :
                        (string.Equals(ModelArch, "yolov8n", StringComparison.OrdinalIgnoreCase) ? "yolov8n" : "auto"));
            Device = string.Equals(Device, "cpu", StringComparison.OrdinalIgnoreCase) ? "cpu" :
                     string.Equals(Device, "cuda", StringComparison.OrdinalIgnoreCase) ? "cuda" :
                     (string.Equals(Device, "dml", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(Device, "directml", StringComparison.OrdinalIgnoreCase)) ? "dml" : "auto";
            if (float.IsNaN(ConfidenceThreshold) || float.IsInfinity(ConfidenceThreshold)) ConfidenceThreshold = 0.45f;
            if (ConfidenceThreshold < 0.01f) ConfidenceThreshold = 0.01f;
            if (ConfidenceThreshold > 0.999f) ConfidenceThreshold = 0.999f;
            if (float.IsNaN(HeadshotConfidenceThreshold) || float.IsInfinity(HeadshotConfidenceThreshold) ||
                HeadshotConfidenceThreshold <= 0f) HeadshotConfidenceThreshold = ConfidenceThreshold;
            if (HeadshotConfidenceThreshold < 0.01f) HeadshotConfidenceThreshold = 0.01f;
            if (HeadshotConfidenceThreshold > 0.999f) HeadshotConfidenceThreshold = 0.999f;
            InputSize = Clamp(InputSize, 64, 2048);
            // Keep the static YOLO input a multiple of 32.
            InputSize = Math.Max(64, (InputSize / 32) * 32);
            RoiWidth = Clamp(RoiWidth, 32, 2000);
            RoiHeight = Clamp(RoiHeight, 32, 2000);
            RoiOffsetX = Clamp(RoiOffsetX, -2000, 2000);
            RoiOffsetY = Clamp(RoiOffsetY, -2000, 2000);
            Window = Clamp(Window, 2, 10);
            Hits = Clamp(Hits, 1, Window);
            CooldownMs = Clamp(CooldownMs, 0, 5000);
            RearmMs = Clamp(RearmMs, 0, 5000);
            QueueCapacity = Clamp(QueueCapacity, 1, 8);
            CaptureFps = Clamp(CaptureFps, 0, MaxCaptureFps);
            IdleUnloadSeconds = Clamp(IdleUnloadSeconds, 0, 86400);
        }

        public string ResolveModelPath(string appDirectory)
        {
            string p = ModelPath;
            if (string.IsNullOrEmpty(p)) return p;
            if (p.IndexOf(':') >= 0 || p.StartsWith("\\\\") || p.StartsWith("/")) return p;
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(appDirectory, p));
        }

        public void AppendConfig(StringBuilder sb)
        {
            Normalize();
            sb.AppendLine();
            sb.AppendLine("[" + SectionName + "]");
            sb.AppendLine("# 红叉识别引擎：yolo（默认，模型不可用时自动回退 legacy）或 legacy");
            sb.AppendLine("引擎=" + Engine);
            sb.AppendLine("# 模型路径；相对路径以程序目录为基准（YOLOv8n / YOLO11s 可在识别页切换）");
            sb.AppendLine("模型路径=" + ModelPath);
            sb.AppendLine("# 模型结构：auto=根据 ONNX 输出自动识别 | yolo11s | yolov8n | fastestdet；请与模型文件和输入尺寸配套");
            sb.AppendLine("# 识别页的 YOLOv8n / YOLO11s 开关会同时写入模型路径、输入尺寸和阈值；auto / fastestdet 仅作配置文件高级兼容");
            sb.AppendLine("模型结构=" + ModelArch);
            sb.AppendLine("# auto=优先 CUDA；无可用 CUDA 时用 DirectML，均不可用则回退 CPU；也可指定 cuda / dml / cpu");
            sb.AppendLine("# 运行中修改执行设备后，需重启程序才能切换原生运行库；后端实际选用结果见运行日志和顶栏");
            sb.AppendLine("执行设备=" + Device);
            sb.AppendLine("置信度阈值=" + ConfidenceThreshold.ToString("0.000", CultureInfo.InvariantCulture));
            sb.AppendLine("# 爆头类别（class=1）的单独阈值；0=与置信度阈值相同；FastestDet/YOLOv8n 使用，旧 YOLO11s 路径沿用单一阈值");
            sb.AppendLine("# 识别页切换模型时会按预设同步：YOLOv8n=0.250，YOLO11s=0.700");
            sb.AppendLine("爆头置信度阈值=" + HeadshotConfidenceThreshold.ToString("0.000", CultureInfo.InvariantCulture));
            sb.AppendLine("输入尺寸=" + InputSize);
            sb.AppendLine("# ROI 使用 2560x1440 参考坐标，以屏幕中心（跟随准星校准中心）为基准");
            sb.AppendLine("ROI宽=" + RoiWidth);
            sb.AppendLine("ROI高=" + RoiHeight);
            sb.AppendLine("ROI偏移X=" + RoiOffsetX);
            sb.AppendLine("ROI偏移Y=" + RoiOffsetY);
            sb.AppendLine("# 最近 连续窗口 个推理帧中至少 窗口命中数 帧命中才触发");
            sb.AppendLine("连续窗口=" + Window);
            sb.AppendLine("窗口命中数=" + Hits);
            sb.AppendLine("冷却毫秒=" + CooldownMs);
            sb.AppendLine("# 触发后必须连续无检出达到该时间，且冷却结束，才重新武装（0=不额外要求无检出）");
            sb.AppendLine("再次武装毫秒=" + RearmMs);
            sb.AppendLine("# 抓屏线程与推理线程之间的有界队列容量，满时丢弃最旧待处理帧");
            sb.AppendLine("队列容量=" + QueueCapacity);
            sb.AppendLine("# 截图速率：YOLO 实际抓图/推理帧率上限；0=不限（沿用自适应抓屏），1~240=自定义上限（常用 30/60/120fps）");
            sb.AppendLine("# 识别页「检测开关」里的滑条与快捷按钮会更新此值；也可以直接改这里");
            sb.AppendLine("截图速率=" + CaptureFps.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("# 仅 NVIDIA CUDA 生效：1=限制 cuDNN 卷积工作区峰值为 32MB 并按需扩容显存；0=ORT 默认策略");
            sb.AppendLine("# 不改变模型、输入尺寸、置信度阈值和触发窗口，只影响显存分配策略");
            sb.AppendLine("CUDA内存优化=" + (CudaMemoryOptimized ? "1" : "0"));
            sb.AppendLine("# 1=未检测到前台游戏窗口时暂不加载 YOLO/显卡后端，空闲后按需释放；0=始终保持已加载");
            sb.AppendLine("按需加载=" + (LazyLoad ? "1" : "0"));
            sb.AppendLine("# 游戏窗口连续不在前台超过该秒数后卸载 YOLO 模型并回收工作集（需 按需加载=1；0=不自动卸载）");
            sb.AppendLine("空闲卸载秒=" + IdleUnloadSeconds.ToString(CultureInfo.InvariantCulture));

        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }
}
