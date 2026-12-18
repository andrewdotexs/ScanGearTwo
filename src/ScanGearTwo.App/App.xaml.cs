using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using ScanGearTwo.Device;

namespace ScanGearTwo.App
{
    public partial class App : Application
    {
        /// <summary>Held while the app runs: ScanGearTwo Tasti leaves the scanner to it (<see cref="ScannerHandover"/>).</summary>
        private Mutex _running;

        /// <summary>
        /// The front button that opened the app (<c>--tasto copy|scan|pdf|email</c>, from ScanGearTwo Tasti), done as
        /// soon as the window has the scanner; None when opened by hand.
        /// </summary>
        internal static ScannerButton StartButton { get; private set; }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            _running = ScannerHandover.ClaimApp();
            if (_running == null)
            {
                ShowOtherWindow();
                Shutdown();
                return;
            }
            int k = Array.IndexOf(e.Args, "--tasto");
            if (k >= 0 && k + 1 < e.Args.Length)
                StartButton = e.Args[k + 1] switch
                {
                    "copy" => ScannerButton.Copy,
                    "scan" => ScannerButton.Scan,
                    "pdf" => ScannerButton.Pdf,
                    "email" => ScannerButton.EMail,
                    _ => ScannerButton.None,
                };
            Theme.Apply(AppSettings.Load().Theme);
            new MainWindow().Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // After the window has closed the scanner: ScanGearTwo Tasti may take it now.
            if (_running != null)
            {
                _running.ReleaseMutex();
                _running.Dispose();
            }
            base.OnExit(e);
        }

        /// <summary>The app is open already: its window comes forward instead of a second one.</summary>
        private static void ShowOtherWindow()
        {
            var me = Process.GetCurrentProcess();
            var other = Process.GetProcessesByName(me.ProcessName).FirstOrDefault(p => p.Id != me.Id && p.MainWindowHandle != IntPtr.Zero);
            if (other == null) return;
            if (IsIconic(other.MainWindowHandle)) ShowWindow(other.MainWindowHandle, SwRestore);
            SetForegroundWindow(other.MainWindowHandle);
        }

        private const int SwRestore = 9;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr window);
    }
}
