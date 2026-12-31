using System;
using System.Collections.Generic;

namespace HVR.Basis.Comms.OSC
{
    /// <summary>
    /// Smooths face tracking that a sender delivers at too low a rate (for instance VRCFaceTracking while its window is minimized: Windows 11
    /// then ignores its timer request and it only sends about 30 updates per second): the frames between the ones received are made here.
    /// Tracking that arrives at a high enough rate is not touched: while a sender is not "low", nothing here changes any value.
    ///
    /// The rate is measured per sender (the programs that send us face, eye and eyelid
    /// tracking can be different ones, and each may be fast or slow on its own). For one sender, the frames it delivered are counted over
    /// <see cref="RateWindowSeconds"/>, but only over the time in which tracking was flowing: when nothing arrives for more than
    /// <see cref="ActiveGapSeconds"/> (the values did not change, for instance closed eyelids send nothing) that time is left out, so
    /// silence is not a low rate. Below the limit of <see cref="Mode"/> for <see cref="RateBucketsToChange"/> windows in a row, that sender is
    /// "low": its samples are interpolated from the value being shown to the new one. The same number of windows at or above the limit switch it off.
    /// <see cref="BasisFaceSmoothingMode.Always"/> interpolates every sender, <see cref="BasisFaceSmoothingMode.Never"/> nothing.
    ///
    /// A sender that sends bundles of messages (what VRCFaceTracking does) and stays below <see cref="SlowWarnBelow"/> updates per second for
    /// <see cref="SlowWarnSeconds"/> is reported by <see cref="SlowVrcftRate"/>, so that a warning can be shown.
    ///
    /// While it is on, each sample is replayed on that address, starting from the value being shown right now, spread over
    /// min(time since the previous arrival, <see cref="MaxLagSeconds"/>). The last sample is therefore shown at most <see cref="MaxLagSeconds"/> late.
    /// When the next sample arrives, what is left of the previous replay is dropped: there is no backlog, and nothing is played faster to catch up.
    /// (Several samples of one address in one drain are replayed in order.)
    /// </summary>
    internal sealed class BasisOscUnchugger
    {
        public const float MaxLagSeconds = 0.05f;
        public const int MaxSamplesPerAddress = 16;
        public const float RateWindowSeconds = 1.5f;
        public const int RateBucketsToChange = 2;
        /// A window that measures less than this many frames per second says nothing about the rate (nearly silence).
        public const float RateIdleBelow = 5f;
        /// Time between two arrivals that still counts as tracking flowing. A longer gap is a pause: it is left out of the rate.
        public const float ActiveGapSeconds = 0.25f;
        /// A window with less flowing time than this says nothing about the rate.
        public const float RateMinActiveSeconds = 0.5f;
        /// A sender that has not been heard for this long no longer counts (it was closed, or it has nothing to say).
        public const float SourceExpireSeconds = 5f;
        /// How long a sender that went silent is still listed.
        public const float SenderListSeconds = 60f;
        /// A sender of bundles that stays below this many updates per second for this long is likely slowed down.
        public const float SlowWarnBelow = 85f;
        public const float SlowWarnSeconds = 60f;
        /// The warning needs a client that could show that many updates: its own frame rate has to be at least this.
        public const float SlowWarnMinClientFps = 88f;

        private sealed class KeyState
        {
            public readonly float[] Samples = new float[MaxSamplesPerAddress];
            public int PendingCount;
            public int DrainId = -1;
            public int CountThisDrain;

            public int Source;
            public bool HasValue;
            public float Current;
            public float LastArrival = float.NegativeInfinity;

            public bool Active;
            public int Count;
            public float StartTime, StartValue, Window;
            public readonly float[] Targets = new float[MaxSamplesPerAddress];
        }

        private readonly Dictionary<string, int> _keys = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly List<KeyState> _states = new List<KeyState>();
        private readonly List<int> _pending = new List<int>();
        private readonly List<int> _active = new List<int>();
        private readonly List<int> _output = new List<int>();

        private int _drainId;
        private int _maxCount;
        private sealed class SourceState
        {
            public int DrainId = -1;
            public int BlobsThisDrain;
            public int KeyFrames;
            public int Id;
            public float LastArrival = float.NegativeInfinity;

            public bool WindowOpen;
            public float WindowStart, ActiveTime;
            public int Frames;

            public float Rate;                 // the last window that could be measured
            public float RateAt = float.NegativeInfinity;
            public int LowWindows, HighWindows;
            public bool Low;

            public bool Bundled;
            public float BelowSince = float.NegativeInfinity;
        }

        private readonly Dictionary<int, int> _sourceSlots = new Dictionary<int, int>();
        private readonly List<SourceState> _sources = new List<SourceState>();
        private readonly List<int> _touched = new List<int>();
        private BasisFaceSmoothingMode _mode = BasisFaceSmoothingMode.BelowNinetyPercentOfFramerate;
        private float _lastNow;
        /// The setting "Smooth face tracking". Changing it takes effect at once.
        public BasisFaceSmoothingMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value) return;
                _mode = value;
                float limit = BasisFaceSmoothingModes.RateLimit(value, ClientFramesPerSecond);
                for (int i = 0; i < _sources.Count; i++)
                {
                    SourceState src = _sources[i];
                    src.LowWindows = src.HighWindows = 0;
                    src.Low = src.Rate > 0f && src.Rate < limit;
                }
            }
        }

        /// On while samples have to go through <see cref="Push"/>: a sender that is too slow, or "Always".
        public bool Chugging => _mode != BasisFaceSmoothingMode.Never && (_mode == BasisFaceSmoothingMode.Always || LowRate);

        /// True while a sender arrives at fewer updates per second than the setting allows. Silence does not change it (closed eyes send nothing):
        /// smoothing is there from the first value that comes after it.
        public bool LowRate
        {
            get
            {
                for (int i = 0; i < _sources.Count; i++)
                {
                    if (_sources[i].Low) return true;
                }
                return false;
            }
        }

        /// The updates per second to show: the lowest rate of the senders heard lately (the one that decides whether smoothing is needed).
        /// 0 when nothing could be measured lately.
        public float MeasuredFramesPerSecond
        {
            get
            {
                float lowest = 0f;
                for (int i = 0; i < _sources.Count; i++)
                {
                    SourceState src = _sources[i];
                    if (_lastNow - src.LastArrival > SourceExpireSeconds || _lastNow - src.RateAt > 2f * SourceExpireSeconds || src.Rate <= 0f) continue;
                    if (lowest == 0f || src.Rate < lowest) lowest = src.Rate;
                }
                return lowest;
            }
        }

        /// How many senders are heard lately.
        public int ActiveSources
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _sources.Count; i++)
                {
                    if (_lastNow - _sources[i].LastArrival <= SourceExpireSeconds) n++;
                }
                return n;
            }
        }

        /// The frame rate of the client (smoothed), set by the caller: "90% of the frame rate" is measured against it.
        public float ClientFramesPerSecond { get; set; } = 90f;

        /// The updates per second of a sender that sends bundles and has been below <see cref="SlowWarnBelow"/> for more than <see cref="SlowWarnSeconds"/>; otherwise 0.
        public float SlowVrcftRate
        {
            get
            {
                if (ClientFramesPerSecond < SlowWarnMinClientFps) return 0f;
                float rate = 0f;
                for (int i = 0; i < _sources.Count; i++)
                {
                    SourceState src = _sources[i];
                    if (!src.Bundled || _lastNow - src.LastArrival > SourceExpireSeconds) continue;
                    if (!float.IsNegativeInfinity(src.BelowSince) && _lastNow - src.BelowSince > SlowWarnSeconds) rate = src.Rate;
                }
                return rate;
            }
        }

        /// How many frames the latest drain carried (1 for steady tracking). 0 when it had no face tracking.
        public int LastDrainFrames { get; private set; }

        public int GetKey(string path)
        {
            if (_keys.TryGetValue(path, out int key)) return key;
            key = _states.Count;
            _states.Add(new KeyState());
            _keys.Add(path, key);
            return key;
        }

        /// A number for who sent this message (its address and port); 0 when it is not known.
        public static int SourceIdOf(System.Net.IPEndPoint sender)
        {
            if (sender == null) return 0;
            return (sender.Address.GetHashCode() * 397) ^ sender.Port;
        }

        private SourceState SourceFor(int sourceId, out int slot)
        {
            if (!_sourceSlots.TryGetValue(sourceId, out slot))
            {
                slot = _sources.Count;
                _sources.Add(new SourceState { Id = sourceId });
                _sourceSlots.Add(sourceId, slot);
            }
            return _sources[slot];
        }

        public void BeginDrain()
        {
            _drainId++;
            _maxCount = 0;
            _touched.Clear();
        }

        private void Touch(SourceState src, int slot)
        {
            if (src.DrainId == _drainId) return;
            src.DrainId = _drainId;
            src.KeyFrames = 0;
            src.BlobsThisDrain = 0;
            _touched.Add(slot);
        }

        /// Counts a sample of this address (<paramref name="bundled"/>: it came in an OSC bundle; sent by <paramref name="sourceId"/>, see <see cref="SourceIdOf"/>) in the current drain.
        public void Count(int key, int sourceId = 0, bool bundled = false)
        {
            SourceState src = SourceFor(sourceId, out int slot);
            Touch(src, slot);
            if (bundled) src.Bundled = true;
            KeyState s = _states[key];
            s.Source = slot;
            if (s.DrainId != _drainId)
            {
                s.DrainId = _drainId;
                s.CountThisDrain = 0;
            }
            s.CountThisDrain++;
            if (s.CountThisDrain > src.KeyFrames) src.KeyFrames = s.CountThisDrain;
            if (s.CountThisDrain > _maxCount) _maxCount = s.CountThisDrain;
        }

        /// Counts one whole frame that the source delivered as a native blob (its values may not all change, so they may not all be counted by <see cref="Count"/>).
        public void CountBlob(int sourceId)
        {
            SourceState src = SourceFor(sourceId, out int slot);
            Touch(src, slot);
            src.Bundled = true;   // only VRCFaceTracking sends this
            src.BlobsThisDrain++;
        }

        /// Call once per Update, also when nothing arrived.
        public bool Detect(float now)
        {
            _lastNow = now;
            int k = _maxCount;
            for (int i = 0; i < _touched.Count; i++)
            {
                SourceState src = _sources[_touched[i]];
                int frames = Math.Max(src.KeyFrames, src.BlobsThisDrain);
                if (frames > k) k = frames;
                MeasureRate(src, now, frames);
            }
            LastDrainFrames = k;

            if (!Chugging && _active.Count > 0)
            {
                for (int i = 0; i < _active.Count; i++) _states[_active[i]].Active = false;
                _active.Clear();
            }

            return Chugging;
        }

        /// Updates per second of one sender. Only the time in which tracking was flowing counts: a gap longer than <see cref="ActiveGapSeconds"/>
        /// (nothing changed, so nothing was sent) is left out, together with the frames that ended it.
        private void MeasureRate(SourceState src, float now, int frames)
        {
            if (frames <= 0) return;
            float previous = src.LastArrival;
            src.LastArrival = now;
            if (!src.WindowOpen)
            {
                src.WindowOpen = true;
                src.WindowStart = now;
                src.Frames = 0;
                src.ActiveTime = 0f;
                return;
            }
            float dt = now - previous;
            if (dt <= ActiveGapSeconds)
            {
                src.ActiveTime += dt;
                src.Frames += frames;
            }
            if (now - src.WindowStart < RateWindowSeconds) return;

            bool measured = src.ActiveTime >= RateMinActiveSeconds;
            float rate = measured ? src.Frames / src.ActiveTime : 0f;
            src.WindowStart = now;
            src.Frames = 0;
            src.ActiveTime = 0f;
            if (!measured || rate < RateIdleBelow) return;   // too little tracking in this window to say anything

            src.Rate = rate;
            src.RateAt = now;

            float limit = BasisFaceSmoothingModes.RateLimit(_mode, ClientFramesPerSecond);
            if (rate < limit)
            {
                src.HighWindows = 0;
                if (++src.LowWindows >= RateBucketsToChange) src.Low = true;
            }
            else
            {
                src.LowWindows = 0;
                if (++src.HighWindows >= RateBucketsToChange) src.Low = false;
            }

            if (rate < SlowWarnBelow)
            {
                if (float.IsNegativeInfinity(src.BelowSince)) src.BelowSince = now;
            }
            else
            {
                src.BelowSince = float.NegativeInfinity;
            }
        }

        /// Senders heard lately, with their measured rate (0 when it could not be measured yet), for display.
        public int ListSenders(float[] rates, bool[] smoothed, bool[] quiet)
        {
            int n = 0;
            for (int i = 0; i < _sources.Count && n < rates.Length; i++)
            {
                SourceState src = _sources[i];
                float silence = _lastNow - src.LastArrival;
                if (silence > SenderListSeconds) continue;
                rates[n] = src.Rate;
                quiet[n] = silence > 1f;
                smoothed[n] = _mode == BasisFaceSmoothingMode.Always || src.Low;
                n++;
            }
            return n;
        }

        /// A sample, in the order they were received. Only while <see cref="Chugging"/>.
        public void Push(int key, float value)
        {
            KeyState s = _states[key];
            if (s.PendingCount == 0) _pending.Add(key);
            if (s.PendingCount == MaxSamplesPerAddress)
            {
                Array.Copy(s.Samples, 1, s.Samples, 0, MaxSamplesPerAddress - 1);
                s.PendingCount--;
            }
            s.Samples[s.PendingCount++] = value;
        }

        /// Plans the replay of everything that was pushed.
        public void Commit(float now)
        {
            for (int p = 0; p < _pending.Count; p++)
            {
                int key = _pending[p];
                KeyState s = _states[key];
                int k = s.PendingCount;
                s.PendingCount = 0;

                float gap = now - s.LastArrival;
                s.LastArrival = now;
                float startValue = s.Active ? ValueAt(s, now) : s.Current;

                bool ramp = s.HasValue && (_mode == BasisFaceSmoothingMode.Always || _sources[s.Source].Low);
                s.StartTime = now;
                s.StartValue = ramp ? startValue : s.Samples[k - 1];
                s.Window = ramp ? Math.Min(gap, MaxLagSeconds) : 0f;
                s.Count = k;
                Array.Copy(s.Samples, s.Targets, k);
                s.HasValue = true;
                if (!s.Active)
                {
                    s.Active = true;
                    _active.Add(key);
                }
            }
            _pending.Clear();
        }

        /// The addresses whose value has to be sent this frame, and what to send. Index them with <see cref="OutputKey"/> and <see cref="OutputValue"/>.
        public int Advance(float now)
        {
            _output.Clear();
            for (int i = _active.Count - 1; i >= 0; i--)
            {
                int key = _active[i];
                KeyState s = _states[key];
                s.Current = ValueAt(s, now);
                _output.Add(key);
                if (s.Window <= 0f || now >= s.StartTime + s.Window)
                {
                    s.Active = false;
                    _active.RemoveAt(i);
                }
            }
            return _output.Count;
        }

        public int OutputKey(int index) => _output[index];
        public float OutputValue(int index) => _states[_output[index]].Current;

        private static float ValueAt(KeyState s, float now)
        {
            int k = s.Count;
            if (s.Window <= 0f) return s.Targets[k - 1];
            float x = (now - s.StartTime) / s.Window * k;
            if (x >= k) return s.Targets[k - 1];
            if (x <= 0f) return s.StartValue;
            int i = (int)x;
            float a = i == 0 ? s.StartValue : s.Targets[i - 1];
            float b = s.Targets[i];
            return a + (b - a) * (x - i);
        }
    }
}
