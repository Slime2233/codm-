using System;

namespace CrosshairYolo
{
    /// <summary>
    /// Small compatibility facade for call sites that only need the old
    /// bool-shaped "is there a marker?" answer. The detailed detector remains
    /// available through DetectDetailed; no frame is inferred twice.
    /// </summary>
    public sealed class CrosshairDetectionAdapter : IDisposable
    {
        private readonly CrosshairDetector _detector;

        public CrosshairDetectionAdapter(YoloConfig cfg, string modelPath, Action<string> log)
        {
            _detector = new CrosshairDetector(cfg, modelPath, log);
        }

        public bool Detect(CrosshairFrame frame)
        {
            return _detector.Detect(frame).Detected;
        }

        public CrosshairDetection DetectDetailed(CrosshairFrame frame)
        {
            return _detector.Detect(frame);
        }

        public string ActiveBackend { get { return _detector.ActiveBackend; } }
        public string BackendSummary { get { return _detector.BackendSummary; } }

        public void Dispose()
        {
            _detector.Dispose();
        }
    }
}
