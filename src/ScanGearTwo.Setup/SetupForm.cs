using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ScanGearTwo.Setup
{
    /// <summary>
    /// The install window: what goes on the PC, Canon's package (found in Downloads or picked), two options, the log.
    /// Sizes are in 96-dpi units and scaled to the screen (the process is DPI aware).
    /// </summary>
    internal sealed class SetupForm : Form
    {
        private readonly TextBox _package = new TextBox();
        private readonly Label _packageState = new Label { AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        private readonly CheckBox _desktop = new CheckBox { Text = "Collegamento sul desktop", AutoSize = true, Checked = true };
        private readonly CheckBox _tasti = new CheckBox
        {
            Text = "Tasti dello scanner anche ad app chiusa (ScanGearTwo Tasti si avvia con Windows)", AutoSize = true,
        };
        private readonly TextBox _log = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
            Font = new Font("Consolas", 9f), BackColor = SystemColors.Window,
        };
        private readonly Button _install = new Button { Text = "Installa", AutoSize = true, Padding = new Padding(12, 2, 12, 2) };
        private readonly Button _open = new Button { Text = "Apri ScanGearTwo", AutoSize = true, Padding = new Padding(12, 2, 12, 2), Visible = false };

        /// <summary>Canon's DLL read from the package; null while there is none (or when the installed one stays).</summary>
        private byte[] _dll;
        private bool _working, _done;

        public SetupForm()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 9f);
            Text = "ScanGearTwo " + Installer.Version + " - installazione";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            ClientSize = new Size(720, 560);
            MinimumSize = new Size(600, 480);
            StartPosition = FormStartPosition.CenterScreen;

            var intro = new Label
            {
                AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Padding = new Padding(0, 0, 0, 10),
                Text = "Verranno installati:\n" +
                    "  •  ScanGearTwo, l'app per il CanoScan 4200F, e ScanGearTwo Tasti per i tasti dello scanner\n" +
                    "  •  il driver WinUSB di Windows per lo scanner, con un certificato creato su questo PC per firmarlo\n" +
                    "  •  i collegamenti nel menu Start e la voce in Impostazioni > App\n\n" +
                    "Cartella: " + Installer.InstallDir,
            };

            var browse = new Button { Text = "Sfoglia…", AutoSize = true };
            browse.Click += (s, e) => Browse();
            var packageText = new Label
            {
                AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Padding = new Padding(0, 0, 0, 4),
                Text = "Pacchetto driver Canon (ScanGear CS 8.6.2.0a per Windows x64, «4200fvst648620a_64…exe», dal sito Canon). " +
                    "ScanGearTwo ne prende soltanto CNQL3203.DLL, con le tabelle e il firmware dello scanner, che Canon non " +
                    "permette di distribuire. Il pacchetto non viene eseguito.",
            };
            // One column as wide as the window: labels anchored left and right wrap to it.
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            void Row(Control c, int span = 2) { top.Controls.Add(c); top.SetColumnSpan(c, span); }
            Row(intro);
            Row(packageText);
            _package.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Row(_package, 1);
            Row(browse, 1);
            Row(_packageState);
            _desktop.Margin = new Padding(3, 10, 3, 3);
            Row(_desktop);
            _tasti.Margin = new Padding(3, 3, 3, 8);
            Row(_tasti);

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 0),
            };
            buttons.Controls.Add(_install);
            buttons.Controls.Add(_open);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
            // Docking runs from the last control added to the first, so the log fills what Top and Bottom leave.
            body.Controls.Add(_log);
            body.Controls.Add(top);
            body.Controls.Add(buttons);
            Controls.Add(body);
            AcceptButton = _install;
            ResumeLayout(false);
            PerformLayout();

            _tasti.Checked = Installer.TastiAutoStart;
            _package.TextChanged += (s, e) => Check();
            Installer.Log = s => BeginInvoke(new Action(() => _log.AppendText(s + "\r\n")));
            _install.Click += (s, e) => Start();
            _open.Click += (s, e) =>
            {
                Installer.StartAsUser(Path.Combine(Installer.InstallDir, Installer.AppExe));
                Close();
            };
            FormClosing += (s, e) => e.Cancel = _working;

            _package.Text = CanonPackage.Candidates().FirstOrDefault() ?? "";
            Check();
        }

        private void Browse()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "Pacchetto driver Canon del CanoScan 4200F",
                Filter = "Pacchetto Canon (4200fvst*.exe; SetupSG.exe; CNQL3203.DLL)|4200fvst*.exe;SetupSG.exe;CNQL3203.DLL|Tutti i file|*.*",
            })
            {
                try { if (File.Exists(_package.Text)) dialog.InitialDirectory = Path.GetDirectoryName(_package.Text); }
                catch (ArgumentException) { }
                if (dialog.ShowDialog(this) == DialogResult.OK) _package.Text = dialog.FileName;
            }
        }

        /// <summary>Reads the DLL from the package chosen, and says whether the install can start.</summary>
        private void Check()
        {
            _dll = null;
            string path = _package.Text.Trim();
            bool installed = Installer.HasCanonDll;
            if (path == "")
                Say(installed ? "Nessun pacchetto scelto: resta la CNQL3203.DLL già installata." : "Scegli il pacchetto Canon per continuare.",
                    installed);
            else if (!File.Exists(path))
                Say("File non trovato.", false);
            else
            {
                try
                {
                    _dll = CanonPackage.ReadDll(path);
                    Say("✓ Pacchetto Canon giusto: CNQL3203.DLL verificata.", true);
                }
                catch (Exception e) when (e is InvalidDataException || e is IOException || e is UnauthorizedAccessException)
                {
                    Say(e.Message, false);
                }
            }
            _install.Enabled = !_working && (_done || _dll != null || installed);
        }

        private void Say(string text, bool good)
        {
            _packageState.Text = text;
            _packageState.ForeColor = good ? Color.DarkGreen : Color.Firebrick;
        }

        private void Start()
        {
            if (_done) { Close(); return; }
            _working = true;
            _install.Enabled = false;
            _package.Enabled = _desktop.Enabled = _tasti.Enabled = false;
            byte[] dll = _dll;
            bool desktop = _desktop.Checked, tasti = _tasti.Checked;
            new Thread(() => Work(dll, desktop, tasti)) { IsBackground = true }.Start();
        }

        private void Work(byte[] dll, bool desktop, bool tasti)
        {
            bool ok;
            try
            {
                Installer.Install(dll, desktop, tasti);
                Installer.Log("\r\nInstallazione completata. ScanGearTwo è nel menu Start" + (desktop ? " e sul desktop." : "."));
                ok = true;
            }
            catch (Exception e)
            {
                Installer.Log("\r\nERRORE: " + e.Message);
                ok = false;
            }
            BeginInvoke(new Action(() =>
            {
                _working = false;
                _done = ok;
                _install.Text = ok ? "Chiudi" : "Riprova";
                _install.Enabled = true;
                _open.Visible = ok;
                if (!ok) _package.Enabled = _desktop.Enabled = _tasti.Enabled = true;
                try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "ScanGearTwo-installazione.log"), _log.Text); }
                catch (IOException) { }
            }));
        }
    }
}
