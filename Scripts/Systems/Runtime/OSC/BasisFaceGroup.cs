using System;

namespace HVR.Basis.Comms.OSC
{
    /// The parts of the face that a sender may update at different rates.
    internal enum BasisFaceGroup
    {
        /// Where the eyes look, and the pupils.
        Gaze,
        /// The lids, and what is made from them (wide, squint).
        Eyelids,
        Brows,
        /// Mouth, jaw, cheeks, nose, tongue.
        Mouth,
    }

    internal static class BasisFaceGroups
    {
        public const int Count = 4;
        public static string LabelOf(int group) => ((BasisFaceGroup)group).ToString();

        /// From an address such as FT/v2/JawOpen, or the path of a message.
        public static BasisFaceGroup Of(string address)
        {
            int start = address.LastIndexOf('/') + 1;
            if (StartsAt(address, start, "Pupil")) return BasisFaceGroup.Gaze;
            if (StartsAt(address, start, "Brow")) return BasisFaceGroup.Brows;
            if (!StartsAt(address, start, "Eye")) return BasisFaceGroup.Mouth;
            return address.EndsWith("X", StringComparison.Ordinal) || address.EndsWith("Y", StringComparison.Ordinal) ? BasisFaceGroup.Gaze : BasisFaceGroup.Eyelids;
        }

        /// From a byte of the native face data of VRCFaceTracking, see BasisVrcftNativeFaceDecoder.
        public static BasisFaceGroup OfBlobByte(int index)
        {
            if (index < 8) return BasisFaceGroup.Gaze;
            if (index < 10) return BasisFaceGroup.Eyelids;  // openness
            if (index < 14) return BasisFaceGroup.Gaze;     // pupils
            if (index < 18) return BasisFaceGroup.Eyelids;  // squint, wide
            return index < 26 ? BasisFaceGroup.Brows : BasisFaceGroup.Mouth;
        }

        private static bool StartsAt(string text, int start, string word) => string.CompareOrdinal(text, start, word, 0, word.Length) == 0;
    }

    /// What one sender delivers, for the settings page.
    internal sealed class BasisFaceSenderStatus
    {
        /// Packets, whether something changed in them or not. 0: not measured yet.
        public float UpdatesPerSecond;
        /// Nothing arrives at the moment.
        public bool Quiet;
        /// By BasisFaceGroup: how often its values changed during the last second.
        public readonly float[] ChangesPerSecond = new float[BasisFaceGroups.Count];
        public readonly bool[] Smoothed = new bool[BasisFaceGroups.Count];
    }
}
