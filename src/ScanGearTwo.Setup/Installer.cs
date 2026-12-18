using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace ScanGearTwo.Setup
{
    /// <summary>
    /// What the installer puts on the PC and takes away again: the app in Program Files\ScanGearTwo (from payload.zip,
    /// embedded by build.ps1), Canon's CNQL3203.DLL beside it (<see cref="CanonPackage"/>), WinUSB for the scanner
    /// (<see cref="DriverPackage"/>), the Start menu and desktop shortcuts, the entry in Settings &gt; Apps and, if asked,
    /// ScanGearTwo Tasti at Windows start.
    /// </summary>
    internal static class Installer
    {
        public const string Title = "ScanGearTwo";
        public const string AppExe = "ScanGearTwo.exe", TastiExe = "ScanGearTwo.Tasti.exe", UninstallerExe = "Uninstall.exe";
        private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\ScanGearTwo";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "ScanGearTwo Tasti";
        private const string ShortcutName = "ScanGearTwo.lnk";
        private const string OldFixKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\CanoScan4200F";

        // The names of ScanGearTwo.Device.ScannerHandover and of Tasti's single instance.
        private const string AppMutex = @"Local\ScanGearTwo.App", TastiMutex = @"Local\ScanGearTwo.Tasti", TastiQuit = @"Local\ScanGearTwo.TastiQuit";

        public static readonly string InstallDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ScanGearTwo");
        public static readonly string DataDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScanGearTwo");
        private static readonly string DriverDir = Path.Combine(InstallDir, "Driver");
        private static readonly string Pnputil = Path.Combine(Environment.SystemDirectory, "pnputil.exe");

        public static string Version => Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        public static Action<string> Log = s => { };

        public static bool HasPayload => Assembly.GetExecutingAssembly().GetManifestResourceInfo("payload.zip") != null;

        /// <summary>Whether Canon's DLL is already beside an installed app (a reinstall needs no package then).</summary>
        public static bool HasCanonDll
        {
            get
            {
                string path = Path.Combine(InstallDir, CanonPackage.DllName);
                return File.Exists(path) && CanonPackage.Hash(File.ReadAllBytes(path)) == CanonPackage.DllHash;
            }
        }

        public static bool TastiAutoStart
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key?.GetValue(RunName) is string;
            }
        }

        /// <summary>Runs on a worker thread. <paramref name="canonDll"/> is null when the installed one stays.</summary>
        public static void Install(byte[] canonDll, bool desktop, bool tasti)
        {
            if (Environment.OSVersion.Version.Major < 10 || !Environment.Is64BitOperatingSystem)
                throw new InvalidOperationException("Questo installer è per Windows 10 e 11 a 64 bit.");
            bool tastiWasRunning = StopRunning();

            Log("Copia dei file in " + InstallDir + " …");
            if (Directory.Exists(InstallDir))
                foreach (string entry in Directory.GetFileSystemEntries(InstallDir))
                {
                    // An update replaces the program; the driver package and Canon's DLL stay until replaced below.
                    string name = Path.GetFileName(entry);
                    if (name.Equals("Driver", StringComparison.OrdinalIgnoreCase) || name.Equals(CanonPackage.DllName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (Directory.Exists(entry)) Files.DeleteDir(entry);
                    else Files.Delete(entry);
                }
            Directory.CreateDirectory(InstallDir);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(s))
                foreach (var e in zip.Entries)
                {
                    string path = Path.Combine(InstallDir, e.FullName.Replace('/', '\\'));
                    if (e.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    e.ExtractToFile(path, true);
                }
            if (canonDll != null)
            {
                File.WriteAllBytes(Path.Combine(InstallDir, CanonPackage.DllName), canonDll);
                Log(CanonPackage.DllName + " presa dal pacchetto Canon.");
            }

            InstallDriver();

            Log("Collegamenti e voce in Impostazioni > App …");
            string app = Path.Combine(InstallDir, AppExe);
            Files.Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), ShortcutName), app);
            string desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), ShortcutName);
            if (desktop) Files.Shortcut(desktopLink, app);
            else Files.Delete(desktopLink);
            using (var k = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "ScanGearTwo (CanoScan 4200F)");
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "ScanGearTwo");
                k.SetValue("DisplayIcon", app);
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + Path.Combine(InstallDir, UninstallerExe) + "\" /uninstall");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(Files.Size(InstallDir) / 1024), RegistryValueKind.DWord);
            }

            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (tasti) key.SetValue(RunName, "\"" + Path.Combine(InstallDir, TastiExe) + "\"");
                else key.DeleteValue(RunName, false);
            }
            Log(tasti ? "ScanGearTwo Tasti si avvierà con Windows." : "ScanGearTwo Tasti non si avvia con Windows (si attiva dalle Impostazioni dell'app).");
            if (tasti || tastiWasRunning)
                StartAsUser(Path.Combine(InstallDir, TastiExe));

            using (var k = Registry.LocalMachine.OpenSubKey(OldFixKey))
                if (k != null)
                    Log("\r\nÈ installato anche «CanoScan 4200F» (driver Canon, NAPS2 e correzione della lampada). Con il driver WinUSB " +
                        "NAPS2 non vede lo scanner: se non lo usi più, disinstallalo da Impostazioni > App.");
        }

        /// <summary>
        /// WinUSB on the scanner. A package of ours that every known instance of the scanner already uses is kept;
        /// otherwise the old ones go and a new one is made, trusted and installed.
        /// </summary>
        private static void InstallDriver()
        {
            var ours = DriverPackage.Installed();
            var used = DeviceInfs();
            if (ours.Count > 0 && used.Count > 0 && used.All(inf => ours.Contains(inf, StringComparer.OrdinalIgnoreCase)))
            {
                Log("Driver WinUSB di ScanGearTwo già installato (" + string.Join(", ", ours) + ").");
                return;
            }
            RemoveDriver();
            Log("Driver WinUSB per lo scanner: pacchetto e certificato creati su questo PC …");
            var cert = DriverPackage.Create(DriverDir, Version + ".0");
            DriverPackage.Trust(cert);
            Log("  certificato " + cert.Thumbprint + " tra le autorità radice e gli editori attendibili del computer");
            int rc = Files.Run(Pnputil, "/add-driver \"" + Path.Combine(DriverDir, DriverPackage.InfName) + "\" /install");
            // 259: no device it is better for (scanner never connected, or another driver ranks higher); 3010: restart needed.
            if (rc != 0 && rc != 259 && rc != 3010)
                throw new InvalidOperationException("pnputil non è riuscito a installare il driver (codice " + rc + ").");
            if (rc == 3010) Log("Windows chiede un riavvio per completare l'installazione del driver.");
            ours = DriverPackage.Installed();
            used = DeviceInfs();
            if (used.Count == 0)
                Log("Lo scanner non è mai stato collegato a questo PC: il driver si attiverà quando lo colleghi.");
            else if (used.All(inf => ours.Contains(inf, StringComparer.OrdinalIgnoreCase)))
                Log("Lo scanner usa ora il driver WinUSB di ScanGearTwo.");
            else
                Log("ATTENZIONE: lo scanner usa ancora un altro driver (" + string.Join(", ", used) + "). Collegalo e riprova, " +
                    "oppure scegli «CanoScan 4200F (ScanGearTwo)» in Gestione dispositivi > Aggiorna driver.");
        }

        /// <summary>The INF (oemNN.inf) each instance of the scanner known to Windows is installed with, plugged in or not.</summary>
        private static List<string> DeviceInfs()
        {
            var infs = new List<string>();
            using (var device = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\USB\VID_04A9&PID_221B"))
            {
                if (device == null) return infs;
                foreach (string instance in device.GetSubKeyNames())
                    using (var k = device.OpenSubKey(instance))
                    {
                        if (!(k?.GetValue("Driver") is string driver)) continue;
                        using (var c = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driver))
                            if (c?.GetValue("InfPath") is string inf) infs.Add(inf);
                    }
            }
            return infs;
        }

        /// <summary>Our driver packages and their certificates. The scanner falls back to whatever other driver Windows has for it.</summary>
        private static bool RemoveDriver()
        {
            bool reboot = false;
            foreach (string inf in DriverPackage.Installed())
            {
                Log("Rimozione del pacchetto driver " + inf + " …");
                int rc = Files.Run(Pnputil, "/delete-driver " + inf + " /uninstall /force");
                if (rc != 0 && rc != 3010)
                    throw new InvalidOperationException("pnputil non è riuscito a rimuovere il driver " + inf + " (codice " + rc + ").");
                reboot |= rc == 3010;
            }
            int certs = DriverPackage.Distrust();
            if (certs > 0) Log("Certificati del driver tolti: " + certs + ".");
            return reboot;
        }

        /// <summary>Runs on a worker thread. Returns true when a restart is needed to finish.</summary>
        public static bool Uninstall(bool userData)
        {
            StopRunning();
            bool reboot = RemoveDriver();
            var others = DeviceInfs();
            if (others.Count > 0) Log("Lo scanner ora usa: " + string.Join(", ", others) + ".");

            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
                if (key?.GetValue(RunName) is string)
                {
                    key.DeleteValue(RunName, false);
                    Log("ScanGearTwo Tasti tolto dall'avvio di Windows.");
                }
            Files.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), ShortcutName));
            Files.Delete(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), ShortcutName));
            Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);

            if (userData && Directory.Exists(DataDir))
                reboot |= Files.DeleteDir(DataDir);
            else if (Directory.Exists(DataDir))
                Log("Impostazioni e calibrazioni conservate in " + DataDir);

            if (Directory.Exists(InstallDir))
            {
                string self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
                foreach (string dir in Directory.GetDirectories(InstallDir))
                    reboot |= Files.DeleteDir(dir);
                foreach (string f in Directory.GetFiles(InstallDir))
                    if (!string.Equals(f, self, StringComparison.OrdinalIgnoreCase))
                        reboot |= Files.Delete(f);
                if (self.StartsWith(InstallDir + "\\", StringComparison.OrdinalIgnoreCase))
                    // Uninstall.exe runs from InstallDir: it goes, with the folder, once this process has ended.
                    Process.Start(new ProcessStartInfo("cmd.exe",
                        "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + self + "\" & rd \"" + InstallDir + "\"")
                        { CreateNoWindow = true, UseShellExecute = false });
                else if (!Directory.EnumerateFileSystemEntries(InstallDir).Any())
                    Directory.Delete(InstallDir);
            }
            return reboot;
        }

        /// <summary>
        /// Closes ScanGearTwo Tasti (its quit event) and stops if the app or sg2 is open: their files are in use and
        /// they hold the scanner. Returns whether Tasti was running.
        /// </summary>
        private static bool StopRunning()
        {
            if (Exists(AppMutex))
                throw new InvalidOperationException("ScanGearTwo è aperto: chiudilo e riprova.");
            if (Process.GetProcessesByName("sg2").Length > 0)
                throw new InvalidOperationException("sg2 è in esecuzione: aspetta che finisca e riprova.");
            if (!Exists(TastiMutex)) return false;
            Log("Chiusura di ScanGearTwo Tasti …");
            if (EventWaitHandle.TryOpenExisting(TastiQuit, out var quit))
                using (quit) quit.Set();
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(TastiExe)).Length > 0)
            {
                if (DateTime.UtcNow > deadline)
                    throw new InvalidOperationException("ScanGearTwo Tasti non si chiude: chiudilo dall'icona accanto all'orologio e riprova.");
                Thread.Sleep(200);
            }
            return true;
        }

        /// <summary>Whether a named mutex exists; one this process may not open exists too.</summary>
        private static bool Exists(string mutex)
        {
            try
            {
                if (!Mutex.TryOpenExisting(mutex, out var m)) return false;
                m.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }

        /// <summary>Starts a program as the user, not as administrator: through Explorer, which runs unelevated.</summary>
        public static void StartAsUser(string exe)
        {
            try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "\"" + exe + "\"")); }
            catch (System.ComponentModel.Win32Exception e) { Log("Non riesco ad avviare " + Path.GetFileName(exe) + ": " + e.Message); }
        }
    }

    /// <summary>Files, folders, shortcuts and programs, with what was done in the log.</summary>
    internal static class Files
    {
        private const int MOVEFILE_DELAY_UNTIL_REBOOT = 4;

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileEx(string existing, string target, int flags);

        /// <summary>Returns true when the file is in use and will be deleted at the next restart instead.</summary>
        public static bool Delete(string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                return false;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                if (!MoveFileEx(path, null, MOVEFILE_DELAY_UNTIL_REBOOT)) throw;
                Installer.Log("In uso, verrà eliminato al riavvio: " + path);
                return true;
            }
        }

        public static bool DeleteDir(string dir)
        {
            if (!Directory.Exists(dir)) return false;
            bool reboot = false;
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                reboot |= Delete(f);
            // Deepest folders first, so that each is empty when its turn comes.
            var dirs = Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length).ToList();
            dirs.Add(dir);
            foreach (string d in dirs)
                reboot |= DeleteEmptyDir(d, !reboot);
            Installer.Log("Eliminata " + dir);
            return reboot;
        }

        /// <summary>
        /// A folder just emptied can stay in use for a moment (Explorer, the search indexer, the antivirus): retried
        /// for a few seconds, then left to the next restart. Returns true in that case.
        /// </summary>
        private static bool DeleteEmptyDir(string dir, bool retry)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    Directory.Delete(dir);
                    return false;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (retry && attempt < 10)
                    {
                        Thread.Sleep(500);
                        continue;
                    }
                    if (!MoveFileEx(dir, null, MOVEFILE_DELAY_UNTIL_REBOOT)) throw;
                    Installer.Log("In uso, verrà eliminata al riavvio: " + dir);
                    return true;
                }
            }
        }

        public static long Size(string dir) =>
            Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

        /// <summary>Runs a console program, its output in the log; returns its exit code.</summary>
        public static int Run(string exe, string args)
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
                        Installer.Log("  " + line.TrimEnd());
                return p.ExitCode;
            }
        }

        public static void Shortcut(string lnk, string target)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object sc = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            Type t = sc.GetType();
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc, new object[] { Path.GetDirectoryName(target) });
            t.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { "Scansioni con il CanoScan 4200F" });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }
    }
}
