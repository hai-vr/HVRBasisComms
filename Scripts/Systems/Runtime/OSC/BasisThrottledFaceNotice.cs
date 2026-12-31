using System;
using Basis.BasisUI;
using Basis.Scripts.UI;

namespace HVR.Basis.Comms.OSC
{
    /// Tells the user that VRCFaceTracking seems throttled by Windows 11 (see BasisOscUnchugger.SlowVrcftRate).
    /// The same message is a card in the settings and an entry in the notifications of the menu.
    internal static class BasisThrottledFaceNotice
    {
        private const string MessageKey = "settings.eyeTracking.throttle.description";
        private const string RatesText = "Face tracking arrived at only {0} updates per second for more than a minute, and the data in these updates changed only {1} times per second. ";
        private const string RateText = "Face tracking arrived at only {0} updates per second for more than a minute, and the data in these updates may change even less often. ";
        private const string AdviceText =
            "The face tracking software may be slowed down by Windows 11 because its window is not visible.\n\n"
            + "Make the VRCFaceTracking window visible on your desktop: not minimized, and not hidden by another window. Or keep it in the foreground.\n\n"
            + "To learn more, search online for: VRCFaceTracking PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION";

        public static string Title => TextOrDefault("settings.eyeTracking.throttle.title", "Face tracking software may be throttled by Windows 11");

        /// <paramref name="changesPerSecond"/>: 0 when it is not known.
        public static string Body(float updatesPerSecond, float changesPerSecond)
        {
            string updates = updatesPerSecond.ToString("0"), changes = changesPerSecond.ToString("0");
            string rates = changesPerSecond > 0f && changesPerSecond < updatesPerSecond
                ? TextOrDefault(MessageKey + ".rates", RatesText)
                : TextOrDefault(MessageKey + ".rate", RateText);
            return string.Format(rates, updates, changes) + TextOrDefault(MessageKey + ".advice", AdviceText);
        }

        public static void Notify(float updatesPerSecond, float changesPerSecond)
        {
            string title = Title, body = Body(updatesPerSecond, changesPerSecond);
            BasisDebug.LogWarning($"{DateTime.Now:HH:mm:ss} {title}: {updatesPerSecond:0} updates per second, {changesPerSecond:0} changes per second.", BasisDebug.LogTag.LocalNetwork);
            BasisNotificationCenter.AddPending(title, body, AddressableAssets.Sprites.Information, reopen: () => BasisFeatureDetectedPrompt.ShowNotice(
                title, body, "HVRThrottledFaceNotice", BasisLocalization.Get("ui.ok"), forceShow: true,
                actionTitle: TextOrDefault("settings.eyeTracking.throttle.open", "Open Eye & Face settings"), onAction: OpenSettings));
        }

        /// Settings > Tracker Settings, with the "Eye and face tracking" section open.
        private static void OpenSettings()
        {
            BasisMenuLocation.Reveal(BasisMenuLocation.MenuKey(typeof(SettingsProvider)), SettingsProviderTrackerSettings.TabKey,
                BasisMenuLocation.Matcher("#trackerLinking.eyeFace"), null, null);
        }

        private static string TextOrDefault(string key, string fallback) => BasisLocalization.TryGet(key, out string value) ? value : fallback;
    }
}
