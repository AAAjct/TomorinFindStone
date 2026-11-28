using System;
using System.Text;
using UnityEngine;

namespace Tomorin
{
    internal static class WorkshopPreferences
    {
        public const int NameLimit = 24;
        internal static readonly int[] FrameLimits = { 30, 60, 90, 120, -1 };
        internal const string FrameLimitKey = "Tomorin.FrameLimit";
        internal const string VSyncKey = "Tomorin.VSync";
        internal const string FullscreenKey = "Tomorin.Fullscreen";
        public static int FrameLimit
        {
            get
            {
                int choice = PlayerPrefs.GetInt(FrameLimitKey, 60);
                return Array.IndexOf(FrameLimits, choice) >= 0 ? choice : 60;
            }
        }
        public static bool VSync => PlayerPrefs.GetInt(VSyncKey, 0) != 0;
        public static bool Fullscreen => PlayerPrefs.GetInt(FullscreenKey, 1) != 0;

        public static void ApplyFramePacing()
        {
            Application.targetFrameRate = FrameLimit;
            QualitySettings.vSyncCount = VSync ? 1 : 0;
        }

        public static void ApplyFullscreen()
        {
#if !UNITY_EDITOR && UNITY_STANDALONE
            FullScreenMode mode = !Fullscreen ? FullScreenMode.Windowed :
                Application.platform == RuntimePlatform.WindowsPlayer ? FullScreenMode.ExclusiveFullScreen : FullScreenMode.FullScreenWindow;
            Screen.SetResolution(1920, 1080, mode);
#endif
        }
        public static bool ToggleSprint => PlayerPrefs.GetInt("Tomorin.ToggleSprint", 0) != 0;
        public static bool ToggleCrouch => PlayerPrefs.GetInt("Tomorin.ToggleCrouch", 1) != 0;
        public static float MusicVolume => Volume("Tomorin.MusicVolume");
        public static float EffectsVolume => Volume("Tomorin.EffectsVolume");
        public static float MasterVolume => Volume("Tomorin.MasterVolume");

        public static string PlayerName
        {
            get
            {
                string saved = CleanName(PlayerPrefs.GetString("Tomorin.PlayerName", ""));
                if (saved.Length != 0)
                    return saved;
                saved = RandomName();
                SetName(saved);
                return saved;
            }
        }

        public static string RandomName() => "玩家" + Guid.NewGuid().ToString("N").Substring(0, 12);

        public static string CleanName(string value)
        {
            var result = new StringBuilder(NameLimit);
            if (value != null)
                foreach (char c in value.Trim())
                {
                    if (result.Length == NameLimit)
                        break;
                    if (!char.IsControl(c) && !char.IsSurrogate(c) && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)
                        result.Append(c);
                }
            return result.ToString().Trim();
        }

        public static void SetName(string name)
        {
            PlayerPrefs.SetString("Tomorin.PlayerName", name);
            PlayerPrefs.Save();
        }

        private static float Volume(string name) => Mathf.Clamp01(PlayerPrefs.GetFloat(name, 1f));
    }
}

