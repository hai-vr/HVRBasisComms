using System;
using System.Collections.Generic;
using HVR.Basis.Comms.OSC;
using NUnit.Framework;

namespace HVR.Basis.Comms.Tests
{
    public class BasisOscUnchuggerTests
    {
        private const float FrameDt = 1f / 90f;
        private const float SenderDt = 1f / 60f;
        private const string Path = "/avatar/parameters/FT/v2/JawOpen";


        // ---- 2026-12-31: tracking that arrives steadily but too slowly is interpolated ----

        /// A sender with a steady rate (frames per second, one frame at a time) and a client that runs at <see cref="FrameDt"/>.
        /// Frame n of the sender carries the value n, so the ramp between two frames is easy to read.
        private sealed class SteadyRig
        {
            public readonly BasisOscUnchugger Sut = new BasisOscUnchugger();
            public readonly int Key;
            public float Now;
            public float Shown;
            public bool HasShown;
            public bool SenderRunning = true;
            public int Frames;                    // how many sender frames were made
            public float LastArrival;
            public float LastValue;
            public readonly float Rate;
            private float _nextFrame;
            public SteadyRig(float rate) { Rate = rate; Key = Sut.GetKey(Path); _nextFrame = 0.0005f; }

            public void Step(float clientDt = FrameDt)
            {
                Now += clientDt;
                int due = 0;
                while (SenderRunning && _nextFrame <= Now)
                {
                    due++;
                    Frames++;
                    LastValue = Frames;
                    _nextFrame += 1f / Rate;
                }

                Sut.BeginDrain();
                for (int i = 0; i < due; i++) Sut.Count(Key);
                bool on = Sut.Detect(Now);
                if (on)
                {
                    // the client keeps only what it could read: all frames of this drain, in order
                    for (int i = 0; i < due; i++) Sut.Push(Key, Frames - due + 1 + i);
                    if (due > 0) Sut.Commit(Now);
                }
                else if (due > 0)
                {
                    Shown = Frames;
                    HasShown = true;
                }
                if (due > 0) LastArrival = Now;

                int outputs = Sut.Advance(Now);
                for (int i = 0; i < outputs; i++)
                {
                    Shown = Sut.OutputValue(i);
                    HasShown = true;
                }
            }

            public void Run(float seconds, float clientDt = FrameDt)
            {
                float end = Now + seconds;
                while (Now < end) Step(clientDt);
            }
        }

        [Test]
        public void It_should_not_interpolate_tracking_that_arrives_fast_enough()
        {
            foreach (float rate in new[] { 90f, 100f })
            {
                var rig = new SteadyRig(rate);
                rig.Run(20f);
                Assert.That(rig.Sut.Chugging, Is.False, rate + " Hz");
                Assert.That(rig.Sut.LowRate, Is.False, rate + " Hz");
            }
        }

        [Test]
        public void It_should_not_mistake_a_slow_client_for_a_slow_sender()
        {
            // A sender at 100 Hz seen by a client at 30 fps: three frames come at once, but 100 frames arrive each second.
            var rig = new SteadyRig(100f);
            rig.Sut.ClientFramesPerSecond = 30f;
            rig.Run(20f, 1f / 30f);
            Assert.That(rig.Sut.LowRate, Is.False);
        }

        [Test]
        public void It_should_interpolate_tracking_that_arrives_at_30_per_second_after_a_few_seconds()
        {
            var rig = new SteadyRig(30f);
            rig.Run(2.0f);
            Assert.That(rig.Sut.LowRate, Is.False, "not on after 2 s: it has to last");
            rig.Run(6.0f);
            Assert.That(rig.Sut.LowRate, Is.True);
            Assert.That(rig.Sut.MeasuredFramesPerSecond, Is.InRange(28f, 32f));
        }

        [Test]
        public void It_should_make_the_intermediate_frames_between_two_slow_samples()
        {
            var rig = new SteadyRig(30f);
            rig.Run(8f);
            Assert.That(rig.Sut.LowRate, Is.True);

            // follow the shown value for 2 s: it should move at (nearly) every client frame, not only 30 times a second
            int changes = 0;
            float previous = rig.Shown;
            int steps = 0;
            while (steps < 180)
            {
                rig.Step();
                steps++;
                if (rig.Shown != previous) changes++;
                previous = rig.Shown;
            }
            Assert.That(changes, Is.GreaterThan(steps * 8 / 10), "changes at most client frames: " + changes + " of " + steps);
        }

        [Test]
        public void It_should_reach_each_slow_sample_before_the_next_one_arrives_and_never_overshoot()
        {
            var rig = new SteadyRig(30f);
            rig.Run(8f);
            for (int i = 0; i < 300; i++)
            {
                rig.Step();
                Assert.That(rig.Shown, Is.LessThanOrEqualTo(rig.LastValue + 1e-3f), "never ahead of what was received");
                // one frame lags the latest at most: the lag stays within the sender's interval plus a client frame
                Assert.That(rig.Shown, Is.GreaterThanOrEqualTo(rig.LastValue - 2.01f));
            }
            // shortly before the next sample arrives the previous one has been reached
            rig.Step();
            float before = rig.LastValue;
            while (rig.LastValue == before) rig.Step();
            Assert.That(rig.Shown, Is.LessThanOrEqualTo(rig.LastValue));
        }

        [Test]
        public void It_should_stay_within_one_sender_interval_of_the_latest_sample()
        {
            var rig = new SteadyRig(20f);   // a sample every 50 ms, the limit of the ramp
            rig.Run(8f);
            Assert.That(rig.Sut.LowRate, Is.True);
            float worst = 0f;
            for (int i = 0; i < 400; i++)
            {
                rig.Step();
                worst = Math.Max(worst, rig.LastValue - rig.Shown);
            }
            // one sender interval (1 sample = 50 ms) plus one client frame, because a sample is only seen at the next client frame
            Assert.That(worst, Is.LessThanOrEqualTo(1f + FrameDt * 20f + 0.02f), "never more than about 60 ms behind: " + worst);
        }

        [Test]
        public void It_should_cap_the_lag_when_the_sender_is_very_slow()
        {
            var rig = new SteadyRig(10f);   // a sample every 100 ms: the ramp must not take 100 ms
            rig.Run(10f);
            Assert.That(rig.Sut.LowRate, Is.True);
            float before = rig.LastValue;
            while (rig.LastValue == before) rig.Step();
            float arrived = rig.Now;
            while (rig.Shown < rig.LastValue - 1e-3f && rig.Now - arrived < 1f) rig.Step();
            Assert.That(rig.Now - arrived, Is.LessThanOrEqualTo(BasisOscUnchugger.MaxLagSeconds + FrameDt + 1e-3f));
        }

        [Test]
        public void It_should_switch_off_when_the_tracking_speeds_up_again()
        {
            // the sender slows down to 30 per second, then returns to 72
            var slow = new SteadyRig(30f);
            slow.Run(8f);
            Assert.That(slow.Sut.LowRate, Is.True);

            var fast = new SteadyRig(90f);
            fast.Now = 0f;
            // reuse the same detector: continue on its clock
            float t = slow.Now;
            float next = t;
            int frame = 0;
            bool off = false;
            for (int i = 0; i < 90 * 8 && !off; i++)
            {
                t += FrameDt;
                int due = 0;
                while (next <= t) { due++; frame++; next += 1f / 90f; }
                slow.Sut.BeginDrain();
                for (int j = 0; j < due; j++) slow.Sut.Count(slow.Key);
                bool on = slow.Sut.Detect(t);
                if (on) { for (int j = 0; j < due; j++) slow.Sut.Push(slow.Key, frame); if (due > 0) slow.Sut.Commit(t); }
                slow.Sut.Advance(t);
                off = !slow.Sut.LowRate;
            }
            Assert.That(off, Is.True, "back at 72 per second it stops");
        }

        [Test]
        public void It_should_ignore_a_pause_in_the_tracking()
        {
            // a sender at 72 per second that stops for 10 s and starts again must not look slow
            var rig = new SteadyRig(90f);
            rig.Run(6f);
            rig.SenderRunning = false;
            rig.Run(10f);
            rig.SenderRunning = true;
            rig.Run(6f);
            Assert.That(rig.Sut.LowRate, Is.False);
        }

        [Test]
        public void It_should_not_switch_on_with_no_tracking_at_all()
        {
            var rig = new SteadyRig(30f);
            rig.SenderRunning = false;
            rig.Run(30f);
            Assert.That(rig.Sut.Chugging, Is.False);
            Assert.That(rig.Sut.MeasuredFramesPerSecond, Is.EqualTo(0f));
        }

        [Test]
        public void It_should_keep_interpolating_through_a_pause_and_not_switch_off_by_itself()
        {
            var rig = new SteadyRig(30f);
            rig.Run(8f);
            Assert.That(rig.Sut.LowRate, Is.True);
            rig.SenderRunning = false;
            rig.Run(3f);
            Assert.That(rig.Sut.LowRate, Is.True, "silence says nothing about the rate");
            rig.SenderRunning = true;
            rig.Run(0.2f);
            Assert.That(rig.Sut.LowRate, Is.True, "interpolation is there from the first frame back");
        }

        // ---- 2026-12-31: the "Smooth face tracking" setting, senders told apart, Windows 11 throttling ----

        [Test]
        public void It_should_never_smooth_when_the_setting_is_never()
        {
            var rig = new SteadyRig(30f);
            rig.Sut.Mode = BasisFaceSmoothingMode.Never;
            rig.Run(10f);
            Assert.That(rig.Sut.Chugging, Is.False);
        }

        [Test]
        public void It_should_always_smooth_when_the_setting_is_always_even_at_72_per_second()
        {
            var rig = new SteadyRig(90f);
            rig.Sut.Mode = BasisFaceSmoothingMode.Always;
            rig.Run(3f);
            Assert.That(rig.Sut.Chugging, Is.True);
            Assert.That(rig.Sut.LowRate, Is.False);
        }

        [Test]
        public void It_should_follow_the_setting_that_sets_the_limit()
        {
            // 85 per second: below 90% of a 90 fps client (81)? no. Below 85? no (84 is the limit with the margin).
            var at85 = new SteadyRig(85f);
            at85.Run(8f);
            Assert.That(at85.Sut.Chugging, Is.False, "85 per second is not below 90% of 90 fps (81)");

            var at75 = new SteadyRig(75f);
            at75.Run(8f);
            Assert.That(at75.Sut.Chugging, Is.True, "75 per second is below 81");

            var at75Fixed = new SteadyRig(75f);
            at75Fixed.Sut.Mode = BasisFaceSmoothingMode.Below85;
            at75Fixed.Run(8f);
            Assert.That(at75Fixed.Sut.Chugging, Is.True, "75 per second is below 85");

            var at90 = new SteadyRig(90f);
            at90.Sut.Mode = BasisFaceSmoothingMode.Below85;
            at90.Run(8f);
            Assert.That(at90.Sut.Chugging, Is.False);

            // 90% of the frame rate follows the client: at 60 fps the limit is 54
            var slowClient = new SteadyRig(60f);
            slowClient.Sut.ClientFramesPerSecond = 60f;
            slowClient.Run(8f, 1f / 60f);
            Assert.That(slowClient.Sut.Chugging, Is.False);
        }

        [Test]
        public void It_should_react_when_the_setting_changes()
        {
            var rig = new SteadyRig(30f);
            rig.Run(8f);
            Assert.That(rig.Sut.Chugging, Is.True);
            rig.Sut.Mode = BasisFaceSmoothingMode.Never;
            rig.Step();
            Assert.That(rig.Sut.Chugging, Is.False);
            rig.Sut.Mode = BasisFaceSmoothingMode.BelowNinetyPercentOfFramerate;
            Assert.That(rig.Sut.Chugging, Is.True, "the measured rate is still known");
        }

        /// Two senders (different ids): one fast, one slow; only the slow one is smoothed.
        [Test]
        public void It_should_judge_each_sender_on_its_own()
        {
            var sut = new BasisOscUnchugger();
            int fast = sut.GetKey("/avatar/parameters/FT/v2/JawOpen");
            int slow = sut.GetKey("/avatar/parameters/FT/v2/EyeLidLeft");
            float now = 0f, nextFast = 0f, nextSlow = 0f;
            while (now < 8f)
            {
                now += FrameDt;
                sut.BeginDrain();
                if (nextFast <= now) { sut.Count(fast, 1); nextFast += 1f / 90f; }
                if (nextSlow <= now) { sut.Count(slow, 2); nextSlow += 1f / 30f; }
                sut.Detect(now);
            }
            var rates = new float[4];
            var smoothed = new bool[4];
            int n = sut.ListSenders(rates, smoothed, new bool[4]);
            Assert.That(n, Is.EqualTo(2));
            Assert.That(rates[0], Is.InRange(80f, 100f));
            Assert.That(smoothed[0], Is.False);
            Assert.That(rates[1], Is.InRange(27f, 33f));
            Assert.That(smoothed[1], Is.True);
        }

        /// Eyelids that do not change send nothing: that is not a low rate, and a sender that only talks sometimes is not "slow" for the silent time.
        [Test]
        public void It_should_not_count_the_time_in_which_nothing_changed_as_a_low_rate()
        {
            var rig = new SteadyRig(90f);
            for (int round = 0; round < 6; round++)
            {
                rig.SenderRunning = true;
                rig.Run(2f);
                rig.SenderRunning = false;
                rig.Run(2f);
            }
            Assert.That(rig.Sut.Chugging, Is.False);
            Assert.That(rig.Sut.MeasuredFramesPerSecond, Is.GreaterThan(80f));
        }

        [Test]
        public void It_should_report_a_slow_sender_of_bundles_after_a_minute()
        {
            var rig = new SteadyRigSwitch { Bundled = true };
            rig.Run(50f, 72f);
            Assert.That(rig.Sut.SlowVrcftRate, Is.EqualTo(0f), "not yet a minute");
            rig.Run(30f, 72f);
            Assert.That(rig.Sut.SlowVrcftRate, Is.InRange(65f, 80f));
            rig.Run(10f, 90f);
            Assert.That(rig.Sut.SlowVrcftRate, Is.EqualTo(0f), "gone once the rate is back");
        }

        [Test]
        public void It_should_not_report_a_sender_that_does_not_send_bundles()
        {
            var rig = new SteadyRigSwitch { Bundled = false };
            rig.Run(120f, 60f);
            Assert.That(rig.Sut.SlowVrcftRate, Is.EqualTo(0f));
        }

        [Test]
        public void It_should_not_report_when_the_client_is_too_slow_to_receive_85_per_second()
        {
            var rig = new SteadyRigSwitch { Bundled = true };
            rig.Sut.ClientFramesPerSecond = 60f;
            rig.Run(120f, 100f);
            Assert.That(rig.Sut.SlowVrcftRate, Is.EqualTo(0f));
        }

        [Test]
        public void It_should_not_start_the_minute_again_for_a_short_silence()
        {
            var rig = new SteadyRigSwitch { Bundled = true };
            rig.Run(40f, 72f);
            rig.Run(3f, 0.001f);   // 3 s without updates (eyes closed)
            rig.Run(30f, 72f);
            Assert.That(rig.Sut.SlowVrcftRate, Is.GreaterThan(0f));
        }

        /// One sender whose rate can be changed while it runs.
        private sealed class SteadyRigSwitch
        {
            public readonly BasisOscUnchugger Sut = new BasisOscUnchugger();
            private readonly int _key;
            private float _now, _next;
            public bool Bundled;
            public SteadyRigSwitch() { _key = Sut.GetKey(Path); }
            public void Run(float seconds, float rate)
            {
                float end = _now + seconds;
                while (_now < end)
                {
                    _now += FrameDt;
                    Sut.BeginDrain();
                    bool due = false;
                    if (rate < 1f) _next = _now;
                    else while (_next <= _now) { due = true; _next += 1f / rate; }
                    if (due) Sut.Count(_key, 7, Bundled);
                    Sut.Detect(_now);
                }
            }
        }

        [Test]
        public void Regression_smoothing_must_still_be_on_after_the_eyes_were_closed_for_a_minute()
        {
            var rig = new SteadyRig(30f);
            rig.Run(8f);
            rig.SenderRunning = false;
            rig.Run(60f);
            Assert.That(rig.Sut.Chugging, Is.True);
        }

        [Test]
        public void It_should_count_the_slow_minute_across_long_silences()
        {
            var rig = new SteadyRigSwitch { Bundled = true };
            rig.Run(40f, 72f);
            rig.Run(10f, 0.001f);
            rig.Run(20f, 72f);
            Assert.That(rig.Sut.SlowVrcftRate, Is.GreaterThan(0f));
        }
    }
}
