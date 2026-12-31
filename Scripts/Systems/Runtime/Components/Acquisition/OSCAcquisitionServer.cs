using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using Basis.BasisUI;
using HVR.Basis.Comms.OSC;
using HVR.Basis.Comms.OSC.Lyuma;
using HVR.Osushi;
using Newtonsoft.Json;
using UnityEngine;

namespace HVR.Basis.Comms
{
    [AutoStaticsCleanup]
    [AddComponentMenu("HVR.Basis/Comms/Internal/OSC Acquisition Server")]
    public partial class OSCAcquisitionServer : MonoBehaviour
    {
        public static OSCAcquisitionServer SceneInstance => HVRCommsUtil.GetOrCreateSceneInstance(ref _sceneInstance);
        private static OSCAcquisitionServer _sceneInstance;

        private HVROsc _client;
        private OsushiQuery _osushi;
        private const int OurFakeServerPort = 9000;
        private const int ExternalProgramReceiverPort = 9001;
        // Access levels for OSC query nodes. These are arbitrary values that the server uses to indicate the meaning of nodes to clients.
        private const int SubscriptionAccess = 2;
        private const int PublishAccess = 3;
        private const int MaxLoopbackDepth = 8;
        private static int _loopbackDepth;
        private static bool _loopbackLimitWarned;

        private const float BindRetrySeconds = 5f;
        private const float RediscoverSeconds = 10f;

        public static bool NativeFaceData = true;

        private bool _settingSubscribed;
        private bool _running;
        private string _lastWakeUp;
        private float _retryAt;
        private bool _bindFailureLogged;
        private float _nextRediscoverAt;
        private int _lastVrcftOscPort;
        private BasisVrcftNativeFaceDecoder _nativeFace;
        private float _lastNativeFaceTime = float.NegativeInfinity;
        private readonly BasisEyeLidPlausibility _eyeLids = new BasisEyeLidPlausibility();
        public static bool OscEyeLidsValid;
        /// Eye tracking was reset: the lids have to prove again that they come from a real eye tracker.
        internal static void ForgetEyeLids()
        {
            if (_sceneInstance != null) _sceneInstance._eyeLids.Reset();
            OscEyeLidsValid = false;
        }
        private readonly BasisTrackingGate<SimpleOSC.OSCMessage> _gate = new BasisTrackingGate<SimpleOSC.OSCMessage>();
        /// What was tracked was thrown away: nothing is received until the values change again, see BasisTrackingGate.
        /// The next native face data gives all its values once more, also those that will not change: the gate keeps them until then.
        internal static void ForgetTracking(bool eyes)
        {
            if (_sceneInstance == null) return;
            _sceneInstance._gate.Reset(eyes);
            _sceneInstance._nativeFace?.Reset();
        }
        private readonly BasisOscUnchugger _unchug = new BasisOscUnchugger();
        private readonly List<SimpleOSC.OSCMessage> _unchugKept = new List<SimpleOSC.OSCMessage>();
        private readonly Dictionary<int, SimpleOSC.OSCMessage> _unchugTemplates = new Dictionary<int, SimpleOSC.OSCMessage>();
        private readonly List<byte[]> _blobBuffer = new List<byte[]>();
        private readonly BasisStuckFaceDetector _stuckFace = new BasisStuckFaceDetector();
        private bool _wasStuck;
        private float _nextStuckNotice;
        /// It may get stuck again and again: do not repeat it all the time.
        private const float StuckNoticeSeconds = 300f;
        /// True while the OSC sender (VRCFaceTracking) delivers its frames in bursts, and they are being smoothed. See BasisOscUnchugger.
        public static bool OscChugging;
        /// Set to false to receive the frames as they come.
        public static bool UnchugEnabled = true;
        private bool _monitorArrival;
        private readonly BasisOscArrivalStats _arrival = new BasisOscArrivalStats();
        /// Put a file with this name next to the client to log, every few seconds, how the face tracking arrives (and each time chugging starts or stops).
        private const string MonitorFlagFile = "hvr-osc-monitor.enable";
        /// What is arriving, for the settings page: the first SenderCount are the senders heard lately.
        internal static readonly BasisFaceSenderStatus[] Senders = MakeSenders();
        public static int SenderCount;
        private int _smoothedGroups;
        private static BasisFaceSenderStatus[] MakeSenders()
        {
            var senders = new BasisFaceSenderStatus[8];
            for (int i = 0; i < senders.Length; i++) senders[i] = new BasisFaceSenderStatus();
            return senders;
        }
        /// Above 0 (updates per second) from the first time VRCFaceTracking seemed throttled by Windows 11, until Basis is closed: see BasisOscUnchugger.SlowVrcftRate.
        public static float SlowRateWarning;
        /// With it: how often the data changed per second, 0 when not known.
        public static float SlowRateWarningChanges;
        /// Raised on the main thread when the above changed.
        public static event Action OnSmoothingStatusChanged;
        private float _nextStatusAt;
        private float _fps;
        private string _lastStatusKey = "";
        private readonly List<int> _blobSources = new List<int>();
        private readonly List<System.Net.IPEndPoint> _blobSenders = new List<System.Net.IPEndPoint>();
        [NoAutoStaticsCleanup] private static readonly Predicate<SimpleOSC.OSCMessage> IsEyeLidParameter = m => InfoOf(m).IsEyeLid;
        private const float NativeFacePrioritySeconds = 1f;
        [NoAutoStaticsCleanup] private static readonly Predicate<SimpleOSC.OSCMessage> IsFaceTrackingParameter =
            m => InfoOf(m).IsFaceTracking;
        /// The messages that were received all come with it.
        private static OscPathInfo InfoOf(in SimpleOSC.OSCMessage message) => message.PathInfo ?? new OscPathInfo(message.path ?? string.Empty);
        private readonly object _queryLock = new object();
        private OsushiNode _oscQueryRoot;
        private readonly Dictionary<EntityId, SubscriptionSnapshot> _subscriptionSnapshots = new Dictionary<EntityId, SubscriptionSnapshot>();
        private readonly Dictionary<string, int> _exactSubscriptionCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _prefixSubscriptionCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        /// By owner: two avatars have addresses at the same time while one replaces the other.
        private readonly Dictionary<EntityId, Dictionary<string, OsushiInput>> _avatarAddresses = new Dictionary<EntityId, Dictionary<string, OsushiInput>>();
        /// The nodes which are only there for the addresses of the avatar, by path.
        private readonly Dictionary<string, OsushiNode> _avatarNodes = new Dictionary<string, OsushiNode>(StringComparer.Ordinal);

        public static void Simulate()
        {
            if (_sceneInstance == null)
            {
                return;
            }

            _sceneInstance.SimulateInstance();
        }

        private sealed class SubscriptionSnapshot
        {
            public readonly HashSet<string> ExactAddresses = new HashSet<string>(StringComparer.Ordinal);
            public readonly HashSet<string> PrefixAddresses = new HashSet<string>(StringComparer.Ordinal);
        }

        private void OnEnable()
        {
            if (!_settingSubscribed)
            {
                BasisSettingsDefaults.EnableOSC.OnChanged += OnEnableOSCChanged;
                _settingSubscribed = true;
            }

            if (!BasisSettingsDefaults.EnableOSC.RawValue)
            {
                return;
            }

            StartClient();
        }

        private void StartClient()
        {
            if (_running) return;

            try
            {
                _client = new HVROsc(OurFakeServerPort);
                _client.Start();
                _client.SetReceiverOscPort(ExternalProgramReceiverPort);

                lock (_queryLock)
                {
                    EnsureOscQueryRoot();
                    _osushi = new OsushiQuery(GetOscQueryResponse, OurFakeServerPort);
                }

                _osushi.Start();
                _running = true;
                _retryAt = 0f;
                _lastVrcftOscPort = 0;
                _monitorArrival = System.IO.File.Exists(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath) ?? ".", MonitorFlagFile));
                _nextRediscoverAt = Time.unscaledTime + RediscoverSeconds;
                _nativeFace?.Reset();
                _bindFailureLogged = false;

                if (_lastWakeUp != null)
                {
                    SendWakeUpMessage(_lastWakeUp);
                }
            }
            catch (Exception e)
            {
                if (!_bindFailureLogged)
                {
                    _bindFailureLogged = true;
                    BasisDebug.LogWarning($"Failed to start OSC on UDP port {OurFakeServerPort} ({e.Message}). Face and eye tracking over OSC stay off until the port is free; retrying every {BindRetrySeconds:0} s.", BasisDebug.LogTag.LocalNetwork);
                }
                StopClient();
                _retryAt = Time.unscaledTime + BindRetrySeconds;
            }
        }

        private void OnEnableOSCChanged(bool value)
        {
            if (!isActiveAndEnabled) return;

            if (value)
            {
                StartClient();
            }
            else
            {
                _retryAt = 0f;
                StopClient();
            }
        }

        private void SimulateInstance()
        {
            if (_client == null)
            {
                if (_retryAt > 0f && Time.unscaledTime >= _retryAt && isActiveAndEnabled && BasisSettingsDefaults.EnableOSC.RawValue)
                {
                    StartClient();
                }
                return;
            }

            TrackVrcftEndpoint();

            // Hybrid design: background thread receives/decodes UDP, main thread routes callbacks.
            var messages = _client.DrainReceivedMessages();
            ExpandNativeFaceData(messages);
            FilterUnsupportedEyeLids(messages);
            FilterFrozenTracking(messages);
            Unchug(messages);
            BasisOscService.SubmitRawMessages(messages);
        }

        private void TrackVrcftEndpoint()
        {
            if (_osushi == null) return;

            if (Time.unscaledTime >= _nextRediscoverAt)
            {
                _nextRediscoverAt = Time.unscaledTime + RediscoverSeconds;
                _osushi.Rediscover();
            }

            int port = _osushi.VrcftOscPort;
            if (port == _lastVrcftOscPort) return;
            _lastVrcftOscPort = port;
            if (port != 0 && _lastWakeUp != null)
            {
                SendWakeUpMessage(_lastWakeUp);
            }
        }

        /// Eye and face tracking that only repeats itself does not reach the avatar.
        private void FilterFrozenTracking(List<SimpleOSC.OSCMessage> messages)
        {
            if (_gate.IsOpen(true) && _gate.IsOpen(false)) return;

            int count = messages.Count, kept = 0;
            bool eyesOpened = false, faceOpened = false;
            for (int i = 0; i < count; i++)
            {
                SimpleOSC.OSCMessage message = messages[i];
                OscPathInfo info = InfoOf(message);
                if (info.IsFaceTracking && message.TryGetFirstFloat(out float value))
                {
                    bool eyes = BasisTrackingLatch.IsEyeAddress(message.path);
                    if (!_gate.IsOpen(eyes))
                    {
                        if (_gate.Receive(eyes, message.path, value, message))
                        {
                            if (eyes) eyesOpened = true;
                            else faceOpened = true;
                        }
                        continue;
                    }
                }
                messages[kept++] = message;
            }
            // First what was kept back, then what came after it.
            if (eyesOpened || faceOpened)
            {
                _gateReleased.Clear();
                if (eyesOpened) _gate.Release(true, _gateReleased);
                if (faceOpened) _gate.Release(false, _gateReleased);
                messages.RemoveRange(kept, count - kept);
                messages.InsertRange(0, _gateReleased);
                return;
            }
            messages.RemoveRange(kept, count - kept);
        }
        private readonly List<SimpleOSC.OSCMessage> _gateReleased = new List<SimpleOSC.OSCMessage>();

        private void FilterUnsupportedEyeLids(List<SimpleOSC.OSCMessage> messages)
        {
            bool hasLid = false;
            float now = Time.unscaledTime;
            int count = messages.Count;
            for (int i = 0; i < count; i++)
            {
                SimpleOSC.OSCMessage message = messages[i];
                OscPathInfo info = InfoOf(message);
                if (!info.IsFaceTracking || !info.IsEyeLid) continue;
                hasLid = true;
                if (message.TryGetFirstFloat(out float lid))
                {
                    _eyeLids.LidSample(now, info.IsLeftEyeLid, info.IsRightEyeLid, lid);
                }
            }

            OscEyeLidsValid = _eyeLids.Tick(now, Time.unscaledDeltaTime);

            if (hasLid && !OscEyeLidsValid)
            {
                messages.RemoveAll(IsEyeLidParameter);
            }
        }

        /// Face tracking that a sender delivers too slowly (setting "Smooth face tracking") gets the frames between made here, see BasisOscUnchugger.
        private void Unchug(List<SimpleOSC.OSCMessage> messages)
        {
            var unchug = _unchug;
            _fps = _fps <= 0f ? 90f : Mathf.Lerp(_fps, 1f / Mathf.Max(Time.unscaledDeltaTime, 0.0005f), 0.02f);
            unchug.ClientFramesPerSecond = _fps;
            unchug.Mode = UnchugEnabled ? BasisFaceSmoothingSettings.Current : BasisFaceSmoothingMode.Never;
            float now = Time.unscaledTime;
            int count = messages.Count;

            unchug.BeginDrain();
            for (int i = 0; i < _blobSources.Count; i++) unchug.CountBlob(_blobSources[i], _blobBuffer[i]);
            _blobSources.Clear();
            for (int i = 0; i < count; i++)
            {
                if (TryGetUnchugKey(messages[i], out int key, out float value)) unchug.Count(key, value, BasisOscUnchugger.SourceIdOf(messages[i].sender));
            }
            OscChugging = unchug.Detect(now);
            if (unchug.LowGroups != _smoothedGroups)
            {
                _smoothedGroups = unchug.LowGroups;
                string names = string.Empty;
                for (int g = 0; g < BasisFaceGroups.Count; g++)
                {
                    if ((_smoothedGroups & (1 << g)) != 0) names += (names.Length > 0 ? ", " : "") + BasisFaceGroups.LabelOf(g);
                }
                BasisDebug.Log($"{DateTime.Now:HH:mm:ss.fff} OSC face tracking, too slow and smoothed: {(names.Length > 0 ? names : "nothing")} ({unchug.MeasuredFramesPerSecond:0} updates per second, setting {BasisFaceSmoothingModes.ToKey(unchug.Mode)}).", BasisDebug.LogTag.LocalNetwork);
            }
            if (_monitorArrival)
            {
                if (unchug.LastDrainFrames > 0) _arrival.Add(now, unchug.LastDrainFrames);
                if (_arrival.TryFlush(now, out string arrivalLine))
                {
                    BasisDebug.Log($"{DateTime.Now:HH:mm:ss.fff} OSC face tracking arrival: {arrivalLine}; smoothing {(OscChugging ? "on" : "off")}", BasisDebug.LogTag.LocalNetwork);
                }
            }
            PublishStatus(now);

            if (OscChugging)
            {
                _unchugKept.Clear();
                for (int i = 0; i < count; i++)
                {
                    SimpleOSC.OSCMessage message = messages[i];
                    if (TryGetUnchugKey(message, out int key, out float value))
                    {
                        unchug.Push(key, value);
                        _unchugTemplates[key] = message;
                    }
                    else
                    {
                        _unchugKept.Add(message);
                    }
                }
                messages.Clear();
                messages.AddRange(_unchugKept);
                unchug.Commit(now);
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    if (TryGetUnchugKey(messages[i], out int key, out float value)) unchug.Pass(key, value, now);
                }
            }

            int output = unchug.Advance(now);
            for (int i = 0; i < output; i++)
            {
                if (!_unchugTemplates.TryGetValue(unchug.OutputKey(i), out SimpleOSC.OSCMessage template)) continue;
                template.SetSingleFloat(unchug.OutputValue(i));
                messages.Add(template);
            }
        }

        /// Twice a second: tells the settings page what is arriving, when that changed.
        private void PublishStatus(float now)
        {
            if (now < _nextStatusAt) return;
            _nextStatusAt = now + 0.5f;
            SenderCount = _unchug.ListSenders(Senders);
            // Once shown, the warning stays: it is not taken back.
            if (SlowRateWarning <= 0f && BasisFaceSmoothingSettings.IsWindows11OrNewer)
            {
                SlowRateWarning = _unchug.SlowVrcftRate;
                if (SlowRateWarning > 0f)
                {
                    SlowRateWarningChanges = _unchug.SlowVrcftChanges;
                    BasisThrottledFaceNotice.Notify(SlowRateWarning, SlowRateWarningChanges);
                }
            }
            var key = new System.Text.StringBuilder();
            for (int i = 0; i < SenderCount; i++)
            {
                BasisFaceSenderStatus sender = Senders[i];
                key.Append((int)sender.UpdatesPerSecond).Append(sender.Quiet ? 'q' : 'a');
                for (int g = 0; g < BasisFaceGroups.Count; g++) key.Append((int)sender.ChangesPerSecond[g]).Append(sender.Smoothed[g] ? 's' : 'n');
                key.Append(',');
            }
            key.Append((int)SlowRateWarning);
            string text = key.ToString();
            if (text == _lastStatusKey) return;
            _lastStatusKey = text;
            OnSmoothingStatusChanged?.Invoke();
        }

        private bool TryGetUnchugKey(in SimpleOSC.OSCMessage message, out int key, out float value)
        {
            key = 0;
            value = 0f;
            if (message.path == null || !InfoOf(message).IsFaceTracking || !message.TryGetFirstFloat(out value)) return false;
            key = _unchug.GetKey(message.path);
            return true;
        }

        private void ExpandNativeFaceData(List<SimpleOSC.OSCMessage> messages)
        {
            int count = messages.Count;
            byte[] latest = null;
            int blobs = 0;
            _blobBuffer.Clear();
            _blobSenders.Clear();
            for (int i = 0; i < count; i++)
            {
                if (BasisVrcftNativeFaceDecoder.TryGetBlob(messages[i], out byte[] blob))
                {
                    latest = blob;
                    blobs++;
                    _blobBuffer.Add(blob);
                    _blobSources.Add(BasisOscUnchugger.SourceIdOf(messages[i].sender));
                    _blobSenders.Add(messages[i].sender);
                }
            }

            if (latest == null)
            {
                if (Time.unscaledTime - _lastNativeFaceTime < NativeFacePrioritySeconds)
                {
                    messages.RemoveAll(IsFaceTrackingParameter);
                }
                return;
            }

            _lastNativeFaceTime = Time.unscaledTime;
            for (int i = 0; i < _blobBuffer.Count; i++) _stuckFace.Receive(_blobBuffer[i], Time.unscaledTime);
            if (_stuckFace.IsStuck != _wasStuck)
            {
                _wasStuck = _stuckFace.IsStuck;
                if (_wasStuck && Time.unscaledTime >= _nextStuckNotice)
                {
                    _nextStuckNotice = Time.unscaledTime + StuckNoticeSeconds;
                    BasisStuckFaceNotice.Show();
                }
            }
            messages.RemoveAll(IsFaceTrackingParameter);
            _nativeFace ??= new BasisVrcftNativeFaceDecoder(OsushiUtil.FaceTrackingParameterNames);
            if (blobs > 1 && OscChugging)
            {
                // The source is chugging: keep every frame of the burst so that it can be replayed (the smoother decides what is shown).
                for (int i = Math.Max(0, blobs - BasisOscUnchugger.MaxSamplesPerAddress); i < blobs; i++)
                {
                    DecodeBlob(_blobBuffer[i], _blobSenders[i], messages);
                }
            }
            else
            {
                DecodeBlob(latest, _blobSenders[blobs - 1], messages);
            }
        }

        /// The values made from a blob are sent by whoever sent the blob.
        private void DecodeBlob(byte[] blob, System.Net.IPEndPoint sender, List<SimpleOSC.OSCMessage> messages)
        {
            int before = messages.Count;
            _nativeFace.Decode(blob, messages);
            for (int j = before; j < messages.Count; j++)
            {
                SimpleOSC.OSCMessage m = messages[j];
                m.sender = sender;
                messages[j] = m;
            }
        }

        private void OnDisable()
        {
            _retryAt = 0f;
            StopClient();
        }

        private void OnDestroy()
        {
            if (_settingSubscribed)
            {
                BasisSettingsDefaults.EnableOSC.OnChanged -= OnEnableOSCChanged;
                _settingSubscribed = false;
            }
        }

        private void StopClient()
        {
            _running = false;

            if (_client != null)
            {
                try
                {
                    _client.Finish();
                }
                catch (Exception e)
                {
                    BasisDebug.LogWarning($"Failed to close client ({e.Message})", BasisDebug.LogTag.LocalNetwork);
                }
                _client = null;
            }

            if (_osushi != null)
            {
                try
                {
                    _osushi.Stop();
                }
                catch (Exception e)
                {
                    BasisDebug.LogWarning($"Failed to close osushi service ({e.Message})", BasisDebug.LogTag.LocalNetwork);
                }
                _osushi = null;
            }
        }

        public void SendWakeUpMessage(string wakeUp)
        {
            _lastWakeUp = wakeUp;
            _nativeFace?.Reset(); // A new avatar has not seen any value yet.

            if (_client == null) return;

            try
            {
                _client.SendOsc("/avatar/change", wakeUp);
                int vrcftPort = _osushi != null ? _osushi.VrcftOscPort : 0;
                if (vrcftPort != 0 && vrcftPort != ExternalProgramReceiverPort)
                {
                    _client.SendOscTo(vrcftPort, "/avatar/change", wakeUp);
                }
            }
            catch (Exception e)
            {
                BasisDebug.LogWarning($"Failed to send wake up message ({e.Message})", BasisDebug.LogTag.LocalNetwork);
            }
        }

        public void PublishValue(string address, OscData value)
        {
            PublishValues(address, value == null ? Array.Empty<OscData>() : new[] { value });
        }

        public void PublishValues(string address, OscData[] values)
        {
            string normalizedAddress = NormalizeQueryAddress(address);
            if (normalizedAddress == null)
            {
                return;
            }

            string typeTag = BuildTypeTag(values);
            object[] oscArguments = BuildOscArguments(values);

            lock (_queryLock)
            {
                EnsureOscQueryRoot();
                OsushiNode leaf = EnsureQueryNode(normalizedAddress);
                leaf.ACCESS = PublishAccess;
                leaf.TYPE = typeTag.Substring(1); // Unlike in a message, there is no comma
                leaf.VALUE = BuildQueryValues(values);
                if (_avatarNodes.Remove(normalizedAddress)) // It stays when the avatar changes, like any published value
                {
                    leaf.RANGE = null;
                    leaf.DESCRIPTION = null;
                    leaf.Current = null;
                }
            }

            if (_client != null)
            {
                try
                {
                    _client.SendOscMultivalue(normalizedAddress, oscArguments);
                }
                catch (Exception e)
                {
                    BasisDebug.LogWarning($"Failed to publish OSC value ({e.Message})", BasisDebug.LogTag.LocalNetwork);
                }
            }

            if (_loopbackDepth >= MaxLoopbackDepth)
            {
                if (!_loopbackLimitWarned)
                {
                    _loopbackLimitWarned = true;
                    BasisDebug.LogWarning($"OSC value for {normalizedAddress} was published from inside its own handlers {MaxLoopbackDepth} levels deep; it was not echoed to local subscribers again.", BasisDebug.LogTag.LocalNetwork);
                }
                return;
            }

            _loopbackDepth++;
            try
            {
                BasisOscService.DispatchToSubscribers(OscMessage.FromRaw(new SimpleOSC.OSCMessage
                {
                    path = normalizedAddress,
                    typeTag = typeTag,
                    arguments = oscArguments,
                }));
            }
            finally
            {
                _loopbackDepth--;
            }
        }

        public void UpdateSubscriptions(EntityId ownerId, IEnumerable<string> subscribedAddresses, IEnumerable<string> subscribedPrefixes)
        {
            lock (_queryLock)
            {
                EnsureOscQueryRoot();

                SubscriptionSnapshot next = CreateSnapshot(subscribedAddresses, subscribedPrefixes);
                _subscriptionSnapshots.TryGetValue(ownerId, out SubscriptionSnapshot previous);

                UpdateSubscriptionCounts(previous?.ExactAddresses, next.ExactAddresses, _exactSubscriptionCounts, EnsureExactSubscriptionNode, RemoveExactSubscriptionNode);
                UpdateSubscriptionCounts(previous?.PrefixAddresses, next.PrefixAddresses, _prefixSubscriptionCounts, EnsurePrefixSubscriptionNode, RemovePrefixSubscriptionNode);

                if (next.ExactAddresses.Count == 0 && next.PrefixAddresses.Count == 0)
                {
                    _subscriptionSnapshots.Remove(ownerId);
                }
                else
                {
                    _subscriptionSnapshots[ownerId] = next;
                }
            }
        }

        /// Shows in OSCQuery the paths that the avatar listens to. Replaces the previous ones of that owner; null if there are none anymore.
        internal static void SetAvatarAddresses(EntityId ownerId, Dictionary<string, OsushiInput> inputsByPath)
        {
            if (_sceneInstance == null) return;

            // The programs which already read what the avatar has need to know that there is more.
            if (_sceneInstance.UpdateAvatarAddresses(ownerId, inputsByPath) && _sceneInstance._lastWakeUp != null)
            {
                _sceneInstance.SendWakeUpMessage(_sceneInstance._lastWakeUp);
            }
        }

        /// Returns true if something is new.
        private bool UpdateAvatarAddresses(EntityId ownerId, Dictionary<string, OsushiInput> inputsByPath)
        {
            lock (_queryLock)
            {
                EnsureOscQueryRoot();
                if (inputsByPath == null || inputsByPath.Count == 0) _avatarAddresses.Remove(ownerId);
                else _avatarAddresses[ownerId] = inputsByPath;

                Dictionary<string, OsushiInput> all = new Dictionary<string, OsushiInput>(StringComparer.Ordinal);
                foreach (Dictionary<string, OsushiInput> inputs in _avatarAddresses.Values)
                {
                    foreach (KeyValuePair<string, OsushiInput> pair in inputs)
                    {
                        all[pair.Key] = all.TryGetValue(pair.Key, out OsushiInput other) ? other.Including(pair.Value) : pair.Value;
                    }
                }

                foreach (string path in new List<string>(_avatarNodes.Keys))
                {
                    if (!all.ContainsKey(path)) RemoveAvatarNode(path);
                }

                bool isAnyNew = false;
                foreach (KeyValuePair<string, OsushiInput> pair in all)
                {
                    isAnyNew |= SetAvatarNode(pair.Key, pair.Value);
                }
                return isAnyNew;
            }
        }

        private bool SetAvatarNode(string path, OsushiInput input)
        {
            if (!_avatarNodes.TryGetValue(path, out OsushiNode node))
            {
                node = EnsureQueryNode(path);
                // Face tracking, published values and the chat box are already described.
                bool isDescribed = node.TYPE != null || node.VALUE != null || (node.ACCESS != 0 && !_exactSubscriptionCounts.ContainsKey(path));
                if (isDescribed) return false;

                _avatarNodes[path] = node;
                node.ACCESS = PublishAccess;
                node.TYPE = "f";
                node.Current = input.Current;
            }
            else if (node.RANGE[0].MIN == input.Range.MIN && node.RANGE[0].MAX == input.Range.MAX && node.DESCRIPTION == input.Description)
            {
                return false;
            }

            node.RANGE = new List<OsushiRange> { input.Range };
            node.DESCRIPTION = input.Description;
            return true;
        }

        private void RemoveAvatarNode(string path)
        {
            OsushiNode node = _avatarNodes[path];
            _avatarNodes.Remove(path);
            node.TYPE = null;
            node.VALUE = null;
            node.RANGE = null;
            node.DESCRIPTION = null;
            node.Current = null;
            bool isStillListenedTo = _exactSubscriptionCounts.ContainsKey(path); // By a script
            node.ACCESS = isStillListenedTo ? SubscriptionAccess : 0;
            if (isStillListenedTo) return;

            if (!_prefixSubscriptionCounts.ContainsKey(path)) PruneQueryNode(path);
        }

        public void ClearSubscriptions(EntityId ownerId)
        {
            lock (_queryLock)
            {
                if (!_subscriptionSnapshots.TryGetValue(ownerId, out SubscriptionSnapshot previous))
                {
                    return;
                }

                UpdateSubscriptionCounts(previous.ExactAddresses, null, _exactSubscriptionCounts, EnsureExactSubscriptionNode, RemoveExactSubscriptionNode);
                UpdateSubscriptionCounts(previous.PrefixAddresses, null, _prefixSubscriptionCounts, EnsurePrefixSubscriptionNode, RemovePrefixSubscriptionNode);
                _subscriptionSnapshots.Remove(ownerId);
            }
        }

        internal void CopyDebugSubscriptionCounts(List<KeyValuePair<string, int>> exactCounts, List<KeyValuePair<string, int>> prefixCounts)
        {
            lock (_queryLock)
            {
                exactCounts.Clear();
                prefixCounts.Clear();

                foreach (KeyValuePair<string, int> count in _exactSubscriptionCounts)
                {
                    exactCounts.Add(count);
                }

                foreach (KeyValuePair<string, int> count in _prefixSubscriptionCounts)
                {
                    prefixCounts.Add(count);
                }
            }
        }

        private string GetOscQueryResponse(string rawUrl)
        {
            if (rawUrl != null && rawUrl.IndexOf("HOST_INFO", StringComparison.Ordinal) >= 0)
            {
                return HostInfoJson;
            }

            lock (_queryLock)
            {
                EnsureOscQueryRoot();
                UpdateAvatarValues();
                OsushiNode payload = ResolveExactQueryNode(rawUrl);
                return payload == null ? null : JsonConvert.SerializeObject(payload, Formatting.Indented);
            }
        }

        /// The values are only read when a program asks, on the thread which answers it: following them costs nothing.
        private void UpdateAvatarValues()
        {
            foreach (OsushiNode node in _avatarNodes.Values)
            {
                float value = node.Current == null ? 0f : System.Threading.Volatile.Read(ref node.Current.value);
                // JSON has no infinity
                node.VALUE = new List<object> { Math.Clamp(value, float.MinValue, float.MaxValue) };
            }
        }

        private static readonly string HostInfoJson = JsonConvert.SerializeObject(new Dictionary<string, object>
        {
            ["NAME"] = "Basis",
            ["EXTENSIONS"] = new Dictionary<string, bool> { ["ACCESS"] = true, ["CLIPMODE"] = false, ["RANGE"] = true, ["TYPE"] = true, ["VALUE"] = true },
            ["OSC_IP"] = "127.0.0.1",
            ["OSC_PORT"] = OurFakeServerPort,
            ["OSC_TRANSPORT"] = "UDP",
        });

        private OsushiNode ResolveExactQueryNode(string rawUrl)
        {
            string requestPath = NormalizeRequestPath(rawUrl);
            OsushiNode current = _oscQueryRoot;
            string[] segments = requestPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < segments.Length; i++)
            {
                if (current.CONTENTS == null || !current.CONTENTS.TryGetValue(Uri.UnescapeDataString(segments[i]), out current))
                {
                    return null;
                }
            }

            return current;
        }

        private void EnsureOscQueryRoot()
        {
            if (_oscQueryRoot == null)
            {
                _oscQueryRoot = OsushiUtil.CreateFaceTrackingNodes(NativeFaceData);
            }
        }

        private OsushiNode ResolveQueryNode(string rawUrl)
        {
            string requestPath = NormalizeRequestPath(rawUrl);
            if (string.IsNullOrEmpty(requestPath) || requestPath == "/")
            {
                return _oscQueryRoot;
            }

            string[] segments = requestPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            OsushiNode current = _oscQueryRoot;

            int segmentCount = segments.Length;
            for (int i = 0; i < segmentCount; i++)
            {
                if (current.CONTENTS == null || !current.CONTENTS.TryGetValue(segments[i], out current))
                {
                    return _oscQueryRoot;
                }
            }

            return current;
        }

        private static string NormalizeRequestPath(string rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl))
            {
                return "/";
            }

            int queryIndex = rawUrl.IndexOf('?');
            string path = queryIndex >= 0 ? rawUrl.Substring(0, queryIndex) : rawUrl;
            return path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path;
        }

        private static string NormalizeQueryAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                return null;
            }

            string trimmed = address.Trim();
            if (trimmed.StartsWith("/", StringComparison.Ordinal))
            {
                return trimmed;
            }

            return "/avatar/parameters/" + trimmed;
        }

        private static string NormalizeSubscriptionPath(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                return null;
            }

            string normalized = address.Trim();
            if (!normalized.StartsWith("/", StringComparison.Ordinal))
            {
                normalized = "/" + normalized;
            }

            while (normalized.Length > 1 && normalized.EndsWith("/", StringComparison.Ordinal))
            {
                normalized = normalized.Substring(0, normalized.Length - 1);
            }

            return normalized;
        }

        private OsushiNode EnsureQueryNode(string fullPath)
        {
            string[] segments = fullPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            OsushiNode current = _oscQueryRoot;
            string currentPath = string.Empty;

            foreach (string segment in segments)
            {
                current.CONTENTS ??= new Dictionary<string, OsushiNode>();
                currentPath += "/" + segment;
                if (!current.CONTENTS.TryGetValue(segment, out OsushiNode next))
                {
                    next = new OsushiNode
                    {
                        FULL_PATH = currentPath,
                        ACCESS = 0,
                    };
                    current.CONTENTS[segment] = next;
                }

                current = next;
            }

            current.FULL_PATH = fullPath;
            return current;
        }

        private SubscriptionSnapshot CreateSnapshot(IEnumerable<string> subscribedAddresses, IEnumerable<string> subscribedPrefixes)
        {
            SubscriptionSnapshot snapshot = new SubscriptionSnapshot();
            AddNormalizedPaths(snapshot.ExactAddresses, subscribedAddresses);
            AddNormalizedPaths(snapshot.PrefixAddresses, subscribedPrefixes);
            return snapshot;
        }

        private static void AddNormalizedPaths(HashSet<string> target, IEnumerable<string> source)
        {
            if (source == null)
            {
                return;
            }

            foreach (string rawPath in source)
            {
                string normalizedPath = NormalizeSubscriptionPath(rawPath);
                if (normalizedPath != null)
                {
                    target.Add(normalizedPath);
                }
            }
        }

        private void UpdateSubscriptionCounts(
            HashSet<string> previousPaths,
            HashSet<string> nextPaths,
            Dictionary<string, int> counts,
            Action<string> onAdded,
            Action<string> onRemoved)
        {
            if (previousPaths != null)
            {
                foreach (string path in previousPaths)
                {
                    if (nextPaths != null && nextPaths.Contains(path))
                    {
                        continue;
                    }

                    if (counts.TryGetValue(path, out int currentCount))
                    {
                        currentCount--;
                        if (currentCount <= 0)
                        {
                            counts.Remove(path);
                            onRemoved(path);
                        }
                        else
                        {
                            counts[path] = currentCount;
                        }
                    }
                }
            }

            if (nextPaths == null)
            {
                return;
            }

            foreach (string path in nextPaths)
            {
                if (previousPaths != null && previousPaths.Contains(path))
                {
                    continue;
                }

                if (counts.TryGetValue(path, out int currentCount))
                {
                    counts[path] = currentCount + 1;
                    continue;
                }

                counts[path] = 1;
                onAdded(path);
            }
        }

        private void EnsureExactSubscriptionNode(string fullPath)
        {
            OsushiNode node = EnsureQueryNode(fullPath);
            if (node.ACCESS == 0 && node.TYPE == null && node.VALUE == null)
            {
                node.ACCESS = SubscriptionAccess;
            }
        }

        private void EnsurePrefixSubscriptionNode(string fullPath)
        {
            _ = EnsureQueryNode(fullPath);
        }

        private void RemoveExactSubscriptionNode(string fullPath)
        {
            OsushiNode node = ResolveQueryNode(fullPath);
            if (node == null || node == _oscQueryRoot || node.FULL_PATH != fullPath)
            {
                return;
            }

            if (node.ACCESS == SubscriptionAccess && node.TYPE == null && node.VALUE == null)
            {
                node.ACCESS = 0;
            }

            if (!_prefixSubscriptionCounts.ContainsKey(fullPath))
            {
                PruneQueryNode(fullPath);
            }
        }

        private void RemovePrefixSubscriptionNode(string fullPath)
        {
            if (_exactSubscriptionCounts.ContainsKey(fullPath))
            {
                return;
            }

            PruneQueryNode(fullPath);
        }

        private void PruneQueryNode(string fullPath)
        {
            string normalizedPath = NormalizeSubscriptionPath(fullPath);
            if (string.IsNullOrEmpty(normalizedPath) || normalizedPath == "/")
            {
                return;
            }

            string[] segments = normalizedPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            PruneQueryNode(_oscQueryRoot, segments, 0);
        }

        private bool PruneQueryNode(OsushiNode current, string[] segments, int index)
        {
            if (current == null || current.CONTENTS == null || index >= segments.Length)
            {
                return false;
            }

            string segment = segments[index];
            if (!current.CONTENTS.TryGetValue(segment, out OsushiNode child))
            {
                return false;
            }

            if (index == segments.Length - 1)
            {
                if (CanRemoveNode(child))
                {
                    current.CONTENTS.Remove(segment);
                    return current.CONTENTS.Count == 0;
                }

                return false;
            }

            bool childEmpty = PruneQueryNode(child, segments, index + 1);
            if (childEmpty && CanRemoveNode(child) && !_prefixSubscriptionCounts.ContainsKey(child.FULL_PATH))
            {
                current.CONTENTS.Remove(segment);
            }

            return current.CONTENTS.Count == 0;
        }

        private static bool CanRemoveNode(OsushiNode node)
        {
            bool hasChildren = node.CONTENTS != null && node.CONTENTS.Count > 0;
            bool hasValue = node.VALUE != null;
            bool hasType = !string.IsNullOrEmpty(node.TYPE);
            return !hasChildren && !hasValue && !hasType && node.ACCESS == 0;
        }

        private static string BuildTypeTag(OscData[] values)
        {
            if (values == null || values.Length == 0)
            {
                return ",";
            }

            System.Text.StringBuilder builder = new System.Text.StringBuilder(",");
            AppendTypeTags(builder, values);
            return builder.ToString();
        }

        private static void AppendTypeTags(System.Text.StringBuilder builder, OscData[] values)
        {
            if (values == null)
            {
                return;
            }

            int valueCount = values.Length;
            for (int i = 0; i < valueCount; i++)
            {
                OscData value = values[i];
                if (value == null)
                {
                    builder.Append('N');
                    continue;
                }

                if (value.Kind == OscDataKind.Array)
                {
                    builder.Append('[');
                    AppendTypeTags(builder, value.Elements);
                    builder.Append(']');
                    continue;
                }

                builder.Append(value.GetTypeTagChar());
            }
        }

        private static List<object> BuildQueryValues(OscData[] values)
        {
            List<object> result = new List<object>();
            if (values == null)
            {
                return result;
            }

            int valueCount = values.Length;
            for (int i = 0; i < valueCount; i++)
            {
                result.Add(values[i]?.ToQueryValue());
            }

            return result;
        }

        private static object[] BuildOscArguments(OscData[] values)
        {
            if (values == null || values.Length == 0)
            {
                return Array.Empty<object>();
            }

            int valueCount = values.Length;
            object[] result = new object[valueCount];
            for (int i = 0; i < valueCount; i++)
            {
                result[i] = values[i]?.ToOscArgument();
            }

            return result;
        }
    }
}
