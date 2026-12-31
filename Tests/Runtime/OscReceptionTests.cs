using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using HVR.Basis.Comms.OSC;
using HVR.Basis.Comms.OSC.Lyuma;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace HVR.Basis.Comms.Tests
{
    /// What happens to OSC messages between the socket and the ones who want them.
    public class OscReceptionTests
    {
        private const int Port = 39872;
        private const string Chat = "/chatbox/input";
        private const string FaceTracking = "/avatar/parameters/FT/v2/";
        private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

        private readonly List<GameObject> _owners = new List<GameObject>();
        private readonly List<string> _warnings = new List<string>();
        private bool _applyCustomScale;

        [SetUp]
        public void SetUp()
        {
            _applyCustomScale = SMModuleCalibration.ApplyCustomScale;
            WarnedSignatures().Clear();
            BasisOscService.EnsureInitialized();
            _warnings.Clear();
            Application.logMessageReceived += OnLog;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= OnLog;
            SMModuleCalibration.ApplyCustomScale = _applyCustomScale;
            WarnedSignatures().Clear();
            foreach (var owner in _owners)
            {
                BasisOscService.UnregisterReceiver(owner.GetEntityId());
                BasisOscService.UnregisterAddressReceiver(owner.GetEntityId());
                BasisOscService.ClearSubscriptions(owner.GetEntityId());
                Object.DestroyImmediate(owner);
            }
            _owners.Clear();
            if (OSCAcquisitionServer.SceneInstance != null) Object.DestroyImmediate(OSCAcquisitionServer.SceneInstance.gameObject);
        }

        private void OnLog(string message, string stackTrace, LogType type)
        {
            _warnings.Add(message); // BasisDebug logs its warnings as LogType.Log
        }

        private static HashSet<string> WarnedSignatures() => (HashSet<string>)ChatBox.GetField("WarnedInvalidSignatures", Private).GetValue(null);
        private static Type ChatBox => typeof(BasisOscService).Assembly.GetType("HVR.Basis.Comms.BasisOscChatBoxBridge", true);

        private static SimpleOSC.OSCMessage Message(string path, params object[] arguments) => new SimpleOSC.OSCMessage { path = path, arguments = arguments };

        private static void Submit(params SimpleOSC.OSCMessage[] messages) => BasisOscService.SubmitRawMessages(messages.ToList());

        /// Sends the messages through the socket and the receiving thread, one datagram each or all in one bundle.
        private static List<SimpleOSC.OSCMessage> ThroughTheSocket(HVROsc osc, UdpClient sender, bool bundle, params SimpleOSC.OSCMessage[] messages)
        {
            var buffer = new byte[8192];
            var target = new IPEndPoint(IPAddress.Loopback, Port);
            var length = 0;
            if (bundle)
            {
                SimpleOSC.EncodeOSCBundleInto(buffer, ref length, messages.ToList(), new SimpleOSC.TimeTag { secs = 1, nsecs = 2 });
                sender.Send(buffer, length, target);
            }
            else foreach (var message in messages)
            {
                length = 0;
                SimpleOSC.EncodeOSCInto(buffer, ref length, message);
                sender.Send(buffer, length, target);
            }

            var received = new List<SimpleOSC.OSCMessage>();
            for (var wait = 0; wait < 1000 && received.Count < messages.Length; wait++)
            {
                received.AddRange(osc.DrainReceivedMessages());
                if (received.Count < messages.Length) Thread.Sleep(1);
            }
            Assert.AreEqual(messages.Length, received.Count, "messages were lost");
            return received;
        }

        private EntityId Owner()
        {
            var owner = new GameObject("OscReceptionOwner");
            _owners.Add(owner);
            return owner.GetEntityId();
        }

        private static string Text(OscMessage message) => $"{message.Path}({string.Join(", ", message.Arguments.Select(Text))})";
        private static string Text(OscData data) => data.Kind switch
        {
            OscDataKind.Float32 => data.FloatValue.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "f",
            OscDataKind.Boolean => data.BoolValue ? "true" : "false",
            OscDataKind.String => $"'{data.StringValue}'",
            _ => data.Kind.ToString(),
        };

        // ---------- chat box ----------

        [Test]
        public void ChatBox_ReceivesItsMessages_AndOnlyThem()
        {
            Submit(Message("/chatbox/inputs", 1), Message("/chatbox", 1), Message("/avatar/parameters/a", 1), Message("/chatbox/input/", 1));
            Assert.IsEmpty(WarnedSignatures());

            // An unsupported message shows that it arrived, without needing to be on a server.
            Submit(Message("/avatar/parameters/a", 1f), Message(Chat, 1f), Message(Chat, 1f), Message(Chat, 1f, 2f));
            CollectionAssert.AreEquivalent(new[] { "(Float32)", "(Float32, Float32)" }, WarnedSignatures());
            Assert.AreEqual(2, _warnings.Count(w => w.Contains("Unsupported OSC ChatBox signature")), "one warning for each kind");
        }

        [Test]
        public void ChatBox_ReceivesMessages_WhateverElseIsSubscribed([Values(false, true)] bool address, [Values(false, true)] bool messages)
        {
            var owner = Owner();
            var received = new List<string>();
            if (address) BasisOscService.RegisterAddressReceiver(owner, (_, _) => { });
            if (messages) BasisOscService.RegisterReceiver(owner, m => received.Add(Text(m)));
            BasisOscService.UpdateSubscriptions(owner, true, null, null);
            Submit(Message(Chat, 1f, 2f));
            CollectionAssert.AreEquivalent(new[] { "(Float32, Float32)" }, WarnedSignatures());
            CollectionAssert.AreEqual(messages ? new[] { Chat + "(1f, 2f)" } : new string[0], received);
        }

        private static readonly object[] ChatInputs =
        {
            new object[] { new object[] { "hi" }, true, "hi", true, false },
            new object[] { new object[] { "hi", false }, true, "hi", false, false },
            new object[] { new object[] { "hi", true, true }, true, "hi", true, true },
            new object[] { new object[] { false, "hi", true }, true, "hi", false, true },
            new object[] { new object[] { true, true, "hi" }, true, "hi", true, true },
            new object[] { new object[] { "hi", 1 }, false, null, false, false },
            new object[] { new object[] { "hi", true, true, true }, false, null, false, false },
            new object[] { new object[] { true, true, true }, false, null, false, false },
            new object[] { new object[] { false, "a", "b" }, false, null, false, false },
            new object[] { new object[0], false, null, false, false },
        };

        [TestCaseSource(nameof(ChatInputs))]
        public void ChatBox_ReadsWhatWasSent(object[] sent, bool valid, string text, bool sendNow, bool sound)
        {
            OscMessage received = null;
            void Listen(OscMessage message) => received = message;
            BasisOscService.MessageReceived += Listen;
            var osc = new HVROsc(Port);
            using var sender = new UdpClient();
            try
            {
                osc.Start();
                // To another path: sending the text would need a server.
                BasisOscService.SubmitRawMessages(ThroughTheSocket(osc, sender, false, Message("/test/chat", sent)));
            }
            finally
            {
                BasisOscService.MessageReceived -= Listen;
                osc.Finish();
            }

            var parameters = new object[] { received.Arguments, null, null, null };
            Assert.AreEqual(valid, ChatBox.GetMethod("TryParseChatInput", Private).Invoke(null, parameters));
            if (valid) CollectionAssert.AreEqual(new object[] { text, sendNow, sound }, parameters.Skip(1));
        }

        // ---------- avatar scaling ----------

        private int ScalingRequests() => _warnings.Count(w => w.Contains("OSC avatar eye height"));

        [Test]
        public void AvatarScaling_ReceivesTheEyeHeight_AndOnlyIt()
        {
            // While custom scales are not allowed, each request is refused with a warning: it shows that it arrived.
            SMModuleCalibration.ApplyCustomScale = false;
            Submit(Message(BasisOscAvatarScaling.EyeHeightMinAddress, 2f), Message(BasisOscAvatarScaling.EyeHeightMaxAddress, 2f),
                Message(BasisOscAvatarScaling.EyeHeightScalingAllowedAddress, true), Message("/avatar/parameters/eyeheight", 2f), Message("/avatar", 2f));
            Assert.AreEqual(0, ScalingRequests());

            Submit(Message(BasisOscAvatarScaling.EyeHeightAddress, 2f));
            Assert.AreEqual(1, ScalingRequests());
            Submit(Message(BasisOscAvatarScaling.EyeHeightAddress, 2f), Message(BasisOscAvatarScaling.EyeHeightAddress, 3f));
            Assert.AreEqual(3, ScalingRequests());

            Submit(Message(BasisOscAvatarScaling.EyeHeightAddress, 2), Message(BasisOscAvatarScaling.EyeHeightAddress), Message(BasisOscAvatarScaling.EyeHeightAddress, "2"));
            Assert.AreEqual(3, ScalingRequests(), "only numbers with decimals are heights");
        }

        [Test]
        public void AvatarScaling_ReadsTheHeight([Values(float.NaN, float.PositiveInfinity, 0f, -1f)] float height)
        {
            SMModuleCalibration.ApplyCustomScale = true;
            Submit(Message(BasisOscAvatarScaling.EyeHeightAddress, height));
            Assert.AreEqual(1, _warnings.Count(w => w.Contains($"Ignoring invalid OSC avatar eye height {height}.")), string.Join("\n", _warnings));
        }

        [Test]
        public void AvatarScalingAndChatBox_StartedAgain_ReceiveEachMessageOnce()
        {
            SMModuleCalibration.ApplyCustomScale = false;
            typeof(BasisOscAvatarScaling).GetField("_initialized", Private).SetValue(null, false);
            BasisOscAvatarScaling.EnsureInitialized();
            BasisOscAvatarScaling.EnsureInitialized();
            _warnings.Clear();
            Submit(Message(BasisOscAvatarScaling.EyeHeightAddress, 2f));
            Assert.AreEqual(1, ScalingRequests());
        }

        // ---------- what is removed before the messages are delivered ----------

        private OSCAcquisitionServer Server()
        {
            // Inactive, so that it does not open its socket.
            var go = new GameObject("OscReceptionServer");
            _owners.Add(go);
            go.SetActive(false);
            return go.AddComponent<OSCAcquisitionServer>();
        }

        private static List<SimpleOSC.OSCMessage> Run(OSCAcquisitionServer server, string method, params SimpleOSC.OSCMessage[] messages)
        {
            var list = messages.ToList();
            typeof(OSCAcquisitionServer).GetMethod(method, Private).Invoke(server, new object[] { list });
            return list;
        }

        private static string[] Paths(IEnumerable<SimpleOSC.OSCMessage> messages) => messages.Select(m => m.path).ToArray();

        private static SimpleOSC.OSCMessage[] EyeLidsAndOthers() => new[]
        {
            Message("/a", 1f), Message(FaceTracking + "EyeLidLeft", 0.8f), Message(FaceTracking + "EyeLid", 0.8f), Message(FaceTracking + "JawOpen", 0.5f), Message(Chat, "text"),
            Message(FaceTracking + "EyeLidRight", 0.8f), Message(FaceTracking + "EyeLidRights", 0.8f), Message("/avatar/parameters/EyeLidLeft", 0.8f), Message("/b", 1, "x"),
        };

        private static void SetValid(OSCAcquisitionServer server, bool valid)
        {
            var lids = typeof(OSCAcquisitionServer).GetField("_eyeLids", Private).GetValue(server);
            typeof(BasisEyeLidPlausibility).GetProperty("Valid").SetValue(lids, valid);
            typeof(BasisEyeLidPlausibility).GetField("_closedShare", Private).SetValue(lids, valid ? 0f : 1f);
        }

        [Test]
        public void EyeLids_AreRemoved_UnlessTheyAreReal([Values(false, true)] bool real, [Values(false, true)] bool socket, [Values(false, true)] bool bundle)
        {
            var server = Server();
            SetValid(server, real);
            var messages = EyeLidsAndOthers();
            if (socket) messages = OverUdp(bundle, messages);
            var expected = Paths(messages).Where(p => real || !new[] { "EyeLid", "EyeLidLeft", "EyeLidRight" }.Contains(p.Replace(FaceTracking, ""))).ToArray();
            Assert.AreEqual(real ? 9 : 6, expected.Length);

            CollectionAssert.AreEqual(expected, Paths(Run(server, "FilterUnsupportedEyeLids", messages)));
            Assert.AreEqual(real, OSCAcquisitionServer.OscEyeLidsValid);
        }

        [TestCase("EyeLidLeft", 0.7f, 0f)]
        [TestCase("EyeLidRight", 0f, 0.7f)]
        [TestCase("EyeLid", 0.7f, 0.7f)]
        [TestCase("JawOpen", 0f, 0f)]
        public void EyeLidValues_GoToTheRightEye(string parameter, float left, float right)
        {
            var server = Server();
            Run(server, "FilterUnsupportedEyeLids", Message(FaceTracking + parameter, 0.7f));
            var lids = typeof(OSCAcquisitionServer).GetField("_eyeLids", Private).GetValue(server);
            float Get(string field) => (float)typeof(BasisEyeLidPlausibility).GetField(field, Private).GetValue(lids);
            Assert.AreEqual(left, Get("_lidLeft"));
            Assert.AreEqual(right, Get("_lidRight"));
            Assert.AreEqual(parameter == "JawOpen", float.IsInfinity(Get("_lastLidSampleTime")));
        }

        [Test]
        public void EyeLidWithoutANumber_AndOtherMessages_AreNotSamples()
        {
            var server = Server();
            var lids = typeof(OSCAcquisitionServer).GetField("_eyeLids", Private).GetValue(server);
            float Get(string field) => (float)typeof(BasisEyeLidPlausibility).GetField(field, Private).GetValue(lids);
            Run(server, "FilterUnsupportedEyeLids", Message("/avatar/parameters/x", 1f), Message(Chat, "text"));
            Run(server, "FilterUnsupportedEyeLids", Message(FaceTracking + "EyeLid", true), Message(FaceTracking + "EyeLid"));
            Assert.IsTrue(float.IsInfinity(Get("_lastLidSampleTime")));
        }

        [Test]
        public void NativeFaceData_ReplacesTheFaceTrackingParameters([Values(false, true)] bool socket)
        {
            var server = Server();
            SimpleOSC.OSCMessage[] Send(params SimpleOSC.OSCMessage[] m) => socket ? OverUdp(false, m) : m;

            CollectionAssert.AreEqual(Paths(EyeLidsAndOthers()), Paths(Run(server, "ExpandNativeFaceData", Send(EyeLidsAndOthers()))), "nothing changes without it");

            var blob = Enumerable.Repeat((byte)128, 102).ToArray();
            var with = Run(server, "ExpandNativeFaceData", Send(EyeLidsAndOthers().Append(Message(BasisVrcftNativeFaceDecoder.Address, blob)).ToArray()));
            var kept = new[] { "/a", Chat, "/avatar/parameters/EyeLidLeft", "/b", BasisVrcftNativeFaceDecoder.Address };
            CollectionAssert.AreEqual(kept, Paths(with).Take(kept.Length));
            var decoded = with.Skip(kept.Length).ToList();
            Assert.Greater(decoded.Count, 10);
            Assert.IsTrue(decoded.All(m => m.path.StartsWith(FaceTracking, StringComparison.Ordinal) && m.arguments.Length == 1 && m.arguments[0] is float));
            Assert.AreEqual(1, decoded.Count(m => m.path == FaceTracking + "JawOpen"));

            CollectionAssert.AreEqual(kept.Take(4), Paths(Run(server, "ExpandNativeFaceData", Send(EyeLidsAndOthers()))), "right after it, the parameters are still ignored");
        }

        private static SimpleOSC.OSCMessage[] OverUdp(bool bundle, params SimpleOSC.OSCMessage[] messages)
        {
            var osc = new HVROsc(Port);
            using var sender = new UdpClient();
            try
            {
                osc.Start();
                return ThroughTheSocket(osc, sender, bundle, messages).ToArray();
            }
            finally
            {
                osc.Finish();
            }
        }

        // ---------- delivery ----------

        [Test]
        public void MessagesOfTheSocket_GoToTheirSubscribers_WhenTheSubscriptionsChange([Values(false, true)] bool bundle)
        {
            var log = new List<string>();
            var (exact, prefix, values, all) = (Owner(), Owner(), Owner(), Owner());
            BasisOscService.RegisterReceiver(exact, m => log.Add("exact " + Text(m)));
            BasisOscService.RegisterReceiver(prefix, m => log.Add("prefix " + Text(m)));
            BasisOscService.RegisterAddressReceiver(values, (id, value) => log.Add($"value {HVRAddress.ResolveKnownAddressFromId(id)} {value:R}"));
            BasisOscService.UpdateSubscriptions(exact, new[] { "/avatar/parameters/a", "/i" }, null);
            BasisOscService.UpdateSubscriptions(prefix, null, new[] { "/avatar/parameters/" });
            BasisOscService.UpdateSubscriptions(values, null, new[] { "/" });

            var osc = new HVROsc(Port);
            using var sender = new UdpClient();
            string[] Send()
            {
                log.Clear();
                // The same paths every time: what is remembered about them must follow the subscriptions.
                BasisOscService.SubmitRawMessages(ThroughTheSocket(osc, sender, bundle, Message("/avatar/parameters/a", 0.5f), Message("/avatar/parameters/b", true), Message("/i", 3),
                    Message("/s", "text"), Message("/avatar/parameters/two", 0.25f, 0.75f), Message("/none"), Message("/f", 1.5f)));
                return log.ToArray();
            }

            try
            {
                osc.Start();
                var expected = new[]
                {
                    "value a 0.5", "value two 0.25", "value /f 1.5", "exact /avatar/parameters/a(0.5f)", "prefix /avatar/parameters/a(0.5f)",
                    "prefix /avatar/parameters/b(true)", "exact /i(Int32)", "prefix /avatar/parameters/two(0.25f, 0.75f)",
                };
                CollectionAssert.AreEqual(expected, Send());
                CollectionAssert.AreEqual(expected, Send());

                BasisOscService.UpdateSubscriptions(exact, new[] { "/s" }, null);
                BasisOscService.ClearSubscriptions(values);
                CollectionAssert.AreEqual(new[] { "prefix /avatar/parameters/a(0.5f)", "prefix /avatar/parameters/b(true)", "exact /s('text')", "prefix /avatar/parameters/two(0.25f, 0.75f)" }, Send());

                BasisOscService.UnregisterReceiver(prefix);
                BasisOscService.RegisterReceiver(all, m => log.Add("all " + m.Path));
                BasisOscService.UpdateSubscriptions(all, true, null, null);
                CollectionAssert.AreEquivalent(new[] { "exact /s('text')", "all /avatar/parameters/a", "all /avatar/parameters/b", "all /i", "all /s", "all /avatar/parameters/two", "all /none", "all /f" }, Send());

                BasisOscService.UnregisterReceiver(all);
                BasisOscService.UnregisterReceiver(exact);
                CollectionAssert.IsEmpty(Send());
            }
            finally
            {
                osc.Finish();
            }
        }

        [Test]
        public void SubscribingFromAHandler_CountsFromTheNextMessages()
        {
            var (first, second) = (Owner(), Owner());
            var log = new List<string>();
            BasisOscService.RegisterReceiver(first, m =>
            {
                log.Add("first");
                BasisOscService.RegisterReceiver(second, _ => log.Add("second"));
                BasisOscService.UpdateSubscriptions(second, new[] { "/a" }, null);
                BasisOscService.UnregisterReceiver(first);
            });
            BasisOscService.UpdateSubscriptions(first, new[] { "/a" }, null);
            Submit(Message("/a", 1f), Message("/a", 2f));
            CollectionAssert.AreEqual(new[] { "first", "first" }, log);
            log.Clear();
            Submit(Message("/a", 3f));
            CollectionAssert.AreEqual(new[] { "second" }, log);
        }
    }
}
