using System;

namespace HVR.Basis.Comms.OSC
{
    /// <summary>
    /// What the face tracking source delivered over a window (a few seconds): to see, in a log, whether it arrives steadily or in bursts.
    /// Only used when the monitor is switched on, see OSCAcquisitionServer.
    /// </summary>
    internal sealed class BasisOscArrivalStats
    {
        public const float WindowSeconds = 5f;

        private float _windowStart = float.NaN;
        private float _lastDrain = float.NaN;
        private int _drains, _frames, _maxFrames;
        private float _maxGap;
        private int _burstDrains;

        /// A drain that held <paramref name="frames"/> frames (1 for steady tracking).
        public void Add(float now, int frames)
        {
            if (float.IsNaN(_windowStart)) _windowStart = now;
            if (!float.IsNaN(_lastDrain)) _maxGap = Math.Max(_maxGap, now - _lastDrain);
            _lastDrain = now;
            _drains++;
            _frames += frames;
            if (frames > _maxFrames) _maxFrames = frames;
            if (frames >= 2) _burstDrains++;
        }

        /// When the window is over, returns a line that describes it, and starts the next window.
        public bool TryFlush(float now, out string line)
        {
            line = null;
            if (float.IsNaN(_windowStart) || now - _windowStart < WindowSeconds) return false;

            float seconds = now - _windowStart;
            line = $"{_frames} frames in {_drains} drains over {seconds:0.0} s ({_frames / seconds:0.0} frames/s); " +
                   $"longest gap {_maxGap * 1000f:0} ms; most frames in one drain {_maxFrames}; drains with 2 or more frames {_burstDrains}";
            _windowStart = now;
            _drains = _frames = _maxFrames = _burstDrains = 0;
            _maxGap = 0f;
            return true;
        }
    }
}
