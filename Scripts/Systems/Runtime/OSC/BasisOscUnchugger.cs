using System;
using System.Collections.Generic;
using Basis.Scripts.Device_Management.EyeTracking;

namespace HVR.Basis.Comms.OSC
{
    /// <summary>
    /// Smooths face tracking whose values change too rarely: the frames between the ones received are made here.
    ///
    /// Two rates are measured for each sender (the programs that send us face and eye tracking can be different ones):
    /// - The updates per second: the packets, whatever is in them. Only to show it, and for <see cref="SlowVrcftRate"/>.
    /// - The changes per second of each <see cref="BasisFaceTrackingPart"/>. A sender may repeat an old face at a good rate, or have a slow gaze and a fast mouth
    ///   (VRCFaceTracking does, depending on what the tracker gives it). This one decides about the smoothing, for each group on its own.
    ///
    /// A value that does not move does not change either, and that is not a low rate. So the changes are only timed while they follow each other: a gap of
    /// more than <see cref="ActiveGapSeconds"/>, or one that is much longer than usual for that group, is left out. Below the limit of
    /// <see cref="Mode"/> for <see cref="SwitchSeconds"/> of such time, the group is smoothed; as long at or above it, no longer.
    /// <see cref="BasisFaceSmoothingMode.Always"/> smooths every group, <see cref="BasisFaceSmoothingMode.Never"/> nothing.
    ///
    /// A smoothed value goes from what is shown right now to the new sample, in the time that usually passes between two changes, at most
    /// <see cref="MaxLagSeconds"/>. When the next sample arrives, what is left is dropped: there is no backlog.
    /// (Several samples of one address in one drain are replayed in order.)
    /// </summary>
    internal sealed class BasisOscUnchugger
    {
        public const float MaxLagSeconds = 0.08f;
        public const int MaxSamplesPerAddress = 16;
        public const float RateWindowSeconds = 1.5f;
        /// How long the changes of a group must be too slow (or fast enough again) before its smoothing is switched, not counting the pauses.
        public const float SwitchSeconds = 1f;
        /// The rate of a group is taken from its last changes, and is not known before there are enough of them.
        private const int GapsKept = 64, GapsNeeded = 24;
        /// A gap that is this many times longer than the usual one is a pause.
        private const float PauseFactor = 3f;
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
        /// VRCFaceTracking below this many updates per second for this long is likely slowed down by Windows 11: without the timer that it asks for,
        /// it wakes up every 15.6 ms, 64 times per second at most. Otherwise it sends 70 to 95.
        public const float SlowWarnBelow = 65f;
        public const float SlowWarnSeconds = 60f;

        private sealed class KeyState
        {
            public readonly float[] Samples = new float[MaxSamplesPerAddress];
            public int PendingCount;
            public int DrainId = -1;
            public int CountThisDrain;
            public int ChangesThisDrain;

            public int Source;
            public int Group;
            public bool HasReceived;
            public float Received;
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
            public float LastArrival = float.NegativeInfinity;

            public bool WindowOpen;
            public float WindowStart, ActiveTime;
            public int Frames;

            public float Rate;                 // the last window that could be measured
            public float RateAt = float.NegativeInfinity;

            public readonly GroupState[] Groups = new GroupState[BasisFaceGroups.Count];
            public byte[] LastBlob;
            /// Sends the native face data, which only VRCFaceTracking does.
            public bool Native;
            public float BelowSince = float.NegativeInfinity;
        }

        private sealed class GroupState
        {
            public int ChangesThisDrain;
            public float LastChange = float.NegativeInfinity;
            public readonly float[] Gaps = new float[GapsKept];
            public int GapCount, NextGap;
            public float Rate;                 // changes per second while it moves; 0 when not known
            public float LowTime, HighTime;
            public bool Low;

            public int ShownCount;
            public float Shown;                // changes during the last second
        }
        private readonly float[] _sorted = new float[GapsKept];
        private float _shownSince = float.NegativeInfinity;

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
                    foreach (GroupState group in _sources[i].Groups)
                    {
                        group.LowTime = group.HighTime = 0f;
                        group.Low = group.Rate > 0f && group.Rate < limit;
                    }
                }
            }
        }

        /// On while samples have to go through <see cref="Push"/>: a group is too slow, or "Always". Also until the last smoothed value has arrived.
        public bool Chugging => _mode != BasisFaceSmoothingMode.Never && (_mode == BasisFaceSmoothingMode.Always || LowRate || _active.Count > 0);

        /// True while a group of a sender changes less often than the setting allows. Silence does not change it (closed eyes send nothing):
        /// smoothing is there from the first value that comes after it.
        public bool LowRate => LowGroups != 0;

        /// The groups that are too slow, one bit for each <see cref="BasisFaceTrackingPart"/>.
        public int LowGroups
        {
            get
            {
                int groups = 0;
                for (int i = 0; i < _sources.Count; i++)
                {
                    for (int g = 0; g < BasisFaceGroups.Count; g++)
                    {
                        if (_sources[i].Groups[g].Low) groups |= 1 << g;
                    }
                }
                return groups;
            }
        }

        /// The lowest updates per second of the senders heard lately.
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

        /// The updates per second of VRCFaceTracking when they have been below <see cref="SlowWarnBelow"/> for more than <see cref="SlowWarnSeconds"/>; otherwise 0.
        /// Only with its native face data, which comes with every update. (Its other messages only come when something changes: few of them say nothing.)
        /// The frame rate of the client does not matter: the packets that arrive during one frame are all counted.
        public float SlowVrcftRate
        {
            get
            {
                float rate = 0f;
                for (int i = 0; i < _sources.Count; i++)
                {
                    SourceState src = _sources[i];
                    if (!src.Native || _lastNow - src.LastArrival > SourceExpireSeconds) continue;
                    if (!float.IsNegativeInfinity(src.BelowSince) && _lastNow - src.BelowSince > SlowWarnSeconds) rate = src.Rate;
                }
                return rate;
            }
        }

        /// With <see cref="SlowVrcftRate"/>: how often the data of its slowest part changes per second, while that part moves. 0 when not known.
        public float SlowVrcftChanges
        {
            get
            {
                float lowest = 0f;
                for (int i = 0; i < _sources.Count; i++)
                {
                    SourceState src = _sources[i];
                    if (!src.Native || _lastNow - src.LastArrival > SourceExpireSeconds) continue;
                    foreach (GroupState group in src.Groups)
                    {
                        if (group.Rate <= 0f || _lastNow - group.LastChange > SlowWarnSeconds) continue;
                        if (lowest == 0f || group.Rate < lowest) lowest = group.Rate;
                    }
                }
                return lowest;
            }
        }

        /// How many frames the latest drain carried (1 for steady tracking). 0 when it had no face tracking.
        public int LastDrainFrames { get; private set; }

        public int GetKey(string path)
        {
            if (_keys.TryGetValue(path, out int key)) return key;
            key = _states.Count;
            _states.Add(new KeyState { Group = (int)BasisFaceGroups.Of(path) });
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
                var made = new SourceState();
                for (int g = 0; g < BasisFaceGroups.Count; g++) made.Groups[g] = new GroupState();
                _sources.Add(made);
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
            foreach (GroupState group in src.Groups) group.ChangesThisDrain = 0;
            _touched.Add(slot);
        }

        /// Counts a sample of this address in the current drain, sent by <paramref name="sourceId"/> (see <see cref="SourceIdOf"/>).
        /// After <see cref="CountBlob"/>: when the native face data came, the changes are taken from it, not from the values made from it.
        public void Count(int key, float value, int sourceId = 0)
        {
            SourceState src = SourceFor(sourceId, out int slot);
            Touch(src, slot);
            KeyState s = _states[key];
            s.Source = slot;
            if (s.DrainId != _drainId)
            {
                s.DrainId = _drainId;
                s.CountThisDrain = 0;
                s.ChangesThisDrain = 0;
            }
            s.CountThisDrain++;
            if (s.CountThisDrain > src.KeyFrames) src.KeyFrames = s.CountThisDrain;
            if (s.CountThisDrain > _maxCount) _maxCount = s.CountThisDrain;

            if (!s.HasReceived || s.Received != value)
            {
                s.HasReceived = true;
                s.Received = value;
                s.ChangesThisDrain++;
                GroupState group = src.Groups[s.Group];
                if (src.BlobsThisDrain == 0 && s.ChangesThisDrain > group.ChangesThisDrain) group.ChangesThisDrain = s.ChangesThisDrain;
            }
        }

        /// Counts one whole update that the source delivered as native face data.
        public void CountBlob(int sourceId, byte[] blob)
        {
            SourceState src = SourceFor(sourceId, out int slot);
            Touch(src, slot);
            src.Native = true;
            src.BlobsThisDrain++;

            byte[] last = src.LastBlob;
            if (last == null || last.Length != blob.Length)
            {
                src.LastBlob = (byte[])blob.Clone();
                return;
            }
            int changed = 0;
            for (int i = 0; i < blob.Length; i++)
            {
                if (blob[i] != last[i]) changed |= 1 << (int)BasisFaceGroups.OfBlobByte(i);
            }
            for (int g = 0; g < BasisFaceGroups.Count; g++)
            {
                if ((changed & (1 << g)) != 0) src.Groups[g].ChangesThisDrain++;
            }
            Buffer.BlockCopy(blob, 0, last, 0, blob.Length);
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
                foreach (GroupState group in src.Groups)
                {
                    if (group.ChangesThisDrain > 0) MeasureChanges(group, now);
                }
            }
            LastDrainFrames = k;

            if (now - _shownSince >= 1f)
            {
                for (int i = 0; i < _sources.Count; i++)
                {
                    foreach (GroupState group in _sources[i].Groups)
                    {
                        group.Shown = group.ShownCount / (now - _shownSince);
                        group.ShownCount = 0;
                    }
                }
                _shownSince = now;
            }

            if (_mode == BasisFaceSmoothingMode.Never && _active.Count > 0)
            {
                for (int i = 0; i < _active.Count; i++) _states[_active[i]].Active = false;
                _active.Clear();
            }

            return Chugging;
        }

        private void MeasureChanges(GroupState group, float now)
        {
            int changes = group.ChangesThisDrain;
            group.ShownCount += changes;
            float dt = now - group.LastChange;
            group.LastChange = now;
            if (dt > ActiveGapSeconds) return;

            // Several in one drain: when they came in between is not known, so they are spread evenly.
            for (int i = Math.Min(changes, MaxSamplesPerAddress); i > 0; i--)
            {
                group.Gaps[group.NextGap] = dt / changes;
                group.NextGap = (group.NextGap + 1) % GapsKept;
                if (group.GapCount < GapsKept) group.GapCount++;
            }
            if (group.GapCount < GapsNeeded) return;

            // The average, because the median of gaps that are seen at client frames is a whole number of client frames.
            Array.Copy(group.Gaps, _sorted, group.GapCount);
            Array.Sort(_sorted, 0, group.GapCount);
            float longest = PauseFactor * _sorted[group.GapCount / 2];
            float sum = 0f;
            int n = 0;
            while (n < group.GapCount && _sorted[n] <= longest) sum += _sorted[n++];
            if (sum <= 0f) return;
            group.Rate = n / sum;

            if (group.Rate < BasisFaceSmoothingModes.RateLimit(_mode, ClientFramesPerSecond))
            {
                group.HighTime = 0f;
                group.LowTime += dt;
                if (group.LowTime >= SwitchSeconds) group.Low = true;
            }
            else
            {
                group.LowTime = 0f;
                group.HighTime += dt;
                if (group.HighTime >= SwitchSeconds) group.Low = false;
            }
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

            if (rate < SlowWarnBelow)
            {
                if (float.IsNegativeInfinity(src.BelowSince)) src.BelowSince = now;
            }
            else
            {
                src.BelowSince = float.NegativeInfinity;
            }
        }

        /// Senders heard lately, for display. Returns how many.
        public int ListSenders(BasisFaceTrackingSender[] senders)
        {
            int n = 0;
            for (int i = 0; i < _sources.Count && n < senders.Length; i++)
            {
                SourceState src = _sources[i];
                float silence = _lastNow - src.LastArrival;
                if (silence > SenderListSeconds) continue;
                BasisFaceTrackingSender status = senders[n++];
                status.UpdatesPerSecond = src.Rate;
                status.Quiet = silence > 1f;
                for (int g = 0; g < BasisFaceGroups.Count; g++)
                {
                    status.ChangesPerSecond[g] = src.Groups[g].Shown;
                    status.Smoothed[g] = _mode == BasisFaceSmoothingMode.Always || src.Groups[g].Low;
                }
            }
            return n;
        }

        /// A sample that was used as it came, while not <see cref="Chugging"/>: smoothing will start from there.
        public void Pass(int key, float value, float now)
        {
            KeyState s = _states[key];
            s.Current = value;
            s.HasValue = true;
            s.LastArrival = now;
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

                GroupState group = _sources[s.Source].Groups[s.Group];
                bool ramp = s.HasValue && (_mode == BasisFaceSmoothingMode.Always || group.Low);
                // After a pause (a blink), the time since the previous sample says nothing: the next one will follow at the usual pace.
                if (group.Rate > 0f) gap = Math.Min(gap, 1.5f / group.Rate);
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
