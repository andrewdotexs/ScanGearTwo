using System;
using System.Threading;

namespace ScanGearTwo.Device
{
    /// <summary>The four buttons on the front of the scanner, with the code 0x2D gives for each (2/11/2026).</summary>
    public enum ScannerButton
    {
        None = 0,
        Copy = 1,
        Scan = 2,
        Pdf = 3,
        EMail = 4,
    }

    /// <summary>
    /// Watches the front buttons while no job runs, the way Canon's STI driver did (CNQU86.DLL read 0x2D every 0.51 s):
    /// on its own thread it opens the scanner, loads the firmware if it is not running (the buttons answer only then),
    /// and reads 0x2D every <see cref="Interval"/>. The scanner can be open only once, so a job needs
    /// <see cref="Stop"/> first and <see cref="Start"/> after. An unplugged or switched-off scanner is tried again every
    /// few seconds.
    /// </summary>
    public sealed class ButtonWatcher : IDisposable
    {
        public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan Retry = TimeSpan.FromSeconds(3);

        private readonly string _dll;
        private readonly Action<ScannerButton> _pressed;
        private Firmware _firmware;
        private Thread _thread;
        private ManualResetEvent _stop;

        /// <param name="canonDll">CNQL3203.DLL, for the firmware.</param>
        /// <param name="pressed">Called on the watcher's thread for every press.</param>
        public ButtonWatcher(string canonDll, Action<ScannerButton> pressed)
        {
            _dll = canonDll ?? throw new ArgumentNullException(nameof(canonDll));
            _pressed = pressed ?? throw new ArgumentNullException(nameof(pressed));
        }

        /// <summary>One line per connection or failure, for a log.</summary>
        public Action<string> Log { get; set; }

        /// <summary>
        /// Time without jobs after which the flatbed lamp is switched off, or zero to leave it on. The next flatbed job
        /// lights it again and waits for it to warm up. It counts from <see cref="Start"/>, that is from the last job.
        /// </summary>
        public TimeSpan LampOffAfter { get; set; }

        public void Start()
        {
            if (_thread != null) return;
            _stop = new ManualResetEvent(false);
            _thread = new Thread(Watch) { IsBackground = true, Name = "Pulsanti dello scanner" };
            _thread.Start();
        }

        /// <summary>Stops watching and closes the scanner; it can take as long as loading the firmware.</summary>
        public void Stop()
        {
            if (_thread == null) return;
            _stop.Set();
            _thread.Join();
            _stop.Dispose();
            _thread = null;
        }

        public void Dispose() => Stop();

        private void Watch()
        {
            while (!_stop.WaitOne(0))
            {
                try
                {
                    using (var s = Scanner.Open())
                    {
                        if (_firmware == null) _firmware = Firmware.FromCanonDll(_dll);
                        var init = s.Initialize(_firmware);
                        Log?.Invoke(init.FirmwareLoaded ? "Pulsanti: firmware caricato" : "Pulsanti: scanner aperto");
                        // A press while the scanner was busy or closed is not for now.
                        s.ReadButton();
                        var idle = System.Diagnostics.Stopwatch.StartNew();
                        bool lampOff = false;
                        while (!_stop.WaitOne(Interval))
                        {
                            var b = s.ReadButton();
                            if (b != ScannerButton.None) _pressed(b);
                            if (!lampOff && LampOffAfter > TimeSpan.Zero && idle.Elapsed >= LampOffAfter)
                            {
                                s.FlatbedLampOff();
                                lampOff = true;
                                Log?.Invoke($"Lampada del piano spenta dopo {LampOffAfter.TotalMinutes:0} minuti senza scansioni");
                            }
                        }
                    }
                    return;
                }
                catch (Exception e)
                {
                    Log?.Invoke($"Pulsanti: {e.Message}");
                }
                _stop.WaitOne(Retry);
            }
        }
    }
}
