using Basis;
using Basis.Scripts.Settings;
using Unity.Scripting.LifecycleManagement;

namespace HVR.Basis.Comms.OSC
{
    /// <summary>The saved choice of the "Smooth face tracking" dropdown.</summary>
    [NoAutoStaticsCleanup]
    public static class BasisFaceSmoothingSettings
    {
        static BasisFaceSmoothingSettings()
        {
            BasisSettingsBindingPostLoad.Register(typeof(BasisFaceSmoothingSettings));
        }

        public static BasisSettingsBinding<string> Mode = new("facetrackingsmoothing", new BasisPlatformDefault<string>(BasisFaceSmoothingModes.NinetyPercentKey));

        /// Windows 11 is build 22000 or newer (Unity reports "Windows 11" in its operating system string, and the build number between brackets).
        public static bool IsWindows11OrNewer
        {
            get
            {
                if (_windows11 == 0)
                {
                    string os = UnityEngine.SystemInfo.operatingSystem ?? "";
                    bool yes = os.StartsWith("Windows", System.StringComparison.Ordinal);
                    if (yes)
                    {
                        var m = System.Text.RegularExpressions.Regex.Match(os, @"\((\d+)\.(\d+)\.(\d+)\)");
                        if (m.Success) yes = int.Parse(m.Groups[1].Value) > 10 || int.Parse(m.Groups[3].Value) >= 22000;
                        else yes = os.StartsWith("Windows 11", System.StringComparison.Ordinal);
                    }
                    _windows11 = yes ? 1 : -1;
                }
                return _windows11 > 0;
            }
        }
        private static int _windows11;

        public static BasisFaceSmoothingMode Current => BasisFaceSmoothingModes.FromKey(Mode.RawValue);
    }
}
