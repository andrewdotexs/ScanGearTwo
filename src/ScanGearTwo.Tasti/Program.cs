using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using ScanGearTwo.Device;

namespace ScanGearTwo.Tasti
{
    /// <summary>
    /// ScanGearTwo Tasti: the front buttons of the scanner while the app is closed. An icon by the clock; a press opens
    /// the app with that button (<c>ScanGearTwo.exe --tasto scan</c>), which does the job as if it had been open. While
    /// the app runs it has the scanner (<see cref="ScannerHandover"/>).
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            using (new Mutex(true, @"Local\ScanGearTwo.Tasti", out bool first))
            {
                if (!first) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string dll = CanonDll.Find();
                if (dll == null)
                {
                    MessageBox.Show("CNQL3203.DLL del pacchetto Canon non trovata: serve per il firmware.", "ScanGearTwo Tasti",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                using (var tray = new Tray(dll)) Application.Run();
            }
        }
    }

    internal sealed class Tray : IDisposable
    {
        /// <summary>After a press opens the app, the presses until it has taken the scanner are not new jobs.</summary>
        private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

        private const string Watching = "ScanGearTwo: i tasti dello scanner aprono l'app", Paused = "ScanGearTwo: tasti nell'app aperta";

        private readonly NotifyIcon _icon;
        private readonly EventWaitHandle _quit = ScannerHandover.HelperQuitEvent();
        private readonly ButtonWatcher _watcher;
        private readonly Thread _thread;
        private readonly SynchronizationContext _ui;
        private DateTime _launched = DateTime.MinValue;

        public Tray(string dll)
        {
            var menu = new ContextMenuStrip();
            // The first control has installed the context of this thread.
            _ui = SynchronizationContext.Current;
            var open = menu.Items.Add("Apri ScanGearTwo", null, (s, e) => OpenApp(null));
            open.Font = new Font(open.Font, FontStyle.Bold);
            menu.Items.Add("Chiudi i tasti dello scanner", null, (s, e) => _quit.Set());
            _icon = new NotifyIcon { Icon = MakeIcon(), Text = Watching, ContextMenuStrip = menu, Visible = true };
            _icon.DoubleClick += (s, e) => OpenApp(null);

            _watcher = new ButtonWatcher(dll, Pressed) { Log = line => Debug.WriteLine(line) };
            _thread = new Thread(() =>
            {
                ScannerHandover.WatchWhileAppClosed(_watcher, _quit, on => _ui.Post(_ => _icon.Text = on ? Watching : Paused, null));
                _ui.Post(_ => Application.ExitThread(), null);
            }) { IsBackground = true, Name = "Passaggio dello scanner" };
            _thread.Start();
        }

        /// <summary>On the watcher's thread.</summary>
        private void Pressed(ScannerButton button)
        {
            if (DateTime.Now - _launched < Settle) return;
            string arg = button switch
            {
                ScannerButton.Copy => "copy",
                ScannerButton.Scan => "scan",
                ScannerButton.Pdf => "pdf",
                ScannerButton.EMail => "email",
                _ => null,
            };
            if (arg != null) OpenApp(arg);
        }

        private void OpenApp(string button)
        {
            _launched = DateTime.Now;
            string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ScanGearTwo.exe");
            try
            {
                Process.Start(new ProcessStartInfo(exe, button == null ? "" : "--tasto " + button) { UseShellExecute = false });
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is FileNotFoundException)
            {
                _ui.Post(_ => _icon.ShowBalloonTip(5000, "ScanGearTwo Tasti", $"Non riesco ad aprire {exe}: {e.Message}", ToolTipIcon.Error), null);
            }
        }

        /// <summary>
        /// The ScanGearTwo icon (src\ScanGearTwo.ico, embedded) in the size of the icons by the clock: the exe's own
        /// icon would come at 32 px and be scaled down.
        /// </summary>
        private static Icon MakeIcon()
        {
            using (var ico = typeof(Program).Assembly.GetManifestResourceStream("ScanGearTwo.ico"))
                return new Icon(ico, SystemInformation.SmallIconSize);
        }

        public void Dispose()
        {
            _quit.Set();
            _thread.Join();
            _icon.Visible = false;
            _icon.Dispose();
            _quit.Dispose();
        }
    }
}
