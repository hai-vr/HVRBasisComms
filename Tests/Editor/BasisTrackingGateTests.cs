using System.Collections.Generic;
using HVR.Basis.Comms.OSC;
using NUnit.Framework;

namespace HVR.Basis.Comms.Tests
{
    public class BasisTrackingGateTests
    {
        private const string Gaze = "FT/v2/EyeLeftX", Lid = "FT/v2/EyeLidLeft", Jaw = "FT/v2/JawOpen";

        [Test]
        public void It_should_not_open_for_a_value_that_is_repeated()
        {
            var sut = new BasisTrackingGate<string>();
            for (int i = 0; i < 1000; i++) Assert.That(sut.Receive(true, Gaze, 0.4f, "a"), Is.False);
            Assert.That(sut.IsOpen(true), Is.False);
        }

        [Test]
        public void It_should_open_at_the_second_change_of_one_value()
        {
            var sut = new BasisTrackingGate<string>();
            Assert.That(sut.Receive(true, Gaze, 0.4f, "a"), Is.False);
            Assert.That(sut.Receive(true, Gaze, 0.5f, "b"), Is.False);
            Assert.That(sut.Receive(true, Gaze, 0.5f, "b"), Is.False);
            Assert.That(sut.Receive(true, Gaze, 0.4f, "c"), Is.True);
            Assert.That(sut.IsOpen(true), Is.True);
        }

        [Test]
        public void It_should_not_open_when_many_values_change_once()
        {
            var sut = new BasisTrackingGate<string>();
            foreach (float value in new[] { 0.4f, 0f })
            {
                sut.Receive(true, Gaze, value, "gaze");
                sut.Receive(true, Lid, value, "lid");
            }
            Assert.That(sut.IsOpen(true), Is.False, "the last thing a tracker sends when it stops");
        }

        [Test]
        public void It_should_keep_eyes_and_face_apart()
        {
            var sut = new BasisTrackingGate<string>();
            for (int i = 0; i < 3; i++) sut.Receive(false, Jaw, i, "jaw");
            Assert.That(sut.IsOpen(false), Is.True);
            Assert.That(sut.IsOpen(true), Is.False);
        }

        [Test]
        public void It_should_release_the_latest_of_each_value_also_of_those_that_did_not_change()
        {
            var sut = new BasisTrackingGate<string>();
            sut.Receive(true, Lid, 1f, "steady lid");
            for (int i = 0; i < 3; i++) sut.Receive(true, Gaze, i, "gaze " + i);
            var released = new List<string>();
            sut.Release(true, released);
            Assert.That(released.Count, Is.EqualTo(2));
            Assert.That(released.Contains("steady lid"), Is.True);
            Assert.That(released.Contains("gaze 2"), Is.True);
        }

        [Test]
        public void Regression_a_frozen_gaze_must_not_switch_eye_tracking_on_again_after_a_reset()
        {
            var sut = new BasisTrackingGate<string>();
            for (int i = 0; i < 3; i++) sut.Receive(true, Gaze, i, "gaze");
            sut.Reset(true);
            for (int i = 0; i < 100; i++) sut.Receive(true, Gaze, 0.4f, "frozen");
            Assert.That(sut.IsOpen(true), Is.False);
            for (int i = 0; i < 3; i++) sut.Receive(true, Gaze, 0.1f * i, "headset is back on");
            Assert.That(sut.IsOpen(true), Is.True);
        }
    }
}
