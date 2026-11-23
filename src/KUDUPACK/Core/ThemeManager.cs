// The light and dark looks: loads the theme's colours and styles, follows Windows' own setting when asked, and makes
// title bars match.
using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Kudupack.Core
{
    public static class ThemeManager
    {
        /// <summary>True while the dark look is in use.</summary>
        public static bool IsDark { get; private set; }

        /// <summary>Switches to the light or dark look (or the one Windows uses), for every window.</summary>
        public static void Apply(ThemeMode mode)
        {
            IsDark = mode == ThemeMode.Dark || (mode == ThemeMode.System && SystemPrefersDark());
            var source = new Uri(IsDark
                ? "pack://application:,,,/KUDUPACK;component/Themes/Dark.xaml"
                : "pack://application:,,,/KUDUPACK;component/Themes/Light.xaml");

            var dictionaries = Application.Current.Resources.MergedDictionaries;
            var theme = new ResourceDictionary { Source = source };
            if (dictionaries.Count > 0) dictionaries[0] = theme;
            else dictionaries.Add(theme);

            foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
        }

        /// <summary>Follow Windows when the user switches between light and dark mode.</summary>
        public static void WatchSystem()
        {
            SystemEvents.UserPreferenceChanged += (s, e) =>
            {
                if (e.Category != UserPreferenceCategory.General || Settings.Theme != ThemeMode.System) return;
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => Apply(ThemeMode.System)));
            };
        }

        /// <summary>Call from a window's constructor so its title bar matches the theme.</summary>
        public static void Attach(Window window)
        {
            window.SourceInitialized += (s, e) => ApplyTitleBar(window);
        }

        /// <summary>True when Windows is set to the dark look for apps.</summary>
        public static bool SystemPrefersDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Makes a window's title bar dark or light to match.</summary>
        private static void ApplyTitleBar(Window window)
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero) return;
                var dark = IsDark ? 1 : 0;
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 20H1+ and 11), 19 on older builds.
                if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
            }
            catch
            {
                // Older Windows: keep the default title bar.
            }
        }

        /// <summary>Windows' call that changes how a window's frame is drawn (used for the dark title bar).</summary>
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
