using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace ScanGearTwo.Setup
{
    /// <summary>
    /// CNQL3203.DLL from Canon's driver package (ScanGear CS 8.6.2.0a x64, 4200fvst648620a_64*.exe), which the user
    /// downloads from Canon: ScanGearTwo reads its tables and firmware at run time, and Canon's files cannot be handed
    /// out with it. The package is a zip with an exe stub, holding SetupSG.exe, again a zip, holding CNQ_X64\CNQL3203.DLL;
    /// nothing in it is run.
    /// </summary>
    internal static class CanonPackage
    {
        public const string DllName = "CNQL3203.DLL";

        /// <summary>sha256 of the x64 CNQL3203.DLL of ScanGear CS 8.6.2.0a, the one CanonTables is written for.</summary>
        public const string DllHash = "4A432373B13C87488E3B4791EE29515FDA735334B5A8C98E6A031763E20FC49B";

        /// <summary>Canon's packages in the usual places (Downloads, desktop, documents), newest first.</summary>
        public static List<string> Candidates()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dirs = new[]
            {
                Path.Combine(home, "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            var found = new List<FileInfo>();
            foreach (string dir in dirs.Where(Directory.Exists))
            {
                try { found.AddRange(new DirectoryInfo(dir).GetFiles("4200fvst*64*.exe")); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            }
            return found.OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).Distinct().ToList();
        }

        /// <summary>
        /// The DLL from the package, from SetupSG.exe, or the DLL itself. Throws <see cref="InvalidDataException"/>
        /// with a message for the user when the file is not it.
        /// </summary>
        public static byte[] ReadDll(string path)
        {
            byte[] dll;
            if (string.Equals(Path.GetFileName(path), DllName, StringComparison.OrdinalIgnoreCase))
                dll = File.ReadAllBytes(path);
            else
            {
                try
                {
                    using (var file = File.OpenRead(path))
                        dll = FromZip(file, 0);
                }
                catch (InvalidDataException)
                {
                    throw new InvalidDataException("Non è il pacchetto driver Canon del CanoScan 4200F per Windows x64.");
                }
                if (dll == null)
                    throw new InvalidDataException("Nel file non c'è " + DllName + " per x64: serve il pacchetto «4200fvst648620a_64…».");
            }
            if (Hash(dll) != DllHash)
                throw new InvalidDataException(DllName + " di un'altra versione: serve ScanGear CS 8.6.2.0a per Windows x64 " +
                    "(4200fvst648620a_64…).");
            return dll;
        }

        /// <summary>CNQ_X64\CNQL3203.DLL in the zip, or in a SetupSG.exe inside it (one level down); null if missing.</summary>
        private static byte[] FromZip(Stream stream, int depth)
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
            {
                var dll = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("CNQ_X64/" + DllName, StringComparison.OrdinalIgnoreCase));
                if (dll != null) return Bytes(dll);
                var inner = zip.Entries.FirstOrDefault(e => string.Equals(e.Name, "SetupSG.exe", StringComparison.OrdinalIgnoreCase));
                if (inner == null || depth > 0) return null;
                using (var copy = new MemoryStream(Bytes(inner)))
                    return FromZip(copy, depth + 1);
            }
        }

        private static byte[] Bytes(ZipArchiveEntry entry)
        {
            using (var s = entry.Open())
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        public static string Hash(byte[] data)
        {
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(data)).Replace("-", "");
        }
    }
}
