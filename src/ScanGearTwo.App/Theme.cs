using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace ScanGearTwo.App
{
    /// <summary>Light and dark theme: the colour dictionary of App.xaml swapped, and the window title bar to match.</summary>
    internal static class Theme
    {
        public const string Auto = "auto", Light = "chiaro", Dark = "scuro";

        /// <summary>Whether the dark colours are in use now.</summary>
        public static bool IsDark { get; private set; }

        /// <summary>Applies a theme: <see cref="Auto"/> follows the Windows setting for apps.</summary>
        public static void Apply(string theme)
        {
            IsDark = theme == Dark || (theme != Light && WindowsUsesDark());
            var colours = new ResourceDictionary
            {
                Source = new Uri(IsDark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative),
            };
            Application.Current.Resources.MergedDictionaries[0] = colours;
            foreach (Window w in Application.Current.Windows) TitleBar(w);
        }

        /// <summary>Windows 10 and 11: AppsUseLightTheme = 0. Windows 7 has no such setting: light.</summary>
        private static bool WindowsUsesDark()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Dark title bar on Windows 10 (20H1 on) and 11; elsewhere the call fails and nothing changes.</summary>
        public static void TitleBar(Window w)
        {
            var hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;
            int dark = IsDark ? 1 : 0;
            try { DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int)); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
    }
}
