// "CanoScan 4200F.exe": starts NAPS2 (installed next to it) with the ScanGear CS folder on PATH.
// TPM.DLL imports SCANINTF/IOP/NBS4MB/... statically and CISDS.DS loads it by full path, so those
// dependencies are only found if the DS folder is on the DLL search path; NAPS2's 32-bit TWAIN worker
// inherits it from NAPS2.exe.
// Before that it checks that System32\CNQL3203.DLL is still the lamp proxy: plugging the scanner in
// for the first time, a driver update or a reinstall puts the vendor DLL back, and the flatbed
// previews turn white past ~8 cm. It then offers to run "Uninstall.exe /repair" elevated (setup.cs
// built as the uninstaller, which can also put the proxy back from InstallDir\proxy).
// Build: build.ps1 (x64, so that System32 is not redirected to SysWOW64).
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

static class Launcher
{
    const string Title = "CanoScan 4200F";

    [STAThread]
    static void Main()
    {
        string here = AppDomain.CurrentDomain.BaseDirectory;
        string lld = Path.Combine(Environment.SystemDirectory, "CNQL3203.DLL");
        if (File.Exists(lld) && !IsProxy(lld))
            OfferRepair(here);

        string naps2 = Path.Combine(here, @"NAPS2\NAPS2.exe");
        string ds = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"twain_32\CNQ4200");
        // Not the install folder: programs NAPS2 opens (e.g. Photos for a saved scan) inherit the working
        // directory and would keep the folder in use, so the uninstaller could not remove it.
        var psi = new ProcessStartInfo(naps2)
        {
            UseShellExecute = false, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        psi.EnvironmentVariables["PATH"] = ds + ";" + psi.EnvironmentVariables["PATH"];
        try { Process.Start(psi); }
        catch (Exception e) { MessageBox.Show("Impossibile avviare NAPS2:\n" + e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    static bool IsProxy(string path)
    {
        string desc = FileVersionInfo.GetVersionInfo(path).FileDescription ?? "";
        return desc.Contains("lamp proxy");
    }

    static void OfferRepair(string here)
    {
        var answer = MessageBox.Show(
            "Il driver Canon è stato reinstallato o aggiornato e la correzione della lampada non è più attiva: " +
            "le scansioni dal piano verrebbero bianche oltre circa 8 cm.\n\n" +
            "Ripristinare la correzione adesso? Serve l'autorizzazione di amministratore.",
            Title, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (answer != DialogResult.Yes)
            return;
        var psi = new ProcessStartInfo(Path.Combine(here, "Uninstall.exe"), "/repair") { UseShellExecute = true, Verb = "runas" };
        try
        {
            using (var p = Process.Start(psi))
                p.WaitForExit();
        }
        catch (Win32Exception) { } // UAC prompt declined
    }
}
