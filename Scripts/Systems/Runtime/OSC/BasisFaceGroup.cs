using System;
using Basis.Scripts.Device_Management.EyeTracking;

namespace HVR.Basis.Comms.OSC
{
    /// Which part of the face something belongs to.
    internal static class BasisFaceGroups
    {
        public const int Count = BasisFaceTrackingSender.PartCount;

        /// From an address such as FT/v2/JawOpen, or the path of a message.
        public static BasisFaceTrackingPart Of(string address)
        {
            int start = address.LastIndexOf('/') + 1;
            if (StartsAt(address, start, "Pupil")) return BasisFaceTrackingPart.Gaze;
            if (StartsAt(address, start, "Brow")) return BasisFaceTrackingPart.Brows;
            if (!StartsAt(address, start, "Eye")) return BasisFaceTrackingPart.Mouth;
            return address.EndsWith("X", StringComparison.Ordinal) || address.EndsWith("Y", StringComparison.Ordinal) ? BasisFaceTrackingPart.Gaze : BasisFaceTrackingPart.Eyelids;
        }

        /// From a byte of the native face data of VRCFaceTracking, see BasisVrcftNativeFaceDecoder.
        public static BasisFaceTrackingPart OfBlobByte(int index)
        {
            if (index < 8) return BasisFaceTrackingPart.Gaze;
            if (index < 10) return BasisFaceTrackingPart.Eyelids;  // openness
            if (index < 14) return BasisFaceTrackingPart.Gaze;     // pupils
            if (index < 18) return BasisFaceTrackingPart.Eyelids;  // squint, wide
            return index < 26 ? BasisFaceTrackingPart.Brows : BasisFaceTrackingPart.Mouth;
        }

        private static bool StartsAt(string text, int start, string word) => string.CompareOrdinal(text, start, word, 0, word.Length) == 0;
    }
}
