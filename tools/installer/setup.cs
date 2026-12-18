// CanoScan4200F-Setup.exe: sets up the CanoScan 4200F on Windows 10/11 x64.
//  - Canon driver ScanGear CS 8.6.2.0a (CNQ4200.INF, WHQL-signed, user-mode only on usbscan.sys)
//    through pnputil. Windows copies its System32 files when the scanner is installed.
//  - The lamp proxy (tools\lld_proxy) in place of System32\CNQL3203.DLL, the vendor DLL kept as
//    CNQL3203_orig.dll (checked by hash), and tools\CNQL3203.ini (PixelDarkEnable=0).
//  - NAPS2 (the portable build's App folder, as InstallDir\NAPS2) and "CanoScan 4200F.exe"
//    (launcher.cs), with Start menu and desktop shortcuts and an entry in Settings > Apps. The portable
//    build always keeps its settings in ..\Data (NAPS2.Lib/Paths.cs, #if ZIP), so InstallDir\Data is
//    made writable by Users; without it NAPS2 dies at start with UnauthorizedAccessException.
// The payload (payload.zip, embedded resource) is made by build.ps1 and holds Canon binaries: the
// installer is for personal use and must not be published.
// Built with UNINSTALLER defined and no payload, the same source is CanoScan4200F-Uninstall.exe,
// also installed as Uninstall.exe: it removes all of the above, driver included, however it was
// installed (also by hand, as with tools\lld_proxy\install.ps1).
// Arguments: none = install window (uninstall for the uninstaller); /repair = proxy only (run by the
// launcher, from Uninstall.exe); /uninstall.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

#if UNINSTALLER
[assembly: AssemblyTitle("CanoScan 4200F - disinstallazione")]
#else
[assembly: AssemblyTitle("CanoScan 4200F - installazione")]
#endif
[assembly: AssemblyProduct("CanoScan 4200F per Windows 11")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyVersion("1.0.0.0")]

static class Setup
{
    public const string Title = "CanoScan 4200F";
    // sha256 of the x64 CNQL3203.DLL shipped with ScanGear CS 8.6.2.0a, the build the proxy is written for.
    const string VendorHash = "4A432373B13C87488E3B4791EE29515FDA735334B5A8C98E6A031763E20FC49B";
    const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\CanoScan4200F";
    const string LauncherName = "CanoScan 4200F.exe";
    const string UninstallerName = "Uninstall.exe";
    const string ShortcutName = "CanoScan 4200F.lnk";
#if UNINSTALLER
    const string DefaultMode = "/uninstall";
#else
    const string DefaultMode = "";
#endif

    public static readonly string InstallDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CanoScan 4200F");
    static readonly string Sys = Environment.SystemDirectory;
    static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string Lld = Path.Combine(Sys, "CNQL3203.DLL");
    static readonly string LldOrig = Path.Combine(Sys, "CNQL3203_orig.dll");
    static readonly string Ini = Path.Combine(Sys, "CNQL3203.ini");
    static readonly string Naps2Data = Path.Combine(InstallDir, "Data");

    public static Action<string> Log = s => { };

    [STAThread]
    static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        string mode = args.Length > 0 ? args[0].ToLowerInvariant() : DefaultMode;
        if (mode == "/repair")
            return Repair();
        if (mode == "/uninstall")
            return Uninstall();
        Application.Run(new SetupForm());
        return 0;
    }

    // Runs on a worker thread (SetupForm).
    public static bool Install()
    {
        CheckNaps2NotRunning();
        Log("Copia dei file in " + InstallDir + " ...");
        Directory.CreateDirectory(InstallDir);
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
        using (var zip = new ZipArchive(s))
        {
            foreach (var e in zip.Entries)
            {
                string path = Path.Combine(InstallDir, e.FullName.Replace('/', '\\'));
                if (e.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                e.ExtractToFile(path, true);
            }
        }
        var data = Directory.CreateDirectory(Naps2Data);
        var acl = data.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        data.SetAccessControl(acl);
        Log("Cartella delle impostazioni di NAPS2: " + Naps2Data);

        Log("Installazione del driver Canon (ScanGear CS) ...");
        int rc = Run(Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
            "/add-driver \"" + Path.Combine(InstallDir, @"driver\CNQ4200.INF") + "\" /install");
        // 259: no connected device to install it on (scanner unplugged) or already up to date; 3010: reboot needed.
        if (rc != 0 && rc != 259 && rc != 3010)
            throw new Exception("pnputil non è riuscito a installare il driver (codice " + rc + ").");
        if (rc == 3010)
            Log("Windows chiede un riavvio per completare l'installazione del driver.");

        bool ok = true;
        Log("Correzione della lampada ...");
        try
        {
            if (!InstallProxy())
                Log("Il driver dello scanner non è ancora installato: collega lo scanner e aspetta che Windows lo " +
                    "configuri. Al primo avvio di CanoScan 4200F ti verrà proposto di applicare la correzione.");
        }
        catch (Exception e)
        {
            Log("ATTENZIONE: " + e.Message);
            ok = false;
        }

        Log("Collegamenti e voce in Impostazioni > App ...");
        string launcher = Path.Combine(InstallDir, LauncherName);
        CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), ShortcutName), launcher);
        CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), ShortcutName), launcher);
        using (var k = Registry.LocalMachine.CreateSubKey(UninstallKey))
        {
            k.SetValue("DisplayName", "CanoScan 4200F (ScanGear CS e NAPS2)");
            k.SetValue("DisplayVersion", "1.0");
            k.SetValue("DisplayIcon", launcher);
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", "\"" + Path.Combine(InstallDir, UninstallerName) + "\" /uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)(DirSize(InstallDir) / 1024), RegistryValueKind.DWord);
        }
        return ok;
    }

    // Puts the proxy in place of the vendor CNQL3203.DLL. Returns false when the driver's System32 files
    // are not there yet (the scanner has never been connected).
    static bool InstallProxy()
    {
        string src = Path.Combine(InstallDir, "proxy");
        string proxy = Path.Combine(src, "CNQL3203.DLL");
        if (!File.Exists(Lld))
            return false;
        string proxyHash = Sha256(proxy);
        StopSti();
        try
        {
            string cur = Sha256(Lld);
            bool fresh = cur == VendorHash;
            if (fresh)
                File.Copy(Lld, LldOrig, true);
            else if (cur != proxyHash && !IsProxy(Lld))
                throw new Exception("System32\\CNQL3203.DLL non è la versione Canon 8.6.2.0a per cui è scritta la " +
                    "correzione: correzione della lampada non applicata.");
            if (!File.Exists(LldOrig) || Sha256(LldOrig) != VendorHash)
                throw new Exception("Manca la copia della DLL Canon originale (System32\\CNQL3203_orig.dll).");
            if (cur != proxyHash)
            {
                File.Copy(proxy, Lld, true);
                Log("Proxy della lampada installato (originale salvata come CNQL3203_orig.dll).");
            }
            else
                Log("Proxy della lampada già installato.");
            if (File.Exists(Ini) && !File.Exists(Ini + ".preproxy"))
                File.Copy(Ini, Ini + ".preproxy");
            File.Copy(Path.Combine(src, "CNQL3203.ini"), Ini, true);
            if (fresh)
            {
                // A calibration cached without the proxy is wrong: make the next scan calibrate again.
                string cal = Path.Combine(Path.GetTempPath(), "CNQL3203.cal");
                if (File.Exists(cal))
                    File.Move(cal, cal + ".preproxy-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            }
        }
        finally
        {
            StartSti();
        }
        return true;
    }

    static int Repair()
    {
        var text = new StringBuilder();
        Log = s => text.AppendLine(s);
        try
        {
            CheckNaps2NotRunning();
            if (!InstallProxy())
                Log("Il driver dello scanner non è ancora installato: collega lo scanner e riprova.");
        }
        catch (Exception e)
        {
            MessageBox.Show("Ripristino non riuscito:\n" + e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        MessageBox.Show(text.ToString(), Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    static int Uninstall()
    {
        if (MessageBox.Show("Verranno rimossi dal PC:\n" +
                "  •  il driver Canon del CanoScan 4200F e ScanGear CS\n" +
                "  •  la correzione della lampada\n" +
                "  •  NAPS2 e il collegamento «CanoScan 4200F»\n\n" +
                "Per usare di nuovo lo scanner servirà reinstallarli. Continuare?",
                Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return 1;
        bool naps2Settings = Directory.Exists(Naps2Data) && MessageBox.Show(
            "Eliminare anche le impostazioni e i profili di NAPS2?\n(" + Naps2Data + ")",
            Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

        var text = new StringBuilder();
        Log = s => text.AppendLine(s);
        string logPath = Path.Combine(Path.GetTempPath(), "CanoScan4200F-uninstall.log");
        bool reboot;
        try
        {
            CheckNaps2NotRunning();
            StopSti();
            try
            {
                reboot = RemoveDriver();
            }
            finally
            {
                StartSti();
            }
            RemoveUserData();
            reboot |= RemoveProgram(!naps2Settings);
        }
        catch (Exception e)
        {
            Log("ERRORE: " + e.Message);
            File.WriteAllText(logPath, text.ToString());
            MessageBox.Show("Disinstallazione non riuscita:\n" + e.Message + "\n\nDettagli: " + logPath,
                Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
        File.WriteAllText(logPath, text.ToString());
        MessageBox.Show("Disinstallazione completata." +
            (reboot ? "\n\nAlcuni file erano in uso: Windows li eliminerà al prossimo riavvio." : "") +
            "\n\nDettagli: " + logPath, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return 0;
    }

    // Removes the Canon driver package and what it copied (the x64 sections of CNQ4200.INF), plus the
    // lamp fix's files. A file that another installed driver package also lists is left in place, and
    // so is the ScanGear registry key shared by other Canon scanners. Returns true if a reboot is needed.
    static bool RemoveDriver()
    {
        bool reboot = false;
        var ours = new List<string>();
        var others = new List<string>();
        foreach (string inf in Directory.GetFiles(Path.Combine(Win, "INF"), "oem*.inf"))
        {
            string text;
            try { text = File.ReadAllText(inf, Encoding.Default); }
            catch (IOException) { continue; }
            if (text.IndexOf("CNQ4200", StringComparison.OrdinalIgnoreCase) >= 0 && text.IndexOf("Canon", StringComparison.OrdinalIgnoreCase) >= 0)
                ours.Add(Path.GetFileName(inf));
            else
                others.Add(text);
        }
        foreach (string inf in ours)
        {
            Log("Rimozione del pacchetto driver " + inf + " ...");
            int rc = Run(Path.Combine(Sys, "pnputil.exe"), "/delete-driver " + inf + " /uninstall /force");
            if (rc != 0 && rc != 3010)
                throw new Exception("pnputil non è riuscito a rimuovere il driver " + inf + " (codice " + rc + ").");
            reboot |= rc == 3010;
        }
        if (ours.Count == 0)
            Log("Nessun pacchetto driver del CanoScan 4200F installato.");

        string color = Path.Combine(Sys, @"spool\drivers\color");
        var shared = new[]
        {
            Path.Combine(Sys, "CNQU86.DLL"), Lld, Path.Combine(Sys, "C3203.PLG"), Path.Combine(Sys, "C3203TA.PLG"),
            Path.Combine(Win, @"SysWOW64\UCS32P.DLL"), Path.Combine(Win, @"media\CSSAMP1.MID"),
            Path.Combine(color, "CNS32E.ICC"), Path.Combine(color, "CNS32F.ICC"), Path.Combine(color, "CNS32G.ICC"),
            Path.Combine(color, "CNZ005.ICC"),
        };
        foreach (string f in shared)
        {
            string name = Path.GetFileName(f);
            if (others.Any(t => t.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0))
                Log("Lasciato " + f + ": lo usa anche un altro driver.");
            else
                reboot |= DeleteFile(f);
        }
        foreach (string f in new[] { LldOrig, Ini, Ini + ".preproxy" })
            reboot |= DeleteFile(f);
        reboot |= DeleteDir(Path.Combine(Win, @"twain_32\CNQ4200"));

        bool otherScanGear = others.Any(t => t.IndexOf("ScanGear", StringComparison.OrdinalIgnoreCase) >= 0);
        RemoveScanGearKeys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Canon", otherScanGear);
        RemoveScanGearKeys(Registry.CurrentUser, @"Software\Canon", otherScanGear);
        return reboot;
    }

    static void RemoveScanGearKeys(RegistryKey root, string canon, bool keepShared)
    {
        string scanGear = canon + @"\ScanGear";
        root.DeleteSubKeyTree(keepShared ? scanGear + @"\8.6\Devices\CNQ4200" : scanGear, false);
        foreach (string key in new[] { scanGear + @"\8.6\Devices", scanGear + @"\8.6", scanGear, canon })
        {
            using (var k = root.OpenSubKey(key))
                if (k == null || k.SubKeyCount > 0 || k.ValueCount > 0)
                    continue;
            root.DeleteSubKey(key, false);
        }
        Log("Chiavi di registro di ScanGear rimosse da " + root.Name + "\\" + canon + ".");
    }

    // ScanGear's temporary files and calibration cache, the driver's debug logs.
    static void RemoveUserData()
    {
        string canon = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Canon");
        if (Directory.Exists(canon))
        {
            foreach (string f in Directory.GetFiles(canon, "SCGRD323.*"))
                DeleteFile(f);
            if (!Directory.EnumerateFileSystemEntries(canon).Any())
                Directory.Delete(canon);
        }
        foreach (string f in Directory.GetFiles(Path.GetTempPath(), "CNQL3203.cal*"))
            DeleteFile(f);
        DeleteDir(@"C:\AC301 Debug");
    }

    // Shortcuts, the Settings > Apps entry and InstallDir, except NAPS2's settings (InstallDir\Data)
    // when keepSettings. Returns true if a reboot is needed.
    static bool RemoveProgram(bool keepSettings)
    {
        DeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), ShortcutName));
        DeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), ShortcutName));
        Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
        if (!Directory.Exists(InstallDir))
            return false;
        bool reboot = false;
        string self = Path.GetFullPath(Application.ExecutablePath);
        foreach (string dir in Directory.GetDirectories(InstallDir))
            if (!(keepSettings && string.Equals(dir, Naps2Data, StringComparison.OrdinalIgnoreCase)))
                reboot |= DeleteDir(dir);
        foreach (string f in Directory.GetFiles(InstallDir))
            if (!string.Equals(f, self, StringComparison.OrdinalIgnoreCase))
                reboot |= DeleteFile(f);
        if (keepSettings && Directory.Exists(Naps2Data))
            Log("Impostazioni di NAPS2 conservate in " + Naps2Data);
        if (self.StartsWith(InstallDir + "\\", StringComparison.OrdinalIgnoreCase))
        {
            // Uninstall.exe runs from InstallDir: delete it, and the folder if empty, once this process has exited.
            Process.Start(new ProcessStartInfo("cmd.exe",
                "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + self + "\" & rd \"" + InstallDir + "\"")
                { CreateNoWindow = true, UseShellExecute = false });
        }
        else if (!Directory.EnumerateFileSystemEntries(InstallDir).Any())
            Directory.Delete(InstallDir);
        return reboot;
    }

    const int MOVEFILE_DELAY_UNTIL_REBOOT = 4;

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool MoveFileEx(string existing, string target, int flags);

    // Returns true when the file is in use and will be deleted at the next restart instead.
    static bool DeleteFile(string path)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            Log("Eliminato " + path);
            return false;
        }
        catch (Exception e)
        {
            if (!(e is IOException || e is UnauthorizedAccessException) || !MoveFileEx(path, null, MOVEFILE_DELAY_UNTIL_REBOOT))
                throw;
            Log("In uso, verrà eliminato al riavvio: " + path);
            return true;
        }
    }

    static bool DeleteDir(string dir)
    {
        if (!Directory.Exists(dir))
            return false;
        bool reboot = false;
        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            reboot |= DeleteFile(f);
        // Deepest folders first, so that each is empty when its turn comes.
        var dirs = Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList();
        dirs.Add(dir);
        foreach (string d in dirs)
            reboot |= DeleteEmptyDir(d, !reboot);
        Log("Eliminata " + dir);
        return reboot;
    }

    // A folder just emptied can stay in use for a moment (Explorer, the search indexer, the antivirus):
    // retry for a few seconds, then leave it to the next restart. Returns true in that case.
    static bool DeleteEmptyDir(string dir, bool retry)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(dir);
                return false;
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is UnauthorizedAccessException))
                    throw;
                if (retry && attempt < 10)
                {
                    Thread.Sleep(500);
                    continue;
                }
                if (!MoveFileEx(dir, null, MOVEFILE_DELAY_UNTIL_REBOOT))
                    throw;
                Log("In uso, verrà eliminata al riavvio: " + dir);
                return true;
            }
        }
    }

    // NAPS2's TWAIN worker keeps CNQL3203.DLL loaded, and its files in InstallDir are in use.
    static void CheckNaps2NotRunning()
    {
        foreach (string name in new[] { "NAPS2", "NAPS2.Worker" })
            if (Process.GetProcessesByName(name).Length > 0)
                throw new Exception("NAPS2 è aperto: chiudilo e riprova.");
    }

    static bool IsProxy(string path)
    {
        return (FileVersionInfo.GetVersionInfo(path).FileDescription ?? "").Contains("lamp proxy");
    }

    static void StopSti()
    {
        using (var sc = new ServiceController("stisvc"))
        {
            if (sc.Status == ServiceControllerStatus.Stopped)
                return;
            sc.Stop(); // also stops the services that depend on it
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
        }
    }

    static void StartSti()
    {
        try
        {
            using (var sc = new ServiceController("stisvc"))
                if (sc.Status == ServiceControllerStatus.Stopped)
                    sc.Start();
        }
        catch (Exception e)
        {
            Log("Impossibile riavviare il servizio Acquisizione immagini di Windows: " + e.Message);
        }
    }

    static int Run(string exe, string args)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage),
        };
        using (var p = Process.Start(psi))
        {
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            foreach (string line in output.Split('\n'))
                if (line.Trim().Length > 0)
                    Log("  " + line.TrimEnd());
            return p.ExitCode;
        }
    }

    static void CreateShortcut(string lnk, string target)
    {
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        object shell = Activator.CreateInstance(shellType);
        object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
        Type t = sc.GetType();
        t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
        t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
        t.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "Scansioni con il CanoScan 4200F (NAPS2 e ScanGear CS)" });
        t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
    }

    static string Sha256(string path)
    {
        using (var s = File.OpenRead(path))
        using (var h = SHA256.Create())
            return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "");
    }

    static long DirSize(string dir)
    {
        long n = 0;
        foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            n += new FileInfo(f).Length;
        return n;
    }
}

class SetupForm : Form
{
    readonly TextBox output = new TextBox
    {
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
        Font = new Font("Consolas", 9f), BackColor = SystemColors.Window,
    };
    readonly Button button = new Button { Text = "Installa", AutoSize = true, Padding = new Padding(12, 2, 12, 2) };
    bool working, done;

    public SetupForm()
    {
        // Sizes are in 96-dpi units and scaled to the screen on ResumeLayout (the process is DPI aware).
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        Text = Setup.Title + " - installazione";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(640, 440);
        MinimumSize = new Size(520, 360);
        StartPosition = FormStartPosition.CenterScreen;

        var intro = new Label
        {
            AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 8),
            Text = "Verranno installati:\n" +
                "  •  il driver Canon ScanGear CS 8.6.2.0a\n" +
                "  •  la correzione della lampada per le scansioni dal piano\n" +
                "  •  NAPS2 8.6.0\n" +
                "  •  il collegamento «CanoScan 4200F» nel menu Start e sul desktop\n\n" +
                "Cartella: " + Setup.InstallDir,
        };
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Bottom, Padding = new Padding(0, 8, 0, 0),
        };
        buttons.Controls.Add(button);
        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
        // Docking runs from the last control added to the first, so the log fills what Top and Bottom leave.
        body.Controls.Add(output);
        body.Controls.Add(intro);
        body.Controls.Add(buttons);
        Controls.Add(body);
        AcceptButton = button;
        ResumeLayout(false);
        PerformLayout();

        Setup.Log = s => BeginInvoke(new Action(() => output.AppendText(s + "\r\n")));
        button.Click += (s, e) =>
        {
            if (done) { Close(); return; }
            working = true;
            button.Enabled = false;
            new Thread(Work) { IsBackground = true }.Start();
        };
        FormClosing += (s, e) => e.Cancel = working;
    }

    void Work()
    {
        bool ok;
        try
        {
            ok = Setup.Install();
            Setup.Log(ok ? "\r\nInstallazione completata. Apri «CanoScan 4200F» dal menu Start o dal desktop."
                         : "\r\nInstallazione completata con avvisi (vedi sopra).");
        }
        catch (Exception e)
        {
            ok = false;
            Setup.Log("\r\nERRORE: " + e.Message);
        }
        BeginInvoke(new Action(() =>
        {
            working = false;
            done = true;
            button.Text = "Chiudi";
            button.Enabled = true;
        }));
    }
}
