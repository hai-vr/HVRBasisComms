using System;

namespace HVR.Basis.Comms.OSC
{
    /// <summary>
    /// Finds out from the native face data of VRCFaceTracking alone that it keeps sending an old face: the gaze moves, while the mouth, the lids and
    /// the brows (almost) never change. Seen when its window is minimized: the packets still arrive at a good rate, so the rate says nothing.
    /// A real face is never that still: the values of a tracker always tremble a little.
    /// </summary>
    internal sealed class BasisStuckFaceDetector
    {
        /// Only seconds in which the gaze moved count: with the headset off or the eyes closed, nothing moves and nothing is wrong.
        public const int WindowSeconds = 10;
        /// A stuck sender still lets a new face through now and then.
        public const float StuckBelowShare = 0.01f;
        private const float GapSeconds = 2f;

        private const int LidStart = 8, PupilStart = 10, ShapeStart = 14;
        /// The first shapes (squint, wide, brows) are made from the eyes.
        private const int MouthStart = ShapeStart + 12;

        private readonly int[] _packets = new int[WindowSeconds];
        private readonly int[] _changes = new int[WindowSeconds];
        private int _seconds, _next;

        private byte[] _last;
        private float _lastTime, _secondStart;
        private int _secondPackets, _secondChanges;
        private bool _gazeMoved;
        /// Without a mouth tracker only the lids are left, and someone may well not blink for a while.
        private bool _mouthWasTracked;

        public bool IsStuck { get; private set; }

        public void Reset()
        {
            _last = null;
            _mouthWasTracked = false;
            Forget();
        }

        private void Forget()
        {
            _seconds = _next = 0;
            _secondPackets = _secondChanges = 0;
            _gazeMoved = false;
            IsStuck = false;
        }

        public void Receive(byte[] blob, float now)
        {
            if (_last == null || _last.Length != blob.Length || now - _lastTime > GapSeconds)
            {
                Forget();
                _secondStart = now;
                _last = (byte[])blob.Clone();
                _lastTime = now;
                return;
            }

            if (now - _secondStart >= 1f) EndSecond(now);

            _lastTime = now;
            _secondPackets++;
            if (Differs(blob, 0, LidStart) || Differs(blob, PupilStart, ShapeStart)) _gazeMoved = true;
            bool mouth = Differs(blob, MouthStart, blob.Length);
            if (mouth) _mouthWasTracked = true;
            if (mouth || Differs(blob, LidStart, PupilStart) || Differs(blob, ShapeStart, MouthStart)) _secondChanges++;
            Buffer.BlockCopy(blob, 0, _last, 0, blob.Length);
        }

        private void EndSecond(float now)
        {
            if (_gazeMoved)
            {
                _packets[_next] = _secondPackets;
                _changes[_next] = _secondChanges;
                _next = (_next + 1) % WindowSeconds;
                if (_seconds < WindowSeconds) _seconds++;

                int packets = 0, changes = 0;
                for (int i = 0; i < _seconds; i++)
                {
                    packets += _packets[i];
                    changes += _changes[i];
                }
                IsStuck = _mouthWasTracked && _seconds == WindowSeconds && changes < packets * StuckBelowShare;
            }
            _secondStart = now;
            _secondPackets = _secondChanges = 0;
            _gazeMoved = false;
        }

        private bool Differs(byte[] blob, int from, int to)
        {
            to = Math.Min(to, blob.Length);
            for (int i = from; i < to; i++)
            {
                if (blob[i] != _last[i]) return true;
            }
            return false;
        }
    }
}
