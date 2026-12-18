using System;
using System.IO;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Light of the film lamp across the window of the holder, relative to the white read above the holder
    /// (<see cref="Film.ReadWhite"/>). The white is read at one Y only, while inside the holder the bare light goes
    /// from 3 % below it at the top to 2 % above at the far end, more in red (2/11/2026). The map is taken once, with the holder empty, and every film
    /// scan divides by it after shading; the white is still read in every session, so the map only holds the shape.
    /// <para>
    /// One value per channel and cell of <see cref="Step"/> (1/100"), in film window coordinates (1/3200"), the mean of
    /// (raw − black) / (white − black) of the pixels in the cell. Cells over the plastic of the holder or outside the
    /// lamp stay low and are not corrected.
    /// </para>
    /// </summary>
    public sealed class FilmMap
    {
        /// <summary>Name of the map of the one holder of the 4200F.</summary>
        public const string DefaultHolder = "guida";

        private const int Magic = 0x4D324753;   // "SG2M"
        private const int Version = 2;

        /// <summary>Cell size in 1/3200": 1/100", 0.25 mm.</summary>
        public const int Step = 32;

        /// <summary>
        /// Below this the cell is not all bare light (plastic, or the edge of the opening across the cell): no
        /// correction. Bare light is 0.95–1.05; a cell half over the edge reads about 0.6, and dividing the lit pixels
        /// in it by that clipped them (2/11/2026).
        /// </summary>
        public const float MinFactor = 0.85f;

        public string Holder { get; private set; }

        /// <summary>
        /// Start position of the window the map was taken with: the map belongs to the light and the holder, not to
        /// the window, and moves with it when the window starts elsewhere. Version 1 maps were all taken at Canon's.
        /// </summary>
        public int StartY { get; private set; }
        public int StartX { get; private set; }
        public int Columns { get; private set; }
        public int Rows { get; private set; }
        public DateTime TimeUtc { get; private set; }

        /// <summary>Light per channel and cell, row by row.</summary>
        private float[][] _light;

        /// <summary>The light at a point of the window (1/3200"), bilinear between cell centres, or 0 outside the map.</summary>
        public float Light(int c, double x, double y)
        {
            double cx = x / Step - 0.5, cy = y / Step - 0.5;
            int x0 = (int)Math.Floor(cx), y0 = (int)Math.Floor(cy);
            double fx = cx - x0, fy = cy - y0;
            float At(int i, int j) => i < 0 || j < 0 || i >= Columns || j >= Rows ? 0 : _light[c][j * Columns + i];
            float a = At(x0, y0), b = At(x0 + 1, y0), d = At(x0, y0 + 1), e = At(x0 + 1, y0 + 1);
            // Next to a dark cell (plastic) the nearest cell alone, so the edge of a slot is not pulled down.
            if (Math.Min(Math.Min(a, b), Math.Min(d, e)) < MinFactor)
                return At((int)Math.Round(cx), (int)Math.Round(cy));
            return (float)((a * (1 - fx) + b * fx) * (1 - fy) + (d * (1 - fx) + e * fx) * fy);
        }

        /// <summary>Shading target of the read behind a map: light equal to the white comes out at this level.</summary>
        private const double Level = 32768;

        /// <summary>
        /// Builds the map from a read of the empty holder, shaded with the white of the same session, so every plane is
        /// compared with its own white at its own column before assembly.
        /// </summary>
        /// <param name="s">Settings of the read: X, Y and resolution place it in the window.</param>
        /// <param name="start">Start position of the window during the read.</param>
        public static FilmMap Build(string holder, RawScan raw, ScanSettings s, (int Y, int X) start, ShadingReference white, double[][] black)
        {
            var map = new FilmMap { Holder = holder, TimeUtc = DateTime.UtcNow, StartY = start.Y, StartX = start.X };
            int unit = 3200 / s.Dpi;
            map.Columns = (s.X + raw.OutputPixels * unit + Step - 1) / Step;
            map.Rows = (s.Y + LineAssembler.Height(raw) * unit + Step - 1) / Step;
            var sum = new double[3][];
            var count = new int[map.Columns * map.Rows];
            for (int c = 0; c < 3; c++) sum[c] = new double[map.Columns * map.Rows];
            LineAssembler.AssembleRows(raw, white.LineCorrector(raw, black, Level), (y, row) =>
            {
                int cy = (s.Y + y * unit) / Step;
                for (int x = 0; x < row.Length / 3; x++)
                {
                    // Columns without a white come out at zero on every channel.
                    if (row[x * 3] == 0 && row[x * 3 + 1] == 0 && row[x * 3 + 2] == 0) continue;
                    int cell = cy * map.Columns + (s.X + x * unit) / Step;
                    for (int c = 0; c < 3; c++) sum[c][cell] += row[x * 3 + c] / Level;
                    count[cell]++;
                }
            });
            map._light = new float[3][];
            for (int c = 0; c < 3; c++)
            {
                map._light[c] = new float[sum[c].Length];
                for (int i = 0; i < sum[c].Length; i++) map._light[c][i] = count[i] > 0 ? (float)(sum[c][i] / count[i]) : 0;
            }
            return map;
        }

        /// <summary>
        /// Divides an assembled, shaded row by the light of the map, where the map shows bare light. For
        /// <see cref="LineAssembler.AssembleRows"/> after the shading.
        /// </summary>
        /// <param name="start">Start position of the window during the scan.</param>
        public Action<int, ushort[]> RowCorrector(ScanSettings s, (int Y, int X) start)
        {
            int unit = 3200 / s.Dpi, dy = start.Y - StartY, dx = start.X - StartX;
            return (y, row) =>
            {
                double py = dy + s.Y + (y + 0.5) * unit;
                for (int x = 0; x < row.Length / 3; x++)
                {
                    double px = dx + s.X + (x + 0.5) * unit;
                    for (int c = 0; c < 3; c++)
                    {
                        float m = Light(c, px, py);
                        if (m < MinFactor) continue;
                        row[x * 3 + c] = (ushort)Math.Min(65535, Math.Round(row[x * 3 + c] / m));
                    }
                }
            };
        }

        public static string PathFor(CalibrationStore store, string holder) => Path.Combine(store.Folder, $"pellicola-{holder}.map");

        public void Save(CalibrationStore store)
        {
            Directory.CreateDirectory(store.Folder);
            string path = PathFor(store, Holder), temp = path + ".tmp";
            using (var w = new BinaryWriter(File.Create(temp)))
            {
                w.Write(Magic);
                w.Write(Version);
                w.Write(Holder);
                w.Write(TimeUtc.Ticks);
                w.Write(StartY);
                w.Write(StartX);
                w.Write(Step);
                w.Write(Columns);
                w.Write(Rows);
                foreach (var channel in _light) foreach (float v in channel) w.Write(v);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        /// <summary>The map of a holder, or null if there is none.</summary>
        public static FilmMap Load(CalibrationStore store, string holder)
        {
            string path = PathFor(store, holder);
            if (!File.Exists(path)) return null;
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                if (r.ReadInt32() != Magic) return null;
                int version = r.ReadInt32();
                if (version != 1 && version != Version) return null;
                var map = new FilmMap { Holder = r.ReadString(), TimeUtc = new DateTime(r.ReadInt64(), DateTimeKind.Utc) };
                if (version == 1) { map.StartY = Film.CanonStartY; map.StartX = Film.CanonStartX; }
                else { map.StartY = r.ReadInt32(); map.StartX = r.ReadInt32(); }
                if (r.ReadInt32() != Step) return null;
                map.Columns = r.ReadInt32();
                map.Rows = r.ReadInt32();
                map._light = new float[3][];
                for (int c = 0; c < 3; c++)
                {
                    map._light[c] = new float[map.Columns * map.Rows];
                    for (int i = 0; i < map._light[c].Length; i++) map._light[c][i] = r.ReadSingle();
                }
                return map;
            }
        }

        /// <summary>The light of one channel as an image, one pixel per cell, 1.0 = 40 000, for looking at it.</summary>
        public ushort[] Picture(out int width, out int height)
        {
            width = Columns;
            height = Rows;
            var p = new ushort[Columns * Rows * 3];
            for (int i = 0; i < Columns * Rows; i++)
                for (int c = 0; c < 3; c++) p[i * 3 + c] = (ushort)Math.Max(0, Math.Min(65535, _light[c][i] * 40000));
            return p;
        }
    }
}
