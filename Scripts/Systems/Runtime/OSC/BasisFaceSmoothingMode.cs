using Basis.Scripts.Device_Management.EyeTracking;

namespace HVR.Basis.Comms.OSC
{
    /// <summary>The "Smooth face tracking" setting.</summary>
    public enum BasisFaceSmoothingMode
    {
        Always,
        /// Only for the parts of the face that change less often than 90% of the frame rate of the client.
        BelowNinetyPercentOfFramerate,
        /// Only for the parts of the face that change less than 85 times per second.
        Below85,
        Never,
    }

    public static class BasisFaceSmoothingModes
    {
        public static BasisFaceSmoothingMode FromKey(string key)
        {
            switch (key)
            {
                case BasisFaceTrackingSmoothing.Always: return BasisFaceSmoothingMode.Always;
                case BasisFaceTrackingSmoothing.Below85: return BasisFaceSmoothingMode.Below85;
                case BasisFaceTrackingSmoothing.Never: return BasisFaceSmoothingMode.Never;
                default: return BasisFaceSmoothingMode.BelowNinetyPercentOfFramerate;
            }
        }

        /// What changes less often than this per second is smoothed (0 = never by rate). For 85 one less is used: the rate is measured
        /// from arrival times, which jitter by a client frame, and a steady 85 per second must not count as slow.
        public static float RateLimit(BasisFaceSmoothingMode mode, float clientFramesPerSecond)
        {
            switch (mode)
            {
                case BasisFaceSmoothingMode.BelowNinetyPercentOfFramerate: return 0.9f * clientFramesPerSecond;
                case BasisFaceSmoothingMode.Below85: return 84f;
                default: return 0f;
            }
        }
    }
}
