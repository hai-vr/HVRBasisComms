namespace HVR.Basis.Comms.OSC
{
    /// <summary>The "Smooth face tracking" setting.</summary>
    public enum BasisFaceSmoothingMode
    {
        Always,
        /// Only for a sender that delivers fewer updates per second than 90% of the frame rate of the client.
        BelowNinetyPercentOfFramerate,
        /// Only for a sender that delivers fewer than 85 updates per second.
        Below85,
        Never,
    }

    public static class BasisFaceSmoothingModes
    {
        public const string AlwaysKey = "always", NinetyPercentKey = "below90percent", Below85Key = "below85", NeverKey = "never";
        public static readonly string[] Keys = { AlwaysKey, NinetyPercentKey, Below85Key, NeverKey };

        public static BasisFaceSmoothingMode FromKey(string key)
        {
            switch (key)
            {
                case AlwaysKey: return BasisFaceSmoothingMode.Always;
                case Below85Key: return BasisFaceSmoothingMode.Below85;
                case NeverKey: return BasisFaceSmoothingMode.Never;
                default: return BasisFaceSmoothingMode.BelowNinetyPercentOfFramerate;
            }
        }

        public static string ToKey(BasisFaceSmoothingMode mode)
        {
            switch (mode)
            {
                case BasisFaceSmoothingMode.Always: return AlwaysKey;
                case BasisFaceSmoothingMode.Below85: return Below85Key;
                case BasisFaceSmoothingMode.Never: return NeverKey;
                default: return NinetyPercentKey;
            }
        }

        /// A sender measured below this many updates per second is smoothed (0 = never by rate). For 85 one less is used: the rate is measured
        /// from arrival times, which jitter by a client frame, and a steady 85 per second sender must not count as slow.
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
