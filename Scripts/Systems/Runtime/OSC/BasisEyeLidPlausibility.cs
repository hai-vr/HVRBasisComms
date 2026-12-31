using UnityEngine;

namespace HVR.Basis.Comms.OSC
{
    internal sealed class BasisEyeLidPlausibility
    {
        public const float ClosedBelow = 0.3f;
        public const float ClosedTimeConstant = 4f;
        public const float AcceptClosedShare = 0.25f;
        public const float SampleStaleSeconds = 1f;

        private float _lastLidSampleTime = float.NegativeInfinity;
        private float _lidLeft, _lidRight;
        private float _closedShare = 1f;

        public bool Valid { get; private set; }

        /// The source has to be accepted again. Nothing else takes the acceptance away.
        public void Reset()
        {
            Valid = false;
            _closedShare = 1f;
            _lidLeft = _lidRight = 0f;
            _lastLidSampleTime = float.NegativeInfinity;
        }

        public void LidSample(float now, bool left, bool right, float lid)
        {
            _lastLidSampleTime = now;
            if (left) _lidLeft = lid;
            if (right) _lidRight = lid;
        }

        public bool Tick(float now, float deltaTime)
        {
            bool closedNow = Mathf.Max(_lidLeft, _lidRight) < ClosedBelow;

            if (now - _lastLidSampleTime < SampleStaleSeconds)
            {
                float closed = closedNow ? 1f : 0f;
                _closedShare += (closed - _closedShare) * Mathf.Clamp01(deltaTime / ClosedTimeConstant);

                // The share only decides whether a source is accepted as a real eye tracker (a fake one sends lids that
                // are mostly closed). Once accepted, the user may keep both eyes closed for as long as they like,
                // and a source that sends nothing is still accepted (closed eyes do not change).
                if (!Valid && _closedShare < AcceptClosedShare) Valid = true;
            }

            return Valid;
        }
    }
}
