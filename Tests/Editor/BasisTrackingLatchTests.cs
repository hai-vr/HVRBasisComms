using HVR.Basis.Comms.OSC;
using NUnit.Framework;

namespace HVR.Basis.Comms.Tests
{
    public class BasisTrackingLatchTests
    {
        [Test]
        public void It_should_switch_eyes_and_face_on_separately()
        {
            var sut = new BasisTrackingLatch();
            Assert.That(sut.Receive(true, 0.5f), Is.True);
            Assert.That(sut.Eyes, Is.True);
            Assert.That(sut.Face, Is.False);
            Assert.That(sut.Receive(false, -0.5f), Is.True);
            Assert.That(sut.Face, Is.True);
        }

        [Test]
        public void It_should_say_only_once_that_it_was_switched_on()
        {
            var sut = new BasisTrackingLatch();
            sut.Receive(true, 0.5f);
            Assert.That(sut.Receive(true, 0.6f), Is.False);
        }

        [Test]
        public void It_should_stay_on_when_the_values_go_back_to_zero()
        {
            var sut = new BasisTrackingLatch();
            sut.Receive(true, 0.5f);
            sut.Receive(true, 0f);
            Assert.That(sut.Eyes, Is.True, "closed eyes are tracked eyes");
        }

        [Test]
        public void It_should_not_take_the_zeros_a_program_starts_with_for_tracking()
        {
            var sut = new BasisTrackingLatch();
            Assert.That(sut.Receive(false, 0f), Is.False);
            Assert.That(sut.Face, Is.False);
        }

        [Test]
        public void A_reset_should_only_switch_off_its_own_and_data_should_switch_it_on_again()
        {
            var sut = new BasisTrackingLatch();
            sut.Receive(true, 1f);
            sut.Receive(false, 1f);
            sut.ResetEyes();
            Assert.That(sut.Eyes, Is.False);
            Assert.That(sut.Face, Is.True);
            sut.Receive(false, 1f);
            Assert.That(sut.Eyes, Is.False);
            sut.Receive(true, 1f);
            Assert.That(sut.Eyes, Is.True);
        }

        [Test]
        public void It_should_tell_eye_addresses_from_face_addresses()
        {
            foreach (string eye in new[] { "FT/v2/EyeLeftX", "FT/v2/EyeLid", "FT/v2/EyeSquintLeft", "FT/v2/PupilDilation", "FT/v2/BrowInnerUp" })
                Assert.That(BasisTrackingLatch.IsEyeAddress(eye), Is.True, eye);
            foreach (string face in new[] { "FT/v2/JawOpen", "FT/v2/CheekSquintLeft", "FT/v2/TongueOut", "FT/v2/MouthClosed" })
                Assert.That(BasisTrackingLatch.IsEyeAddress(face), Is.False, face);
        }
    }
}
