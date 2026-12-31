using System;

namespace HVR.Basis.Comms.OSC
{
    /// <summary>
    /// Whether eye tracking and face tracking are ON, each on its own. Receiving data switches one ON, and it stays ON: receiving nothing does not mean
    /// that nothing is tracked (senders only send what changes, and closed eyes do not change). Only a reset switches it OFF.
    /// </summary>
    internal sealed class BasisTrackingLatch
    {
        public bool Eyes { get; private set; }
        public bool Face { get; private set; }

        /// Returns true if this switched something ON. A value of 0 does not: a program sends every address once when it starts,
        /// also those that nothing tracks (an eye tracker without a mouth tracker sends a mouth full of zeros).
        public bool Receive(bool isEye, float value)
        {
            if (value == 0f || float.IsNaN(value) || (isEye ? Eyes : Face)) return false;
            if (isEye) Eyes = true;
            else Face = true;
            return true;
        }

        public void ResetEyes() => Eyes = false;
        public void ResetFace() => Face = false;

        /// Gaze, lids, squint, pupils, and the brows (eye trackers report brows, worked out from the lids).
        public static bool IsEyeAddress(string address)
        {
            int start = address.LastIndexOf('/') + 1;
            return StartsAt(address, start, "Eye") || StartsAt(address, start, "Pupil") || StartsAt(address, start, "Brow");
        }

        private static bool StartsAt(string text, int start, string word) => string.CompareOrdinal(text, start, word, 0, word.Length) == 0;
    }
}
