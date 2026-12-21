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
        public string Engine = "yolo";                 // yolo | legacy
        public string ModelPath = @"models\crosshair.onnx";
        public string Device = "auto";                 // auto | cuda | cpu
        public float ConfidenceThreshold = 0.45f;
        public int InputSize = 640;
        public int RoiWidth = 480;
        public int RoiHeight = 480;
        public int RoiOffsetX = 0;
        public int RoiOffsetY = 0;
        public int Window = 3;
        public int Hits = 2;
        public int CooldownMs = 150;
        public int RearmMs = 120;
        public int QueueCapacity = 2;

        public const string SectionName = "准星YOLO";

        public bool IsYolo { get { return string.Equals(Engine, "yolo", StringComparison.OrdinalIgnoreCase); } }

        public static YoloConfig Parse(string[] lines)
        {
            YoloConfig c = new YoloConfig();
            if (lines == null) return c;
            bool inSection = false;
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
                    case "执行设备":
                        if (val.IndexOf("cpu", StringComparison.OrdinalIgnoreCase) >= 0) c.Device = "cpu";
                        else if (val.IndexOf("cuda", StringComparison.OrdinalIgnoreCase) >= 0) c.Device = "cuda";
                        else c.Device = "auto";
                        break;
                    case "置信度阈值":
                        if (float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out fv)) c.ConfidenceThreshold = fv;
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
                }
            }
            c.Normalize();
            return c;
        }

        public void Normalize()
        {
            Engine = string.Equals(Engine, "legacy", StringComparison.OrdinalIgnoreCase) ? "legacy" : "yolo";
            if (string.IsNullOrEmpty(ModelPath)) ModelPath = @"models\crosshair.onnx";
            Device = string.Equals(Device, "cpu", StringComparison.OrdinalIgnoreCase) ? "cpu" :
                     string.Equals(Device, "cuda", StringComparison.OrdinalIgnoreCase) ? "cuda" : "auto";
            if (float.IsNaN(ConfidenceThreshold) || float.IsInfinity(ConfidenceThreshold)) ConfidenceThreshold = 0.45f;
            if (ConfidenceThreshold < 0.01f) ConfidenceThreshold = 0.01f;
            if (ConfidenceThreshold > 0.99f) ConfidenceThreshold = 0.99f;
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
            sb.AppendLine("# ONNX 模型路径；相对路径以程序目录为基准");
            sb.AppendLine("模型路径=" + ModelPath);
            sb.AppendLine("# auto=先尝试 CUDA，失败退回 CPU；也可强制 cuda / cpu");
            sb.AppendLine("执行设备=" + Device);
            sb.AppendLine("置信度阈值=" + ConfidenceThreshold.ToString("0.00", CultureInfo.InvariantCulture));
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
        }

        private static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }
    }
}
