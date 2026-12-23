using System;
using System.Collections.Generic;

namespace CrosshairYolo
{
    /// <summary>
    /// Frame-sequence debounce for the YOLO channel. It deliberately owns its
    /// own 2-of-3 + cooldown + re-arm state instead of going through the old
    /// heuristic marker latches.
    /// </summary>
    public sealed class CrosshairTriggerGate
    {
        private sealed class Sample
        {
            public bool Detected;
            public int ClassId;
            public double TimeMs;
            public long CaptureTicks;
        }

        public sealed class TriggerEvent
        {
            public int ClassId;
            public int WindowSize;
            public int WindowHits;
            public long FirstHitCaptureTicks;
            public double FirstHitTimeMs;
            public double TriggerTimeMs;
        }

        private readonly int _window;
        private readonly int _hits;
        private readonly double _cooldownMs;
        private readonly double _rearmMs;
        private readonly Queue<Sample> _recent = new Queue<Sample>();
        private bool _armed = true;
        private double _lastTriggerMs = double.NegativeInfinity;
        private double _lastSeenMs = double.NegativeInfinity;

        public CrosshairTriggerGate(int window, int hits, int cooldownMs, int rearmMs)
        {
            _window = Math.Max(2, window);
            _hits = Math.Max(1, Math.Min(_window, hits));
            _cooldownMs = Math.Max(0, cooldownMs);
            _rearmMs = Math.Max(0, rearmMs);
        }

        public bool Armed { get { return _armed; } }

        public void Reset()
        {
            _recent.Clear();
            _armed = true;
            _lastTriggerMs = double.NegativeInfinity;
            _lastSeenMs = double.NegativeInfinity;
        }

        /// <summary>
        /// Feed exactly one inference-frame result. Returns non-null only on the
        /// frame that completes the confirmation window.
        /// </summary>
        public TriggerEvent Observe(bool detected, int classId, double timeMs, long captureTicks)
        {
            if (!_armed)
            {
                if (detected)
                {
                    _lastSeenMs = timeMs;
                    return null;
                }
                if (timeMs - _lastTriggerMs >= _cooldownMs && timeMs - _lastSeenMs >= _rearmMs)
                {
                    _armed = true;
                    _recent.Clear();
                }
                return null;
            }

            Sample s = new Sample { Detected = detected, ClassId = classId, TimeMs = timeMs, CaptureTicks = captureTicks };
            _recent.Enqueue(s);
            while (_recent.Count > _window) _recent.Dequeue();

            int hits = 0;
            Sample firstHit = null;
            foreach (Sample x in _recent)
            {
                if (!x.Detected) continue;
                hits++;
                if (firstHit == null) firstHit = x;
            }
            // Literal 3-frame window: do not accept an incomplete window at the
            // start of a new armed episode. A complete window with 2/3 or 3/3
            // hits can fire (and the current frame must be a hit).
            if (_recent.Count < _window || !detected || hits < _hits)
                return null;

            _armed = false;
            _lastTriggerMs = timeMs;
            _lastSeenMs = timeMs;
            TriggerEvent ev = new TriggerEvent
            {
                ClassId = classId,
                WindowSize = _recent.Count,
                WindowHits = hits,
                FirstHitCaptureTicks = firstHit != null ? firstHit.CaptureTicks : captureTicks,
                FirstHitTimeMs = firstHit != null ? firstHit.TimeMs : timeMs,
                TriggerTimeMs = timeMs
            };
            _recent.Clear(); // each trigger is a fresh episode; a lingering marker must re-arm after absence
            return ev;
        }
    }
}
