using System;
using System.Drawing;

namespace CrosshairYolo
{
    /// <summary>One already-cropped ROI frame in packed BGR24 format.</summary>
    public sealed class CrosshairFrame
    {
        public byte[] Bgr;
        public int Width;
        public int Height;
        public int Generation;
        public long CaptureTicks;
    }

    /// <summary>Result of one detector invocation. BBox is in ROI pixel coordinates.</summary>
    public sealed class CrosshairDetection
    {
        public bool Detected;
        public int ClassId = -1;          // 0 = normal kill marker, 1 = headshot kill marker
        public float Confidence;
        public RectangleF? BBox;

        public static CrosshairDetection None()
        {
            return new CrosshairDetection { Detected = false, ClassId = -1, Confidence = 0f, BBox = null };
        }

        public string ClassName { get { return ClassId == 1 ? "crosshair_headshot" : (ClassId == 0 ? "crosshair_normal" : "none"); } }
    }

    internal sealed class YoloInitException : Exception
    {
        public YoloInitException(string message) : base(message) { }
        public YoloInitException(string message, Exception inner) : base(message, inner) { }
    }
}
