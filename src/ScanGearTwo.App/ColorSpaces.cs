using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ScanGearTwo.App
{
    /// <summary>
    /// The colour spaces of the saved files: sRGB, or Adobe RGB (1998), wider in the greens and the cyans, for prints
    /// and for editing. The rows of a scan are linear with the sRGB primaries; for Adobe RGB they are moved to its
    /// primaries and get its curve (gamma 563/256). Each file carries the profile of its space, which we write here
    /// (ICC version 2: white point, the three primaries adapted to D50, the curve).
    /// </summary>
    internal static class ColorSpaces
    {
        public const string Srgb = "srgb", AdobeRgb = "adobe";

        public const double AdobeGamma = 563.0 / 256;

        /// <summary>Linear sRGB to linear Adobe RGB, both with the D65 white.</summary>
        private static readonly double[,] ToAdobe =
        {
            { 0.7152, 0.2848, 0.0000 },
            { 0.0000, 1.0000, 0.0000 },
            { 0.0000, 0.0412, 0.9588 },
        };

        /// <summary>sRGB as seen, 16 bit, to linear 16 bit.</summary>
        public static readonly ushort[] SrgbLinear16 = new ushort[65536];

        /// <summary>Linear 16 bit to Adobe RGB as seen, 16 and 8 bit.</summary>
        public static readonly ushort[] Adobe16 = new ushort[65536];
        public static readonly byte[] Adobe8 = new byte[65536];

        static ColorSpaces()
        {
            for (int v = 0; v < 65536; v++)
            {
                SrgbLinear16[v] = Decode16(v / 65535.0);
                double a = Math.Pow(v / 65535.0, 1 / AdobeGamma);
                Adobe16[v] = (ushort)Math.Round(a * 65535);
                Adobe8[v] = (byte)Math.Round(a * 255);
            }
        }

        /// <summary>sRGB as seen (0 … 1) to linear 16 bit.</summary>
        public static ushort Decode16(double e)
        {
            double l = e <= 0.04045 ? e / 12.92 : Math.Pow((e + 0.055) / 1.055, 2.4);
            return (ushort)Math.Round(Math.Max(0, Math.Min(1, l)) * 65535);
        }

        /// <summary>One linear pixel from sRGB to Adobe RGB primaries, in place (still linear).</summary>
        public static void ToAdobeRgb(ushort[] rgb, int o)
        {
            double r = rgb[o], g = rgb[o + 1], b = rgb[o + 2];
            rgb[o] = Round(ToAdobe[0, 0] * r + ToAdobe[0, 1] * g);
            rgb[o + 2] = Round(ToAdobe[2, 1] * g + ToAdobe[2, 2] * b);
        }

        private static ushort Round(double v) => (ushort)(v <= 0 ? 0 : v >= 65535 ? 65535 : v + 0.5);

        // ---- ICC profiles ----

        private static readonly byte[][] Profiles = new byte[2][];

        /// <summary>The profile of a space, built once.</summary>
        public static byte[] Profile(string space)
        {
            int i = space == AdobeRgb ? 1 : 0;
            return Profiles[i] ?? (Profiles[i] = BuildProfile(i == 1));
        }

        /// <summary>
        /// An ICC v2 display profile: description, copyright, white point, the primaries adapted to D50 (Bradford)
        /// and one curve shared by the three channels: the sRGB curve as a table of 1024 values, or Adobe's gamma.
        /// </summary>
        private static byte[] BuildProfile(bool adobe)
        {
            double[][] primaries = adobe
                ? new[] { new[] { 0.60974, 0.31111, 0.01947 }, new[] { 0.20528, 0.62567, 0.06087 }, new[] { 0.14919, 0.06322, 0.74457 } }
                : new[] { new[] { 0.43607, 0.22249, 0.01392 }, new[] { 0.38515, 0.71687, 0.09708 }, new[] { 0.14307, 0.06061, 0.71410 } };
            string name = adobe ? "ScanGearTwo - compatibile Adobe RGB (1998)" : "ScanGearTwo - sRGB IEC61966-2.1";

            var tags = new (string Sig, byte[] Data)[]
            {
                ("desc", Description(name)),
                ("cprt", Text("Nessun copyright, uso libero")),
                ("wtpt", Xyz(0.9642, 1.0, 0.8249)),
                ("rXYZ", Xyz(primaries[0])),
                ("gXYZ", Xyz(primaries[1])),
                ("bXYZ", Xyz(primaries[2])),
                ("rTRC", adobe ? Gamma(AdobeGamma) : SrgbCurve()),
            };
            // gTRC and bTRC point at the data of rTRC.
            var ms = new MemoryStream();
            var w = new BigEndian(ms);
            int count = tags.Length + 2;
            int offset = 128 + 4 + count * 12;
            var offsets = new int[tags.Length];
            for (int i = 0; i < tags.Length; i++)
            {
                offsets[i] = offset;
                offset += (tags[i].Data.Length + 3) & ~3;
            }
            int size = offset;

            w.U32((uint)size);
            w.Bytes(new byte[4]);                         // CMM
            w.U32(0x02100000);                            // version 2.1
            w.Ascii("mntr"); w.Ascii("RGB "); w.Ascii("XYZ ");
            var now = DateTime.UtcNow;
            foreach (int v in new[] { now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second }) w.U16((ushort)v);
            w.Ascii("acsp"); w.Ascii("MSFT");
            w.U32(0); w.Bytes(new byte[4]); w.Bytes(new byte[4]);   // flags, manufacturer, model
            w.Bytes(new byte[8]);                         // attributes
            w.U32(0);                                     // perceptual
            w.Bytes(Xyz(0.9642, 1.0, 0.8249), 8, 12);     // illuminant D50
            w.Bytes(new byte[4]);                         // creator
            w.Bytes(new byte[128 - 84]);

            w.U32((uint)count);
            for (int i = 0; i < tags.Length; i++)
            {
                w.Ascii(tags[i].Sig); w.U32((uint)offsets[i]); w.U32((uint)tags[i].Data.Length);
            }
            int trc = Array.FindIndex(tags, t => t.Sig == "rTRC");
            foreach (var sig in new[] { "gTRC", "bTRC" })
            {
                w.Ascii(sig); w.U32((uint)offsets[trc]); w.U32((uint)tags[trc].Data.Length);
            }
            foreach (var t in tags)
            {
                w.Bytes(t.Data);
                w.Bytes(new byte[((t.Data.Length + 3) & ~3) - t.Data.Length]);
            }
            return ms.ToArray();
        }

        private static byte[] Description(string text)
        {
            var ms = new MemoryStream();
            var w = new BigEndian(ms);
            w.Ascii("desc"); w.U32(0);
            w.U32((uint)text.Length + 1); w.Ascii(text); w.Bytes(new byte[1]);
            w.U32(0); w.U32(0);                           // no Unicode description
            w.U16(0); w.Bytes(new byte[1]); w.Bytes(new byte[67]);   // no ScriptCode
            return ms.ToArray();
        }

        private static byte[] Text(string text)
        {
            var ms = new MemoryStream();
            var w = new BigEndian(ms);
            w.Ascii("text"); w.U32(0); w.Ascii(text); w.Bytes(new byte[1]);
            return ms.ToArray();
        }

        private static byte[] Xyz(params double[] xyz)
        {
            var ms = new MemoryStream();
            var w = new BigEndian(ms);
            w.Ascii("XYZ "); w.U32(0);
            foreach (double v in xyz) w.U32((uint)(int)Math.Round(v * 65536));
            return ms.ToArray();
        }

        private static byte[] Gamma(double gamma)
        {
            var ms = new MemoryStream();
            var w = new BigEndian(ms);
            w.Ascii("curv"); w.U32(0); w.U32(1); w.U16((ushort)Math.Round(gamma * 256));
            return ms.ToArray();
        }

        private static byte[] SrgbCurve()
        {
            const int n = 1024;
            var ms = new MemoryStream();
            var w = new BigEndian(ms);
            w.Ascii("curv"); w.U32(0); w.U32(n);
            for (int i = 0; i < n; i++) w.U16(Decode16(i / (double)(n - 1)));
            return ms.ToArray();
        }

        private sealed class BigEndian
        {
            private readonly Stream _s;
            public BigEndian(Stream s) => _s = s;
            public void U32(uint v) { _s.WriteByte((byte)(v >> 24)); _s.WriteByte((byte)(v >> 16)); _s.WriteByte((byte)(v >> 8)); _s.WriteByte((byte)v); }
            public void U16(ushort v) { _s.WriteByte((byte)(v >> 8)); _s.WriteByte((byte)v); }
            public void Ascii(string s) { var b = Encoding.ASCII.GetBytes(s); _s.Write(b, 0, b.Length); }
            public void Bytes(byte[] b) => _s.Write(b, 0, b.Length);
            public void Bytes(byte[] b, int offset, int count) => _s.Write(b, offset, count);
        }

        // ---- The profile put in PNG and JPEG files as the encoders of Windows wrote them ----

        /// <summary>
        /// A PNG with an iCCP chunk after IHDR (the profile compressed with zlib) instead of the colour chunks of the
        /// encoder, or a JPEG with an APP2 ICC_PROFILE
        /// segment after the first APP0 (or after SOI).
        /// </summary>
        public static byte[] Embed(byte[] file, byte[] profile, bool png)
        {
            var ms = new MemoryStream();
            if (png)
            {
                int ihdrEnd = 8 + 8 + 13 + 4;
                ms.Write(file, 0, ihdrEnd);
                var data = new MemoryStream();
                var name = Encoding.ASCII.GetBytes("ICC profile");
                data.Write(name, 0, name.Length);
                data.WriteByte(0);
                data.WriteByte(0);   // deflate
                var z = Zlib(profile);
                data.Write(z, 0, z.Length);
                Chunk(ms, "iCCP", data.ToArray());
                // The encoder's own colour chunks (sRGB, gAMA, cHRM) would contradict the profile: left out.
                for (int i = ihdrEnd; i + 12 <= file.Length;)
                {
                    int n = file[i] << 24 | file[i + 1] << 16 | file[i + 2] << 8 | file[i + 3];
                    string type = Encoding.ASCII.GetString(file, i + 4, 4);
                    if (type != "sRGB" && type != "gAMA" && type != "cHRM") ms.Write(file, i, n + 12);
                    i += n + 12;
                }
                return ms.ToArray();
            }
            int at = 2;
            if (file[2] == 0xFF && file[3] == 0xE0) at = 4 + (file[4] << 8 | file[5]);
            ms.Write(file, 0, at);
            var head = Encoding.ASCII.GetBytes("ICC_PROFILE\0");
            int length = 2 + head.Length + 2 + profile.Length;
            if (length > 0xFFFF) throw new InvalidOperationException("Profilo colore troppo grande per un JPEG.");
            ms.WriteByte(0xFF); ms.WriteByte(0xE2); ms.WriteByte((byte)(length >> 8)); ms.WriteByte((byte)length);
            ms.Write(head, 0, head.Length);
            ms.WriteByte(1); ms.WriteByte(1);   // part 1 of 1
            ms.Write(profile, 0, profile.Length);
            ms.Write(file, at, file.Length - at);
            return ms.ToArray();
        }

        private static void Chunk(Stream s, string type, byte[] data)
        {
            var t = Encoding.ASCII.GetBytes(type);
            s.WriteByte((byte)(data.Length >> 24)); s.WriteByte((byte)(data.Length >> 16)); s.WriteByte((byte)(data.Length >> 8)); s.WriteByte((byte)data.Length);
            s.Write(t, 0, 4);
            s.Write(data, 0, data.Length);
            uint crc = Crc32(Crc32(0xFFFFFFFF, t), data) ^ 0xFFFFFFFF;
            s.WriteByte((byte)(crc >> 24)); s.WriteByte((byte)(crc >> 16)); s.WriteByte((byte)(crc >> 8)); s.WriteByte((byte)crc);
        }

        private static uint[] _crcTable;

        private static uint Crc32(uint crc, byte[] data)
        {
            if (_crcTable == null)
            {
                var table = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    uint c = n;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                    table[n] = c;
                }
                _crcTable = table;
            }
            foreach (byte b in data) crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        /// <summary>zlib: the deflate stream of .NET between the two-byte header and the Adler-32 sum.</summary>
        private static byte[] Zlib(byte[] data)
        {
            var ms = new MemoryStream();
            ms.WriteByte(0x78); ms.WriteByte(0x9C);
            using (var d = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true)) d.Write(data, 0, data.Length);
            uint a = 1, b = 0;
            foreach (byte x in data)
            {
                a = (a + x) % 65521;
                b = (b + a) % 65521;
            }
            uint adler = b << 16 | a;
            ms.WriteByte((byte)(adler >> 24)); ms.WriteByte((byte)(adler >> 16)); ms.WriteByte((byte)(adler >> 8)); ms.WriteByte((byte)adler);
            return ms.ToArray();
        }
    }
}
