using HVR.Basis.Comms.OSC;
using NUnit.Framework;

namespace HVR.Basis.Comms.Tests
{
    public class BasisStuckFaceDetectorTests
    {
        private float _now;
        private int _tick;
        private readonly byte[] _blob = new byte[102];

        /// faceEvery: the face changes in one packet out of that many. 0: never.
        private void Send(BasisStuckFaceDetector sut, float seconds, bool gaze, int faceEvery, float rate = 90f, int faceByte = 40)
        {
            for (float end = _now + seconds; _now < end; _now += 1f / rate)
            {
                _tick++;
                if (gaze) _blob[0] = (byte)_tick;
                if (faceEvery > 0 && _tick % faceEvery == 0) _blob[faceByte]++;
                sut.Receive(_blob, _now);
            }
        }

        private BasisStuckFaceDetector Healthy()
        {
            _now = 0f;
            var sut = new BasisStuckFaceDetector();
            Send(sut, 30f, true, 3);
            Assert.That(sut.IsStuck, Is.False);
            return sut;
        }

        [Test]
        public void It_should_find_a_face_that_stops_while_the_gaze_moves()
        {
            var sut = Healthy();
            Send(sut, 7f, true, 0);
            Assert.That(sut.IsStuck, Is.False, "too early");
            Send(sut, 5f, true, 0);
            Assert.That(sut.IsStuck, Is.True);
        }

        [Test]
        public void It_should_find_it_when_a_new_face_gets_through_now_and_then()
        {
            var sut = Healthy();
            Send(sut, 25f, true, 630); // every 7 seconds
            Assert.That(sut.IsStuck, Is.True);
        }

        [Test]
        public void It_should_find_it_at_the_low_rate_of_a_minimized_window()
        {
            var sut = Healthy();
            Send(sut, 25f, true, 0, 31f);
            Assert.That(sut.IsStuck, Is.True);
        }

        [Test]
        public void It_should_not_mind_a_quiet_face()
        {
            var sut = Healthy();
            Send(sut, 60f, true, 30);
            Assert.That(sut.IsStuck, Is.False);
        }

        [Test]
        public void It_should_not_mind_closed_eyes_or_a_headset_that_is_off()
        {
            var sut = Healthy();
            Send(sut, 120f, false, 0);
            Assert.That(sut.IsStuck, Is.False);
        }

        [Test]
        public void It_should_say_nothing_without_a_mouth_tracker()
        {
            _now = 0f;
            var sut = new BasisStuckFaceDetector();
            Send(sut, 10f, true, 20, 90f, 8); // the lids
            Send(sut, 60f, true, 0);
            Assert.That(sut.IsStuck, Is.False);
        }

        [Test]
        public void It_should_notice_when_the_face_moves_again()
        {
            var sut = Healthy();
            Send(sut, 25f, true, 0);
            Assert.That(sut.IsStuck, Is.True);
            Send(sut, 3f, true, 3);
            Assert.That(sut.IsStuck, Is.False);
        }

        [Test]
        public void It_should_start_over_after_a_gap()
        {
            var sut = Healthy();
            Send(sut, 7f, true, 0);
            _now += 5f;
            Send(sut, 7f, true, 0);
            Assert.That(sut.IsStuck, Is.False);
        }
    }
}
