using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ScanGearTwo.Setup
{
    /// <summary>
    /// ScanGearTwo-Setup.exe (with the payload) installs; the same program without it is Uninstall.exe in the
    /// install folder. Arguments: none, /uninstall, or /prova-driver DIR (only writes the driver package into DIR,
    /// signed with a certificate that nothing trusts: to look at it).
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length == 2 && args[0] == "/prova-driver")
            {
                string dir = Path.GetFullPath(args[1]);
                try
                {
                    var cert = DriverPackage.Create(dir, Installer.Version + ".0");
                    File.WriteAllText(dir + ".txt", cert.Subject + " " + cert.Thumbprint);
                    return 0;
                }
                catch (Exception e)
                {
                    File.WriteAllText(dir + ".txt", e.ToString());
                    return 1;
                }
            }
            bool uninstall = args.Length > 0 && args[0].Equals("/uninstall", StringComparison.OrdinalIgnoreCase);
            if (uninstall || !Installer.HasPayload)
                return Uninstall();
            Application.Run(new SetupForm());
            return 0;
        }

        private static int Uninstall()
        {
            if (MessageBox.Show("Verranno rimossi dal PC:\n" +
                    "  •  ScanGearTwo e ScanGearTwo Tasti\n" +
                    "  •  il driver WinUSB dello scanner e il suo certificato\n" +
                    "  •  i collegamenti nel menu Start e sul desktop\n\n" +
                    "Lo scanner tornerà al driver che Windows aveva prima, se c'è. Continuare?",
                    Installer.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return 1;
            bool userData = Directory.Exists(Installer.DataDir) && MessageBox.Show(
                "Eliminare anche impostazioni, anteprime e calibrazioni?\n(" + Installer.DataDir + ")",
                Installer.Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

            var text = new StringBuilder();
            Installer.Log = s => text.AppendLine(s);
            string logPath = Path.Combine(Path.GetTempPath(), "ScanGearTwo-disinstallazione.log");
            bool reboot;
            try
            {
                reboot = Installer.Uninstall(userData);
            }
            catch (Exception e)
            {
                text.AppendLine("ERRORE: " + e.Message);
                File.WriteAllText(logPath, text.ToString());
                MessageBox.Show("Disinstallazione non riuscita:\n" + e.Message + "\n\nDettagli: " + logPath,
                    Installer.Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
            File.WriteAllText(logPath, text.ToString());
            MessageBox.Show("ScanGearTwo è stato disinstallato." +
                (reboot ? "\n\nAlcuni file erano in uso: Windows li eliminerà al prossimo riavvio." : "") +
                "\n\nDettagli: " + logPath, Installer.Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
    }
}
