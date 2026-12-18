using System;
using System.Linq;

namespace ScanGearTwo.Device
{
    /// <summary>
    /// Film unit (FAU): the lamp in the lid and the holder on the glass, one for a 35 mm strip or two mounted slides
    /// (CNQS4200.DAT: FilmGuideNumber = 1). Positions are those Canon uses on this unit
    /// (docs/protocollo-scansione.md §6.3–6.6); the film reads themselves are flatbed reads from another start position.
    /// </summary>
    public static class Film
    {
        /// <summary>
        /// Start position of the film window that Canon found on this unit with its edge search (TA_Stagger_StartPos,
        /// capture 12 and CNQL3203.cal: 0x2C38253E), in Canon's coordinates.
        /// </summary>
        public const int CanonStartY = 9534, CanonStartX = 11320;

        /// <summary>
        /// Start position of the film window in our coordinates, used when the edge search is skipped or fails: what
        /// <see cref="FindHolder"/> finds on this unit (2/11/2026). Our reads begin about 300 lines of
        /// 1/3200" before Canon's from the same start position, so the same holder edge comes out at Y 8692 instead of
        /// 8384; with this start the frames fall where Canon's geometry has them (<see cref="FrameY"/>). Film coordinates
        /// are relative to it.
        /// </summary>
        public const int StartY = 9842, StartX = 11276;

        /// <summary>Width of the film window: 5543 px at 3200 dpi in Canon's film shading reads.</summary>
        public const int WindowWidth = 5543;

        /// <summary>Height Canon reads for the preview of the holder (capture 12): about 6.7".</summary>
        public const int PreviewHeight = 21416;

        /// <summary>
        /// Absolute Y of the white read, on the bare glass above the holder (its edge is at 8692). The lamp light starts
        /// at about 7380 and is flat within 0.5 % from 7550 to beyond 8500 (2/11/2026); Canon reads at 7400, on the
        /// rising edge, and so did we at first: the dark first lines made the white too low and the red clip. The read
        /// covers 7700 to about 8200 at every resolution, the extra lines included.
        /// </summary>
        public const int WhiteY = 7700, WhiteHeight = 400;

        /// <summary>
        /// Frames of a 35 mm strip in the holder: X, first Y, pitch (37.8 mm), width and height. Y, pitch and size are
        /// Canon's (capture 13). X is ours: Canon's 1246 left the window 70–135 to the right of the strip opening of
        /// the holder, measured on a 400 dpi preview (2/11/2026) at X 1232–4312, 1216–4288, 1184–4264 and 1160–4256
        /// for frames 1–4 (3080 wide, 24.4 mm; the holder lay 0.3° askew). 1140 centres the four frames on average.
        /// </summary>
        public const int FrameX = 1140, FrameY = 1352, FramePitch = 4768, FrameWidth = 3192, FrameHeight = 4496;

        /// <summary>
        /// Frames of a strip in the window: four of 24 × 36 mm, as Canon reads them (capture 13). A fifth
        /// frame would begin at Y 20 424, past the end of the window (<see cref="PreviewHeight"/>).
        /// </summary>
        public const int Frames = 4;

        /// <summary>
        /// Slides in the holder, two in their mounts, read with half a millimetre of mount around the opening.
        /// The openings measured on a preview (2/11/2026): Y 3864–8264 and 14 024–18 416, X 1200–4224 (24 × 35 mm);
        /// Canon has them 1268 pixels at 400 dpi apart (CNQS4200.DAT, Mount.y 753 and 2021: 10 144), we measured 10 160,
        /// and its centres are within 40 of ours.
        /// </summary>
        public const int Slides = 2, SlideX = 1136, SlideY = 3800, SlidePitch = 10160, SlideWidth = 3152, SlideHeight = 4528;

        /// <summary>What the holder carries, as <see cref="RecogniseContent"/> tells it.</summary>
        public const string StripContent = "strisce", SlideContent = "diapositive";

        /// <summary>
        /// Tells slides from a strip in a read of the window, shaded with the white of the session: slides when, around
        /// one of the slide openings, a mount covers the whole width above and below for at least
        /// <see cref="MountBand"/> (the mounts leave 7–8 mm of opaque plastic there; between two frames of a strip
        /// there are 2 mm), dark in all three channels, or dark and even for white mounts. An empty holder counts as a strip.
        /// </summary>
        /// <param name="s">Settings of the read: it must cover the slide openings and their mounts.</param>
        public static string RecogniseContent(RawScan raw, ScanSettings s, ShadingReference white, double[][] black)
        {
            int unit = 3200 / s.Dpi;
            // Columns well inside the slide openings, and so inside a strip.
            var cols = Enumerable.Range(0, Math.Min(raw.Pixels, white.Pixels))
                .Where(x => white.Valid[x] && s.X + x * unit >= SlideX + 200 && s.X + x * unit <= SlideX + SlideWidth - 200)
                .Where((_, i) => i % 4 == 0).ToArray();
            if (cols.Length == 0) return StripContent;
            // Light of each line over the white, in the brightest channel: 1 for bare glass, 0 under a black mount (at
            // most 0.001). Not green alone: through the orange mask of a negative it fell to 0.03 (2/11/2026), red stays
            // far higher. Mounts of white plastic are dark only near the opening, and less: 0.013–0.04 (3/11/2026), so
            // a line also counts as covered when it is dark enough and even across the width, which film is not.
            var covered = new bool[raw.Lines];
            var v = new double[cols.Length];
            raw.ForEachLine((y, buf, offset) =>
            {
                for (int i = 0; i < cols.Length; i++)
                {
                    v[i] = 0;
                    for (int c = 0; c < 3; c++)
                    {
                        int j = offset + (c * raw.Pixels + cols[i]) * 2;
                        v[i] = Math.Max(v[i], ((buf[j] | buf[j + 1] << 8) - black[c][cols[i] % 2]) / white.Span[c][cols[i]]);
                    }
                }
                Array.Sort(v);
                double light = v[v.Length / 2], spread = v[v.Length * 9 / 10] - v[v.Length / 10];
                covered[y] = light < MountLight || light < LightMountLight && spread < LightMountSpread;
            });
            bool Dark(int from, int to)
            {
                int a = Math.Max(0, (from - s.Y) / unit), b = Math.Min(raw.Lines, (to - s.Y) / unit);
                if (b - a < MountBand / unit / 2) return false;
                int dark = 0;
                for (int y = a; y < b; y++) if (covered[y]) dark++;
                return dark >= 0.8 * (b - a);
            }
            for (int n = 1; n <= Slides; n++)
            {
                var slot = Slide(n);
                if (Dark(slot.Y - MountBand, slot.Y) && Dark(slot.Y + slot.Height, slot.Y + slot.Height + MountBand)) return SlideContent;
            }
            return StripContent;
        }

        /// <summary>Light through a mount, over the white, below which a line counts as covered.</summary>
        private const double MountLight = 0.015;

        /// <summary>
        /// A white plastic mount near its opening: below this light, and with the middle 80 % of the columns within
        /// <see cref="LightMountSpread"/> of each other (0.005–0.009 measured; film 0.1–0.7). Tried on a preview of two
        /// such slides (all lines covered above and below both) and on two negative strips (none).
        /// </summary>
        private const double LightMountLight = 0.06, LightMountSpread = 0.03;

        /// <summary>Height of mount looked for above and below a slide opening: 5 mm, of the 7–8 there are.</summary>
        public const int MountBand = 630;

        /// <summary>
        /// The windows of the slides the holder carries, on a film read with slides: those with a mount above and below
        /// their opening, as in <see cref="RecogniseContent"/>. A place left empty shows the bare glass.
        /// </summary>
        /// <param name="linear">The read, RGB 16 bit, bare glass at <see cref="ShadingTarget"/>, from X 0, Y 0.</param>
        public static (int X, int Y, int Width, int Height)[] HeldSlides(ushort[] linear, int width, int height, int dpi)
        {
            int unit = 3200 / dpi;
            int x0 = (SlideX + 200) / unit, x1 = Math.Min(width, (SlideX + SlideWidth - 200) / unit);
            var v = new double[(x1 - x0 + 3) / 4];
            bool Covered(int y)
            {
                for (int i = 0; i < v.Length; i++)
                {
                    int j = (y * width + x0 + 4 * i) * 3;
                    v[i] = Math.Max(linear[j], Math.Max(linear[j + 1], linear[j + 2])) / ShadingTarget;
                }
                Array.Sort(v);
                double light = v[v.Length / 2], spread = v[v.Length * 9 / 10] - v[v.Length / 10];
                return light < MountLight || light < LightMountLight && spread < LightMountSpread;
            }
            bool Dark(int from, int to)
            {
                int a = Math.Max(0, from / unit), b = Math.Min(height, to / unit);
                if (b - a < MountBand / unit / 2) return false;
                int dark = 0;
                for (int y = a; y < b; y++) if (Covered(y)) dark++;
                return dark >= 0.8 * (b - a);
            }
            return Enumerable.Range(1, Slides).Select(Slide)
                .Where(s => Dark(s.Y - MountBand, s.Y) && Dark(s.Y + s.Height, s.Y + s.Height + MountBand)).ToArray();
        }

        /// <summary>Window of frame <paramref name="n"/> (1–6) of a strip.</summary>
        public static (int X, int Y, int Width, int Height) Frame(int n)
        {
            if (n < 1 || n > Frames) throw new ArgumentOutOfRangeException(nameof(n), $"La guida strisce ha i fotogrammi 1–{Frames}.");
            return (FrameX, FrameY + (n - 1) * FramePitch, FrameWidth, FrameHeight);
        }

        /// <summary>Most a slide window shrinks on each side to fit its mount: 3 mm.</summary>
        public const int OpeningShrink = 378;

        /// <summary>
        /// How far outside the window the search for the edge of the opening starts (0.5 mm), and the blur of that edge
        /// left out inside it (2 pixels at 400 dpi: the edge is sharp, its middle is found).
        /// </summary>
        private const int OpeningLookOutside = 64, OpeningBlur = 16;

        /// <summary>
        /// The edge of an opening: 3 pixels inside lighter than the 3 outside by <see cref="EdgeRatio"/> of these
        /// (at least <see cref="EdgeFloor"/> of the bare glass) at <see cref="EdgeShare"/> of the places along it.
        /// Relative, because a dark picture is little lighter than the mount: 0.012 → 0.02. Measured (3/11/2026) on two
        /// pairs of slides in white mounts: 0.8–1 of the places on every edge; inside the pictures mostly 0.0–0.34.
        /// </summary>
        private const double EdgeRatio = 0.3, EdgeFloor = 0.003, EdgeShare = 0.6;

        /// <summary>
        /// Light below which the outside of a step is the black wall of the holder, not mount: the step from the wall
        /// to the mount (0.000 → 0.012) would pass for an edge.
        /// </summary>
        private const double HolderBlack = 0.005;

        /// <summary>Height of a slide mount (50 mm), and how far one found may be from it.</summary>
        private const int MountHeight = 6300, MountHeightTolerance = 630;

        /// <summary>
        /// Fits the windows of the slides to the openings of their mounts, on a film read: <see cref="Slide"/> is where
        /// Canon's mounts open, but others open narrower or off centre (white plastic ones: 1.8 mm of mount inside the
        /// window on the left, 0.5 mm elsewhere, 3/11/2026).
        /// <list type="bullet">
        /// <item>On each side the edge is the step up in light that runs along the whole side (<see cref="EdgeShare"/>),
        /// where it is steepest; of two such, the one along more of the side. Brightness alone does not tell mount from a
        /// dark picture: through a white mount the light is 1.3–4 %, as much as in the shadows of a slide.</item>
        /// <item>A side without such a step (a picture dark up to its edge) takes it from the other side: across Y the
        /// opening is centred in the mount, whose edges stand out against the bare glass of the holder; across X it is
        /// as wide as in another slide of the read whose both sides were found.</item>
        /// <item>A side still unknown stays where it was. Windows never grow, nor shrink more than 3 mm per side.</item>
        /// </list>
        /// </summary>
        /// <param name="linear">The read, RGB 16 bit, bare glass at <see cref="ShadingTarget"/>.</param>
        /// <param name="windows">The windows in 1/3200" from the start of the read, which begins at X 0, Y 0.</param>
        public static (int X, int Y, int Width, int Height)[] FitOpenings(ushort[] linear, int width, int height, int dpi,
            (int X, int Y, int Width, int Height)[] windows)
        {
            int unit = 3200 / dpi, reach = OpeningShrink / unit, outside = OpeningLookOutside / unit;
            double Light(int x, int y)
            {
                x = Math.Max(0, Math.Min(width - 1, x));
                y = Math.Max(0, Math.Min(height - 1, y));
                int i = (y * width + x) * 3;
                return Math.Max(linear[i], Math.Max(linear[i + 1], linear[i + 2])) / ShadingTarget;
            }

            // Light along Y over the middle of the slide columns, to find the mounts against the bare glass.
            int cx0 = (SlideX + SlideWidth / 4) / unit, cx1 = Math.Min(width, (SlideX + SlideWidth * 3 / 4) / unit);
            var profile = new double[height];
            var row = new double[(cx1 - cx0 + 2) / 3];
            for (int y = 0; y < height; y++)
            {
                for (int i = 0; i < row.Length; i++) row[i] = Light(cx0 + 3 * i, y);
                Array.Sort(row);
                profile[y] = row[row.Length / 2];
            }

            int n = windows.Length;
            var found = new (int? Left, int? Right, int? Top, int? Bottom)[n];
            var box = new (int X0, int X1, int Y0, int Y1)[n];
            for (int s = 0; s < n; s++)
            {
                var w = windows[s];
                int x0 = w.X / unit, y0 = w.Y / unit, x1 = Math.Min(width, (w.X + w.Width) / unit) - 1, y1 = Math.Min(height, (w.Y + w.Height) / unit) - 1;
                box[s] = (x0, x1, y0, y1);
                if (x1 - x0 < 4 * reach || y1 - y0 < 4 * reach) continue;
                int qx0 = (3 * x0 + x1) / 4, qx1 = (x0 + 3 * x1) / 4, qy0 = (3 * y0 + y1) / 4, qy1 = (y0 + 3 * y1) / 4;
                // Share of the places along a side where the light steps up into the opening at p, and the median step.
                (double Share, double Step) Strength(bool column, int p, int dir)
                {
                    int from = column ? qy0 : qx0, to = column ? qy1 : qx1, up = 0;
                    var steps = new double[to - from];
                    var outers = new double[to - from];
                    for (int t = from; t < to; t++)
                    {
                        double inside = 0, outer = 0;
                        for (int k = 0; k < 3; k++)
                        {
                            inside += column ? Light(p + k * dir, t) : Light(t, p + k * dir);
                            outer += column ? Light(p - (k + 1) * dir, t) : Light(t, p - (k + 1) * dir);
                        }
                        inside /= 3;
                        outer /= 3;
                        steps[t - from] = inside - outer;
                        outers[t - from] = outer;
                        if (inside - outer > Math.Max(EdgeFloor, EdgeRatio * outer)) up++;
                    }
                    Array.Sort(steps);
                    Array.Sort(outers);
                    if (outers[outers.Length / 2] < HolderBlack) return (0, 0);
                    return ((double)up / steps.Length, steps[steps.Length / 2]);
                }
                // The edge of one side, whose window edge is at `edge`, inward by `dir`. Places in a row with a step
                // along the side make a run; of the runs the one found along most of the side (the steeper of two
                // nearly equal), and in it the steepest place.
                int? Edge(bool column, int edge, int dir)
                {
                    var runs = new System.Collections.Generic.List<(int At, double Share, double Step)>();
                    bool inRun = false;
                    for (int k = -outside; k <= reach; k++)
                    {
                        var (share, step) = Strength(column, edge + k * dir, dir);
                        if (share < EdgeShare) { inRun = false; continue; }
                        if (!inRun) runs.Add((edge + k * dir, share, step));
                        else
                        {
                            var r = runs[runs.Count - 1];
                            runs[runs.Count - 1] = (step > r.Step ? edge + k * dir : r.At, Math.Max(share, r.Share), Math.Max(step, r.Step));
                        }
                        inRun = true;
                    }
                    if (runs.Count == 0) return null;
                    double most = runs.Max(r => r.Share);
                    return runs.Where(r => r.Share >= most - 0.05).OrderByDescending(r => r.Step).First().At;
                }
                found[s] = (Edge(true, x0, 1), Edge(true, x1, -1), Edge(false, y0, 1), Edge(false, y1, -1));
            }

            var fitted = new (int X, int Y, int Width, int Height)[n];
            for (int s = 0; s < n; s++)
            {
                var (x0, x1, y0, y1) = box[s];
                var f = found[s];
                // Across Y: the centre of the mount, from its edges against the bare glass above and below.
                if ((f.Top == null) != (f.Bottom == null))
                {
                    int top = y0, bottom = y1;
                    while (top > 0 && !(profile[top - 1] > 0.5 && profile[top] <= 0.5)) top--;
                    while (bottom < height - 1 && !(profile[bottom] <= 0.5 && profile[bottom + 1] > 0.5)) bottom++;
                    if (top > 0 && bottom < height - 1 && Math.Abs((bottom - top + 1) * unit - MountHeight) <= MountHeightTolerance)
                    {
                        if (f.Top == null) f.Top = top + bottom - f.Bottom;
                        else f.Bottom = top + bottom - f.Top;
                    }
                }
                // Across X: as wide as another opening of the read found on both sides, and 0.5 mm more: two mounts of
                // the same make differed by 0.6 mm, better a little mount than less picture.
                if ((f.Left == null) != (f.Right == null))
                {
                    var other = Enumerable.Range(0, n).Where(o => o != s && found[o].Left != null && found[o].Right != null).ToArray();
                    if (other.Length > 0)
                    {
                        int span = found[other[0]].Right.Value - found[other[0]].Left.Value + OpeningLookOutside / unit;
                        if (f.Left == null) f.Left = f.Right - span;
                        else f.Right = f.Left + span;
                    }
                }
                int blur = OpeningBlur / unit;
                int left = Math.Max(x0, Math.Min(x0 + reach, f.Left + blur ?? x0)), right = Math.Min(x1, Math.Max(x1 - reach, f.Right - blur ?? x1));
                int upper = Math.Max(y0, Math.Min(y0 + reach, f.Top + blur ?? y0)), lower = Math.Min(y1, Math.Max(y1 - reach, f.Bottom - blur ?? y1));
                fitted[s] = (left * unit, upper * unit, (right - left + 1) * unit, (lower - upper + 1) * unit);
            }
            return fitted;
        }

        /// <summary>Window of slide <paramref name="n"/> (1–2).</summary>
        public static (int X, int Y, int Width, int Height) Slide(int n)
        {
            if (n < 1 || n > Slides) throw new ArgumentOutOfRangeException(nameof(n), $"La guida diapositive ha le diapositive 1–{Slides}.");
            return (SlideX, SlideY + (n - 1) * SlidePitch, SlideWidth, SlideHeight);
        }

        /// <summary>
        /// AFE target for film: white − black of the bare glass above the holder at the 99th percentile. Inside the
        /// holder the bare light goes from 3 % below that to 2 % above, more in red (2/11/2026), so it stays well below
        /// full scale. The film itself is darker than bare glass.
        /// </summary>
        public const double TargetSpan = 50000;

        /// <summary>
        /// Level of the bare glass above the holder after shading. The white is measured at one Y only: the slope along
        /// Y inside the holder is taken out by the light map (<see cref="FilmMap"/>).
        /// </summary>
        public const double ShadingTarget = 52000;

        /// <summary>
        /// Area of the holder edge search, absolute (1/3200"): the bare glass above the holder and the top of the
        /// holder, as Canon reads it (FAU_LeadingEdgeAreaStartX, TA_WhiteStartPosY, 2000 × 1600).
        /// </summary>
        public const int EdgeAreaX = 11600, EdgeAreaY = 7500, EdgeAreaWidth = 2000, EdgeAreaHeight = 1600;

        /// <summary>From the edge found to the start position of the window: TA_X_Offset and TA_Y_Offset.</summary>
        public const int EdgeToStartX = -880, EdgeToStartY = 1150;

        /// <summary>
        /// Largest distance of a found start position from <see cref="StartY"/>, <see cref="StartX"/>: the holder sits
        /// in the notches of the glass frame, so a larger one is a misreading (Canon allows 10 000, three inches).
        /// The edges of the holder left in place came out the same to the unit; put back in, within 24 (8668–8692 in Y).
        /// </summary>
        public const int EdgeTolerance = 400;

        /// <summary>
        /// Finds the start position of the window from the edges of the holder, with the film lamp on: a read of the
        /// edge area, green at 800 dpi and AFE ×1, cut at half the light. As Canon (§6.6 of the protocol) the search
        /// starts in the bare glass, at 3/4 of the width and 1/4 of the height, goes left to the end of the light
        /// (X), then down to the top of the holder (Y); the method of measuring is our own: medians over a band of
        /// rows or columns, so a speck of dust does not stop the search.
        /// </summary>
        /// <returns>The start position (Y, X), or null when the edges are not where a holder can be.</returns>
        public static (int Y, int X)? FindHolder(Scanner scanner, CanonTables canon, Action<string> log = null)
        {
            var (_, x0) = scanner.ReadStartPosition();
            var s = Settings(800);
            s.X = EdgeAreaX - x0;
            s.Width = EdgeAreaWidth;
            s.AfeGain = new[] { AfeCalibration.DefaultGain, AfeCalibration.DefaultGain, AfeCalibration.DefaultGain };
            s.AfeOffset = new[] { AfeCalibration.DefaultOffset, AfeCalibration.DefaultOffset, AfeCalibration.DefaultOffset };
            var raw = ReadWhite(scanner, canon, s, EdgeAreaY, EdgeAreaHeight);
            int w = raw.OutputPixels, h = raw.Lines, unit = 3200 / s.Dpi;
            var green = new int[h, w];
            raw.ForEachLine((y, buf, offset) =>
            {
                for (int x = 0, i = offset + raw.Pixels * 2; x < w; x++, i += 2) green[y, x] = buf[i] | buf[i + 1] << 8;
            });
            int Median(System.Collections.Generic.IEnumerable<int> v)
            {
                var a = Enumerable.ToArray(v);
                Array.Sort(a);
                return a[a.Length / 2];
            }
            // Half way between the black of the area (its darkest columns) and the light of the bare glass.
            int cx = w * 3 / 4, cy = h / 4, band = Math.Max(4, h / 16);
            var row = new int[w];
            for (int x = 0; x < w; x++) row[x] = Median(Enumerable.Range(cy - band, 2 * band).Select(y => green[y, x]));
            var sorted = (int[])row.Clone();
            Array.Sort(sorted);
            int black = sorted[w / 50], light = sorted[w * 98 / 100];
            int threshold = (black + light) / 2;
            if (row[cx] < threshold)
            {
                log?.Invoke($"Bordo della guida: niente luce all'inizio della ricerca (verde {row[cx]}, luce {light}, nero {black})");
                return null;
            }
            int ex = cx;
            while (ex > 0 && row[ex - 1] >= threshold) ex--;
            // Down from the bare glass, over the columns between the left edge of the light and the start column.
            int left = ex + (cx - ex) / 4;
            int ey = cy;
            while (ey < h - 1 && Median(Enumerable.Range(left, cx - left).Select(x => green[ey + 1, x])) >= threshold) ey++;
            if (ey == h - 1)
            {
                log?.Invoke("Bordo della guida: nessuna guida nell'area di ricerca");
                return null;
            }
            int edgeX = EdgeAreaX + ex * unit, edgeY = EdgeAreaY + (ey + 1) * unit;
            int startX = edgeX + EdgeToStartX, startY = edgeY + EdgeToStartY;
            log?.Invoke($"Bordo della guida: X {edgeX}, Y {edgeY} (luce {light}, nero {black}) → partenza Y {startY}, X {startX}, " +
                $"{startY - StartY:+0;-0;0}/{startX - StartX:+0;-0;0} dalla posizione fissa");
            if (Math.Abs(startX - StartX) > EdgeTolerance || Math.Abs(startY - StartY) > EdgeTolerance) return null;
            return (startY, startX);
        }

        /// <summary>Canon's default exposure for film ([TA_Positive] / [TA_Negative]): 5 ms up to 800 dpi, 10 above.</summary>
        public static double DefaultExposureMs(int dpi) => dpi <= 800 ? 5.0 : 10.0;

        /// <summary>
        /// Settings of a film read: the window by default, the film exposure, the given resolution. The scanner start
        /// position must be (<see cref="StartY"/>, <see cref="StartX"/>) during the read.
        /// </summary>
        public static ScanSettings Settings(int dpi) => new ScanSettings
        {
            Dpi = dpi,
            X = 0,
            Width = WindowWidth,
            Y = 0,
            Height = PreviewHeight,
            ExposureMs = DefaultExposureMs(dpi),
        };

        /// <summary>
        /// Reads the white for film: the bare glass above the holder, lit by the film lamp, with the settings of the
        /// scan. Like <see cref="Scanner.ReadWhiteStrip"/>: a seeking read from a temporary start position, then home and
        /// the start position restored. The read reaches the padding past the sensor, so it carries its own black.
        /// </summary>
        /// <param name="y">Absolute Y of the read, by default <see cref="WhiteY"/>.</param>
        /// <param name="height">Height of the read, by default <see cref="WhiteHeight"/>.</param>
        public static RawScan ReadWhite(Scanner scanner, CanonTables canon, ScanSettings s, int y = WhiteY, int height = WhiteHeight)
        {
            if (s.Dpi < 400) throw new ArgumentOutOfRangeException(nameof(s), "La pellicola si legge da 400 dpi in su.");
            var white = s.Clone();
            white.Y = 0;
            white.Height = height;
            var (y0, x0) = scanner.ReadStartPosition();
            scanner.WriteStartPosition(y, x0);
            try { return scanner.ReadFlatbed(canon, white); }
            finally
            {
                scanner.ReturnHome(canon);
                scanner.WriteStartPosition(y0, x0);
            }
        }
    }
}
