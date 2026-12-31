using System;
using Basis.BasisUI;
using Basis.Scripts.UI;
using UnityEngine;

namespace HVR.Basis.Comms.OSC
{
    /// Tells the user that VRCFaceTracking is stuck (see BasisStuckFaceDetector): shortly in view, and in the notifications of the menu until it is read.
    internal static class BasisStuckFaceNotice
    {
        private const string Title = "Face tracking is stuck";
        private const string Body = "VRCFaceTracking keeps sending the same mouth and eyelids. If its window is minimized, restore it and keep it open.";

        private static BasisNotification _notification;

        public static void Show()
        {
            BasisDebug.LogWarning($"{DateTime.Now:HH:mm:ss} {Title}: the gaze moves, but the rest of the face has not changed for {BasisStuckFaceDetector.WindowSeconds} s.", BasisDebug.LogTag.LocalNetwork);
            BasisJoinLeaveNotification.ShowNotification($"{Title}: restore the VRCFaceTracking window", new Color(1f, 0.6f, 0.2f));

            // One entry is enough while the previous one was not read.
            if (_notification != null && _notification.Status == BasisNotificationStatus.Pending)
            {
                foreach (BasisNotification existing in BasisNotificationCenter.All)
                {
                    if (existing == _notification) return;
                }
            }
            _notification = BasisNotificationCenter.AddPending(Title, Body, AddressableAssets.Sprites.Information,
                reopen: () => BasisFeatureDetectedPrompt.ShowNotice(Title, Body, "HVRStuckFaceNotice", BasisLocalization.Get("ui.ok"), forceShow: true));
        }
    }
}
