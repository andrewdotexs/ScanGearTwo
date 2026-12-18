using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using ScanGearTwo.Device;

namespace ScanGearTwo.App
{
    /// <summary>
    /// ScanGearTwo Tasti, the front buttons while the app is closed: started with Windows through the Run key of the
    /// user (no administrator needed), and at once when it is switched on.
    /// </summary>
    internal static class ButtonsHelper
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "ScanGearTwo Tasti";

        private static string Exe => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ScanGearTwo.Tasti.exe");

        public static bool Available => File.Exists(Exe);

        /// <summary>Whether it starts with Windows.</summary>
        public static bool AutoStart
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key?.GetValue(RunName) is string;
            }
        }

        /// <summary>Switches it on (with Windows, and now) or off (and closes it). Null if it went, or why not.</summary>
        public static string Set(bool on)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) key.SetValue(RunName, $"\"{Exe}\"");
                    else key.DeleteValue(RunName, false);
                }
                if (!on) ScannerHandover.QuitHelper();
                // It waits for the app to close before taking the scanner.
                else if (!ScannerHandover.HelperRuns()) Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false });
                return null;
            }
            catch (Exception e) when (e is UnauthorizedAccessException || e is System.Security.SecurityException || e is Win32Exception || e is IOException)
            {
                return e.Message;
            }
        }
    }
}
