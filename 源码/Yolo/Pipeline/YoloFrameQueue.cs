using System;
using System.Collections.Generic;
using System.Threading;

namespace CrosshairYolo
{
    internal sealed class YoloFrameSlot
    {
        public byte[] Buffer;
        public int Width;
        public int Height;
        public int Generation;
        public long CaptureTicks;
        public long Sequence;
    }

    /// <summary>
    /// Small bounded frame queue. Producers never wait: if every slot is busy the
    /// oldest queued (not the one being inferred) frame is dropped and recycled.
    /// There are capacity+2 slot buffers: up to capacity queued, one held by the
    /// inference thread, one being filled by the capture thread.
    /// </summary>
    internal sealed class YoloFrameQueue
    {
        private readonly object _sync = new object();
        private readonly int _capacity;
        private readonly Queue<YoloFrameSlot> _ready;
        private readonly Stack<YoloFrameSlot> _free;
        private bool _stopping;
        private long _dropped;
        private long _enqueued;
        private long _dequeued;
        private int _peakDepth;

        public YoloFrameQueue(int capacity)
        {
            _capacity = Math.Max(1, Math.Min(8, capacity));
            _ready = new Queue<YoloFrameSlot>(_capacity);
            _free = new Stack<YoloFrameSlot>(_capacity + 2);
            for (int i = 0; i < _capacity + 2; i++) _free.Push(new YoloFrameSlot());
        }

        public int Capacity { get { return _capacity; } }

        public YoloFrameSlot Acquire(int byteCount)
        {
            lock (_sync)
            {
                if (_stopping) return null;
                YoloFrameSlot s;
                if (_free.Count > 0)
                {
                    s = _free.Pop();
                }
                else
                {
                    if (_ready.Count == 0) return null; // cannot happen with the slot budget above
                    s = _ready.Dequeue();
                    _dropped++;
                }
                if (s.Buffer == null || s.Buffer.Length < byteCount) s.Buffer = new byte[byteCount];
                return s;
            }
        }

        public bool Publish(YoloFrameSlot slot)
        {
            lock (_sync)
            {
                if (_stopping)
                {
                    _free.Push(slot);
                    return false;
                }
                if (_ready.Count >= _capacity)
                {
                    // A second producer would hit this; drop the oldest queued slot.
                    YoloFrameSlot old = _ready.Dequeue();
                    _dropped++;
                    _free.Push(old);
                }
                _ready.Enqueue(slot);
                if (_ready.Count > _peakDepth) _peakDepth = _ready.Count;
                _enqueued++;
                if (_ready.Count == 1) Monitor.Pulse(_sync);
                return true;
            }
        }

        public bool TryTake(int waitMs, out YoloFrameSlot slot)
        {
            slot = null;
            lock (_sync)
            {
                if (_ready.Count == 0 && !_stopping)
                {
                    Monitor.Wait(_sync, Math.Max(1, waitMs));
                }
                if (_stopping)
                {
                    // Let the consumer drain whatever was already queued? No: stop is immediate.
                    return false;
                }
                if (_ready.Count == 0) return false;
                slot = _ready.Dequeue();
                _dequeued++;
                return true;
            }
        }

        public void Release(YoloFrameSlot slot)
        {
            if (slot == null) return;
            lock (_sync)
            {
                if (_free.Count < _capacity + 2) _free.Push(slot);
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                while (_ready.Count > 0)
                {
                    YoloFrameSlot s = _ready.Dequeue();
                    if (_free.Count < _capacity + 2) _free.Push(s);
                }
            }
        }

        public void Stop()
        {
            lock (_sync)
            {
                _stopping = true;
                Monitor.PulseAll(_sync);
            }
        }

        public int Depth
        {
            get { lock (_sync) return _ready.Count; }
        }

        public void Snapshot(out int depth, out int peak, out int cap, out long dropped, out long enqueued, out long dequeued)
        {
            lock (_sync)
            {
                depth = _ready.Count;
                peak = _peakDepth;
                cap = _capacity;
                dropped = _dropped;
                enqueued = _enqueued;
                dequeued = _dequeued;
            }
        }
    }
}
