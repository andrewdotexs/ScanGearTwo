using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// The scanner's 8051 firmware. It is Canon's and is never shipped with ScanGearTwo: it is read at run time
    /// from the Canon package, either the file CNQF3203.bin or the resource IDR_FIRMWARE / BINARY_FILES of
    /// CNQL3203.DLL.
    /// </summary>
    public sealed class Firmware
    {
        private const uint TailMagic = 0x55AA2356;
        private const int BlockSize = 512;

        private Firmware(byte[] image, string source)
        {
            if (image.Length < 8 || BitConverter.ToUInt32(image, image.Length - 8) != TailMagic)
                throw new InvalidDataException($"{source}: non è un firmware CanoScan 4200F (manca il marcatore finale).");
            Image = image;
            Source = source;
            Version = Encoding.ASCII.GetString(image, image.Length - 4, 4);
        }

        /// <summary>The image as stored by Canon, without padding.</summary>
        public byte[] Image { get; }

        /// <summary>Four ASCII characters from the end of the image, compared with what command 0x80 returns.</summary>
        public string Version { get; }

        public string Source { get; }

        /// <summary>The image padded with zeros to a multiple of 512 bytes, as it is sent to DRAM.</summary>
        public byte[] Padded()
        {
            int len = (Image.Length + BlockSize - 1) / BlockSize * BlockSize;
            var buf = new byte[len];
            Buffer.BlockCopy(Image, 0, buf, 0, Image.Length);
            return buf;
        }

        public static Firmware FromFile(string path) => new Firmware(File.ReadAllBytes(path), path);

        public static Firmware FromCanonDll(string dllPath)
        {
            IntPtr module = LoadLibraryEx(dllPath, IntPtr.Zero, LOAD_LIBRARY_AS_DATAFILE | LOAD_LIBRARY_AS_IMAGE_RESOURCE);
            if (module == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Apertura di {dllPath}");
            try
            {
                IntPtr res = FindResource(module, "IDR_FIRMWARE", "BINARY_FILES");
                if (res == IntPtr.Zero) throw new InvalidDataException($"{dllPath}: risorsa IDR_FIRMWARE non trovata.");
                int size = (int)SizeofResource(module, res);
                IntPtr data = LockResource(LoadResource(module, res));
                if (data == IntPtr.Zero || size == 0) throw new InvalidDataException($"{dllPath}: risorsa IDR_FIRMWARE vuota.");
                var image = new byte[size];
                Marshal.Copy(data, image, 0, size);
                return new Firmware(image, dllPath);
            }
            finally
            {
                FreeLibrary(module);
            }
        }

        private const uint LOAD_LIBRARY_AS_DATAFILE = 0x2;
        private const uint LOAD_LIBRARY_AS_IMAGE_RESOURCE = 0x20;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr module);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindResource(IntPtr module, string name, string type);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint SizeofResource(IntPtr module, IntPtr res);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr LoadResource(IntPtr module, IntPtr res);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LockResource(IntPtr data);
    }
}
