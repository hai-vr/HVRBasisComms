using System;
using System.Collections.Generic;

namespace HVR.Basis.Comms.OSC
{
    /// <summary>
    /// Keeps back eye tracking and face tracking, each on its own, until the values really change. A program may go on sending the last thing it saw
    /// while nobody wears the headset (VRCFaceTracking does, many times per second): that is not tracking.
    ///
    /// One value has to change <see cref="ChangesNeeded"/> times. Once is not enough: a tracker that stops may still send a last, different value.
    /// It has to see what was received, before any smoothing: that turns one change into many.
    /// </summary>
    internal sealed class BasisTrackingGate<TMessage>
    {
        public const int ChangesNeeded = 2;

        private sealed class Held
        {
            public float Value;
            public int Changes;
            public TMessage Message;
        }

        private sealed class Kind
        {
            public bool Open;
            public readonly Dictionary<string, Held> ByAddress = new Dictionary<string, Held>(StringComparer.Ordinal);
        }

        private readonly Kind _eyes = new Kind(), _face = new Kind();

        public bool IsOpen(bool eyes) => (eyes ? _eyes : _face).Open;

        /// Keeps the message back while closed. Returns true if this opened it: then <see cref="Release"/> gives what was kept back, this message included.
        public bool Receive(bool eyes, string address, float value, TMessage message)
        {
            Kind kind = eyes ? _eyes : _face;
            if (kind.Open || float.IsNaN(value)) return false;
            if (!kind.ByAddress.TryGetValue(address, out Held held))
            {
                kind.ByAddress.Add(address, new Held { Value = value, Message = message });
                return false;
            }
            held.Message = message;
            if (held.Value == value) return false;
            held.Value = value;
            if (++held.Changes < ChangesNeeded) return false;
            kind.Open = true;
            return true;
        }

        /// The latest message of each address that was kept back.
        public void Release(bool eyes, List<TMessage> output)
        {
            Kind kind = eyes ? _eyes : _face;
            foreach (Held held in kind.ByAddress.Values) output.Add(held.Message);
            kind.ByAddress.Clear();
        }

        public void Reset(bool eyes)
        {
            Kind kind = eyes ? _eyes : _face;
            kind.Open = false;
            kind.ByAddress.Clear();
        }
    }
}
