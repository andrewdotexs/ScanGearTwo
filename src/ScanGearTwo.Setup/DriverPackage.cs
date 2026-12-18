using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace ScanGearTwo.Setup
{
    /// <summary>
    /// WinUSB for the CanoScan 4200F (USB 04a9:221b): an INF of our own on top of Windows' winusb.inf, with a catalog
    /// signed by a certificate made on this PC at install time, as libwdi (Zadig) does. The private key lives only in
    /// memory while it signs, so the certificate that Windows is told to trust can never sign anything else.
    /// Windows 10 and 11: the class is USBDevice and the catalog hashes are SHA-256.
    /// </summary>
    internal static class DriverPackage
    {
        public const string InfName = "scangeartwo-winusb.inf", CatName = "scangeartwo-winusb.cat";

        /// <summary>The provider written in the INF: how our package is told apart in the driver store.</summary>
        public const string Provider = "ScanGearTwo WinUSB";

        public const string CertName = "ScanGearTwo WinUSB (creato su questo PC)";

        /// <summary>
        /// Our own interface GUID. ScanGearTwo itself looks for the scanner through the USB device interface, which
        /// every USB device has, so this one is only there because WinUSB wants one.
        /// </summary>
        private const string InterfaceGuid = "{2a8804e8-8173-4994-9b1d-eee7726f0f3b}";

        private const string CodeSigning = "1.3.6.1.5.5.7.3.3", Sha256Oid = "2.16.840.1.101.3.4.2.1";

        /// <summary>
        /// Writes the INF and its signed catalog into <paramref name="dir"/>, and returns the certificate (public part
        /// only) that signed it. DriverVer is today, so the package ranks above older ones for the same scanner
        /// (Canon's of 2006, Zadig's of 2012).
        /// </summary>
        public static X509Certificate2 Create(string dir, string version)
        {
            Directory.CreateDirectory(dir);
            string inf = Path.Combine(dir, InfName), cat = Path.Combine(dir, CatName);
            File.WriteAllText(inf, Inf(DateTime.Now, version), Encoding.Unicode);
            if (File.Exists(cat)) File.Delete(cat);
            MakeCatalog(dir, inf);
            using (var rsa = new RSACng(2048))
            {
                var request = new CertificateRequest("CN=" + CertName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
                request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid(CodeSigning) }, false));
                using (var signer = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(30)))
                {
                    Sign(cat, signer);
                    return new X509Certificate2(signer.RawData);
                }
            }
        }

        private static string Inf(DateTime date, string version) =>
$@"; WinUSB for the Canon CanoScan 4200F, for ScanGearTwo. Made by the ScanGearTwo installer.
[Version]
Signature=""$Windows NT$""
Class=USBDevice
ClassGuid={{88BAE032-5A81-49f0-BC3D-A4FF138216D6}}
Provider=%Provider%
CatalogFile={CatName}
DriverVer={date:MM'/'dd'/'yyyy},{version}
PnpLockdown=1

[Manufacturer]
%Maker%=Devices,NTamd64

[Devices.NTamd64]
%Device%=Scanner_Install,USB\VID_04A9&PID_221B

[Scanner_Install]
Include=winusb.inf
Needs=WINUSB.NT

[Scanner_Install.Services]
Include=winusb.inf
Needs=WINUSB.NT.Services

[Scanner_Install.HW]
AddReg=Scanner_AddReg

[Scanner_AddReg]
HKR,,DeviceInterfaceGUIDs,0x10000,""{InterfaceGuid}""

[Strings]
Provider=""{Provider}""
Maker=""Canon""
Device=""CanoScan 4200F (ScanGearTwo)""
";

        /// <summary>
        /// The catalog, through the makecat engine in wintrust.dll (a CDF file read by CryptCATCDFOpen), the way
        /// PowerShell's New-FileCatalog does it; OSAttr says Windows 10 and later.
        /// </summary>
        private static void MakeCatalog(string dir, string inf)
        {
            string cdf = Path.Combine(dir, "catalogo.cdf");
            File.WriteAllText(cdf,
                "[CatalogHeader]\r\n" +
                "Name=" + CatName + "\r\n" +
                "ResultDir=" + dir + "\r\n" +
                "PublicVersion=0x00000001\r\n" +
                "EncodingType=0x00010001\r\n" +
                "CatalogVersion=2\r\n" +
                "HashAlgorithms=SHA256\r\n" +
                "CATATTR1=0x10010001:OSAttr:2:10.0\r\n" +
                "\r\n[CatalogFiles]\r\n" +
                "<hash>" + InfName + "=" + inf + "\r\n" +
                "<hash>" + InfName + "ATTR1=0x10010001:OSAttr:2:10.0\r\n" +
                "<hash>" + InfName + "ATTR2=0x10010001:File:" + InfName + "\r\n", Encoding.Default);
            var errors = new List<string>();
            CdfError onError = (area, error, line) => errors.Add($"{area:X}/{error:X}: {line}");
            try
            {
                IntPtr handle = CryptCATCDFOpen(cdf, onError);
                if (handle == IntPtr.Zero)
                    throw new InvalidOperationException("Catalogo del driver: CryptCATCDFOpen non riesce (" + Marshal.GetLastWin32Error() + "): "
                        + string.Join("; ", errors));
                try
                {
                    // As makecat does: the catalog's attributes, then each member with its own; each call adds what it reads.
                    IntPtr attr = IntPtr.Zero;
                    while ((attr = CryptCATCDFEnumCatAttributes(handle, attr, onError)) != IntPtr.Zero) { }
                    IntPtr tag = IntPtr.Zero;
                    while ((tag = CryptCATCDFEnumMembersByCDFTagEx(handle, tag, onError, out IntPtr member, true, IntPtr.Zero)) != IntPtr.Zero)
                    {
                        attr = IntPtr.Zero;
                        while ((attr = CryptCATCDFEnumAttributesWithCDFTag(handle, tag, member, attr, onError)) != IntPtr.Zero) { }
                    }
                }
                finally
                {
                    if (!CryptCATCDFClose(handle))
                        errors.Add("CryptCATCDFClose: " + Marshal.GetLastWin32Error());
                }
                GC.KeepAlive(onError);
            }
            finally
            {
                File.Delete(cdf);
            }
            if (errors.Count > 0 || !File.Exists(Path.Combine(dir, CatName)))
                throw new InvalidOperationException("Catalogo del driver non creato: " + string.Join("; ", errors));
        }

        /// <summary>Adds an Authenticode-style signature (SHA-256, signing time) to the catalog's PKCS #7.</summary>
        private static void Sign(string cat, X509Certificate2 signer)
        {
            var cms = new SignedCms();
            cms.Decode(File.ReadAllBytes(cat));
            var info = new CmsSigner(SubjectIdentifierType.IssuerAndSerialNumber, signer)
            {
                DigestAlgorithm = new Oid(Sha256Oid),
                IncludeOption = X509IncludeOption.EndCertOnly,
            };
            info.SignedAttributes.Add(new Pkcs9SigningTime(DateTime.UtcNow));
            cms.ComputeSignature(info, true);
            File.WriteAllBytes(cat, cms.Encode());
        }

        /// <summary>The certificate in the machine's trusted roots and trusted publishers, as Windows wants for a driver.</summary>
        public static void Trust(X509Certificate2 cert)
        {
            foreach (var name in new[] { StoreName.Root, StoreName.TrustedPublisher })
                using (var store = new X509Store(name, StoreLocation.LocalMachine))
                {
                    store.Open(OpenFlags.ReadWrite);
                    store.Add(cert);
                }
        }

        /// <summary>Removes our certificates (every one made by an install) from both stores. Returns how many.</summary>
        public static int Distrust()
        {
            int n = 0;
            foreach (var name in new[] { StoreName.Root, StoreName.TrustedPublisher })
                using (var store = new X509Store(name, StoreLocation.LocalMachine))
                {
                    store.Open(OpenFlags.ReadWrite);
                    foreach (var cert in store.Certificates.Find(X509FindType.FindBySubjectDistinguishedName, "CN=" + CertName, false))
                    {
                        store.Remove(cert);
                        n++;
                    }
                }
            return n;
        }

        /// <summary>The oemNN.inf names under which Windows keeps our package (one per install that changed it).</summary>
        public static List<string> Installed()
        {
            var found = new List<string>();
            string infDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
            foreach (string inf in Directory.GetFiles(infDir, "oem*.inf"))
            {
                string text;
                try { text = File.ReadAllText(inf); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                if (text.Contains("Provider=\"" + Provider + "\"") && text.Contains(@"USB\VID_04A9&PID_221B"))
                    found.Add(Path.GetFileName(inf));
            }
            return found;
        }

        private delegate void CdfError(uint area, uint error, [MarshalAs(UnmanagedType.LPWStr)] string line);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CryptCATCDFOpen(string path, CdfError onError);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CryptCATCDFEnumMembersByCDFTagEx(IntPtr cdf, IntPtr previousTag, CdfError onError,
            out IntPtr member, bool continueOnError, IntPtr reserved);

        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern IntPtr CryptCATCDFEnumCatAttributes(IntPtr cdf, IntPtr previous, CdfError onError);

        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern IntPtr CryptCATCDFEnumAttributesWithCDFTag(IntPtr cdf, IntPtr memberTag, IntPtr member, IntPtr previous,
            CdfError onError);

        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATCDFClose(IntPtr cdf);
    }
}
