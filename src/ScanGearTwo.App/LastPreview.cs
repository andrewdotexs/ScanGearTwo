using System;
using System.IO;
using ScanGearTwo.Device;

namespace ScanGearTwo.App
{
    /// <summary>
    /// The last preview of each mode (flatbed, negative, slide), kept in %LOCALAPPDATA%\ScanGearTwo as
    /// anteprima-&lt;mode&gt;.bin to be shown again when the window opens: the linear data as read, and for film what
    /// the holder carried and where its frames were.
    /// </summary>
    internal static class LastPreview
    {
        private const int Magic = 0x50324753;   // "SG2P"

        public const string Flatbed = "piano", Negative = "negativo", Slide = "diapositiva";

        /// <summary>The one film preview of the versions before 3/11/2026, for both film modes.</summary>
        private const string OldFilm = "pellicola";

        private static string PathOf(string mode) => Path.Combine(AppSettings.DataFolder, "anteprima-" + mode + ".bin");

        public static void Save(string mode, ushort[] linear, int width, int height, string content, (int X, int Y, int Width, int Height)[] windows)
        {
            try
            {
                Directory.CreateDirectory(AppSettings.DataFolder);
                using (var w = new BinaryWriter(File.Create(PathOf(mode))))
                {
                    w.Write(Magic);
                    w.Write(width);
                    w.Write(height);
                    w.Write(content ?? "");
                    w.Write(windows?.Length ?? -1);
                    if (windows != null)
                        foreach (var f in windows) { w.Write(f.X); w.Write(f.Y); w.Write(f.Width); w.Write(f.Height); }
                    var bytes = new byte[(long)linear.Length * 2];
                    Buffer.BlockCopy(linear, 0, bytes, 0, bytes.Length);
                    w.Write(bytes);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>
        /// The preview kept for the mode, or null if there is none (or it cannot be read). Without one of its own, a film
        /// mode takes the old shared film preview when it holds what the mode is for: slides, or a strip.
        /// </summary>
        public static (ushort[] Linear, int Width, int Height, string Content, (int X, int Y, int Width, int Height)[] Windows)? Load(string mode)
        {
            if (mode == Flatbed || File.Exists(PathOf(mode))) return Read(PathOf(mode));
            var old = Read(PathOf(OldFilm));
            return old != null && (old.Value.Content == Film.SlideContent) == (mode == Slide) ? old : null;
        }

        private static (ushort[] Linear, int Width, int Height, string Content, (int X, int Y, int Width, int Height)[] Windows)? Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != Magic) return null;
                    int width = r.ReadInt32(), height = r.ReadInt32();
                    string content = r.ReadString();
                    int count = r.ReadInt32();
                    (int, int, int, int)[] windows = null;
                    if (count >= 0)
                    {
                        windows = new (int, int, int, int)[count];
                        for (int i = 0; i < count; i++) windows[i] = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
                    }
                    long n = (long)width * height * 3;
                    if (width <= 0 || height <= 0 || n > 200_000_000) return null;
                    var bytes = r.ReadBytes((int)(n * 2));
                    if (bytes.Length != n * 2) return null;
                    var linear = new ushort[n];
                    Buffer.BlockCopy(bytes, 0, linear, 0, bytes.Length);
                    return (linear, width, height, content == "" ? null : content, windows);
                }
            }
            catch (IOException) { return null; }   // EndOfStreamException too: a file cut short
            catch (UnauthorizedAccessException) { return null; }
        }
    }
}
