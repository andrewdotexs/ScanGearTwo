using System;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScanGearTwo.Device;

namespace ScanGearTwo.App
{
    /// <summary>
    /// What happens to a scan between the scanner and the file, and how the preview shows it: the corrections of the
    /// scan settings, the tones, the resolutions the scanner does not read, turning and mirroring; and the photos found
    /// on the glass.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>The resolutions the scanner reads, for the flatbed and for film; the others are read at the next one up and reduced.</summary>
        private static readonly int[] FlatbedReads = { 200, 400, 800, 1600, 3200 };
        private static readonly int[] FilmReads = { 400, 800, 1600, 3200 };
        private const int MinDpi = 25, MaxDpi = 3200;

        /// <summary>Strength of the sharpening at Little, Medium, Much (index 1–3).</summary>
        private static readonly double[] SharpenAmount = { 0, 0.5, 0.9, 1.4 };

        /// <summary>Highest resolution the descreening works at: magazines are scanned at 300–600 dpi.</summary>
        private const int DescreenMaxDpi = 800;

        private static double ScaleOf(bool film) => 3200.0 / (film ? FilmJob.PreviewDpi : PreviewDpi);

        private static int ReadDpi(int dpi, bool film) => (film ? FilmReads : FlatbedReads).First(d => d >= Math.Min(dpi, MaxDpi));

        /// <summary>The size of the file of a scan read with <paramref name="s"/>: reduced when the resolution chosen is not read.</summary>
        private (int Width, int Height) OutputSize(ScanSettings s)
        {
            var (w, h) = FlatbedJob.ImageSize(s);
            return Dpi == s.Dpi ? (w, h) : RowResampler.Size(w, h, (double)Dpi / s.Dpi);
        }

        // ---- The preview, as the scan will be ----

        /// <summary>
        /// Builds the image of a preview from its linear data: a negative inverted and measured in each window
        /// (<see cref="InverterAt"/>) with the manual corrections of its window, then the backlight, the faded colours
        /// and the tones, as the scan will have them. Keeps what comes before the tones, for the histogram and the
        /// eyedroppers.
        /// </summary>
        private void Render(View view, bool film)
        {
            int w = view.Width, h = view.Height, length = w * 3;
            bool negative = view == _negativeView;
            double scale = ScaleOf(film);
            view.Inverters = null;
            if (negative)
            {
                int unit = 3200 / FilmJob.PreviewDpi;
                var windows = view.Windows?.Length > 0 ? view.Windows : new[] { (X: 0, Y: 0, Width: w * unit, Height: h * unit) };
                view.Inverters = windows.Select(f => NegativeInverter.Measure(view.Linear, w, h,
                    f.X / unit, f.Y / unit, f.Width / unit, f.Height / unit, monochrome: _settings.FilmMonochrome)).ToArray();
                for (int n = 0; n < view.Inverters.Length; n++) System.Diagnostics.Debug.WriteLine($"Riquadro {n + 1}: {view.Inverters[n]}");
            }

            var pre = (ushort[])view.Linear.Clone();
            var row = new ushort[length];
            if (film)
                for (int y = 0; y < h; y++)
                {
                    Array.Copy(pre, (long)y * length, row, 0, length);
                    Correct(view, negative, y * (3200 / FilmJob.PreviewDpi), row, w);
                    Array.Copy(row, 0, pre, (long)y * length, length);
                }
            view.Backlight = _settings.Backlight > 0 ? new Corrections.Backlight(pre, w, h, Corrections.Strength[_settings.Backlight]) : null;
            if (view.Backlight != null)
                for (int y = 0; y < h; y++)
                {
                    Array.Copy(pre, (long)y * length, row, 0, length);
                    view.Backlight.Row(row, w, 0.5, 1, y + 0.5);
                    Array.Copy(row, 0, pre, (long)y * length, length);
                }
            MeasureFade(view, pre, film);
            if (view.FadeAll != null)
            {
                bool perPixel = !film && view.Selection == null && view.FadeWindows != null;
                for (int y = 0; y < h; y++)
                {
                    var lut = FadeAt(view, film, 0, (y + 0.5) * scale);
                    for (int x = 0, o = y * length; x < w; x++, o += 3)
                    {
                        if (perPixel) lut = FadeAt(view, film, (x + 0.5) * scale, (y + 0.5) * scale);
                        pre[o] = lut[0][pre[o]]; pre[o + 1] = lut[1][pre[o + 1]]; pre[o + 2] = lut[2][pre[o + 2]];
                    }
                }
            }
            view.Pre = pre;

            // The histogram of what goes into the levels, as seen: each channel, and the luminance for all three.
            var hist = new int[4][];
            for (int c = 0; c < 4; c++) hist[c] = new int[256];
            var tone = view.ToneLut;
            var bgr = new byte[w * h * 3];
            for (int o = 0; o < pre.Length; o += 3)
            {
                byte r = ImageSaver.Srgb8[pre[o]], g = ImageSaver.Srgb8[pre[o + 1]], b = ImageSaver.Srgb8[pre[o + 2]];
                hist[1][r]++; hist[2][g]++; hist[3][b]++;
                hist[0][(54 * r + 183 * g + 19 * b) >> 8]++;
                if (tone == null) { bgr[o] = b; bgr[o + 1] = g; bgr[o + 2] = r; continue; }
                bgr[o] = ImageSaver.Srgb8[tone[2][pre[o + 2]]];
                bgr[o + 1] = ImageSaver.Srgb8[tone[1][pre[o + 1]]];
                bgr[o + 2] = ImageSaver.Srgb8[tone[0][pre[o]]];
            }
            view.Histogram = hist;
            view.Image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, bgr, w * 3);
            if (view == Current) ShowHistogram();
        }

        /// <summary>
        /// The faded-colour tables of a preview: one for the whole of it (or the selection, on the flatbed) and one per
        /// window (frame, slide or photo found), each measured inside its window less 5 % per side, away from its edges.
        /// </summary>
        private void MeasureFade(View view, ushort[] corrected, bool film)
        {
            view.FadeAll = null;
            view.FadeWindows = null;
            if (_settings.Fade == 0) return;
            double k = Corrections.Strength[_settings.Fade], scale = ScaleOf(film);
            int w = view.Width, h = view.Height;
            int x0 = 0, y0 = 0, x1 = w, y1 = h;
            if (!film && view.Selection is Rect r)
            {
                x0 = (int)Math.Max(0, r.X); y0 = (int)Math.Max(0, r.Y);
                x1 = (int)Math.Min(w, r.Right); y1 = (int)Math.Min(h, r.Bottom);
            }
            view.FadeAll = Corrections.FadeLut(corrected, w, x0, y0, Math.Max(x0 + 1, x1), Math.Max(y0 + 1, y1), k);
            if (view.Windows?.Length > 0)
                view.FadeWindows = view.Windows.Select(f =>
                {
                    double ix = f.Width * 0.05, iy = f.Height * 0.05;
                    int a = (int)Math.Max(0, (f.X + ix) / scale), b = (int)Math.Max(0, (f.Y + iy) / scale);
                    int c = (int)Math.Min(w, (f.X + f.Width - ix) / scale), d = (int)Math.Min(h, (f.Y + f.Height - iy) / scale);
                    return Corrections.FadeLut(corrected, w, a, b, Math.Max(a + 1, c), Math.Max(b + 1, d), k);
                }).ToArray();
        }

        /// <summary>
        /// The faded-colour table at a point (1/3200"), or null without the correction: on film the window of its row,
        /// as for the inversion; on the flatbed the photo it is in, or the whole (the selection when there is one).
        /// </summary>
        private static ushort[][] FadeAt(View view, bool film, double x, double y)
        {
            if (view.FadeAll == null || view.FadeWindows == null) return view.FadeAll;
            if (film) return view.FadeWindows[Math.Min(WindowAt(view, (int)y), view.FadeWindows.Length - 1)];
            if (view.Selection != null) return view.FadeAll;
            for (int i = 0; i < view.Windows.Length; i++)
            {
                var f = view.Windows[i];
                if (x >= f.X && x < f.X + f.Width && y >= f.Y && y < f.Y + f.Height) return view.FadeWindows[i];
            }
            return view.FadeAll;
        }

        // ---- The scan ----

        /// <summary>
        /// The corrections of the preview on row <paramref name="y"/> of a scan read with <paramref name="s"/> (after
        /// the inversion and the manual corrections): backlight, faded colours, tones. <paramref name="fade"/> is the
        /// faded-colour table of a flatbed area; film takes it row by row.
        /// </summary>
        private static void Finish(View view, bool film, ScanSettings s, int y, ushort[] rgb, int pixels, ushort[][] fade)
        {
            int unit = 3200 / s.Dpi;
            double scale = ScaleOf(film);
            view.Backlight?.Row(rgb, pixels, (s.X + 0.5 * unit) / scale, unit / scale, (s.Y + (y + 0.5) * unit) / scale);
            if (film) fade = FadeAt(view, true, 0, s.Y + (y + 0.5) * unit);
            var tone = view.ToneLut;
            if (fade == null && tone == null) return;
            for (int i = 0; i < pixels * 3; i++)
            {
                int c = i % 3;
                ushort v = rgb[i];
                if (fade != null) v = fade[c][v];
                if (tone != null) v = tone[c][v];
                rgb[i] = v;
            }
        }

        /// <summary>
        /// The steps after the corrections, up to <paramref name="output"/>: the reduction to the resolution chosen,
        /// the descreening (flatbed) and the sharpening.
        /// </summary>
        private IRows Chain(int width, int height, int readDpi, int dpi, bool film, Action<int, ushort[]> output)
        {
            var (w, h) = dpi == readDpi ? (width, height) : RowResampler.Size(width, height, (double)dpi / readDpi);
            IRows chain = new RowSink(output);
            if (_settings.Sharpen > 0)
                chain = RowFilter.Sharpen(w, h, dpi <= 800 ? 0.8 : dpi <= 1600 ? 1.0 : 1.4, SharpenAmount[_settings.Sharpen], chain);
            if (!film && _settings.Descreen && dpi <= DescreenMaxDpi) chain = RowFilter.Descreen(w, h, dpi / 150.0, chain);
            if (dpi != readDpi) chain = new RowResampler(width, height, (double)dpi / readDpi, chain);
            return chain;
        }

        private SaveOptions SaveOptionsOf(View view) =>
            new SaveOptions { Turns = view.Turns, Mirror = view.Mirror, Space = _settings.ColorSpace };

        // ---- Corrections of the scan settings ----

        private void ShowCorrections()
        {
            Check(SharpenChoices, _settings.Sharpen.ToString());
            Check(BacklightChoices, _settings.Backlight.ToString());
            Check(FadeChoices, _settings.Fade.ToString());
            Check(DescreenChoices, _settings.Descreen ? "1" : "0");
        }

        private void CorrectionChanged(object sender, RoutedEventArgs e)
        {
            var chip = (RadioButton)sender;
            int v = int.Parse((string)chip.Tag);
            bool redraw = false;
            switch (chip.GroupName)
            {
                case "sharpen": _settings.Sharpen = v; break;
                case "descreen": _settings.Descreen = v > 0; break;
                case "backlight": redraw = _settings.Backlight != v; _settings.Backlight = v; break;
                case "fade": redraw = _settings.Fade != v; _settings.Fade = v; break;
            }
            if (!IsLoaded || _quiet || !redraw) return;
            // The other mode's preview too: it is shown again when its mode is chosen.
            foreach (var (view, film, _) in AllViews)
                if (view.Linear != null) Render(view, film);
            ShowPreview();
        }

        // ---- Resolution ----

        /// <summary>Chooses the chip of the resolution, or Other with its value when no chip has it.</summary>
        private void ShowDpi()
        {
            _quiet = true;
            var chip = DpiChoices.Children.OfType<RadioButton>().FirstOrDefault(c => c.Visibility == Visibility.Visible && (string)c.Tag == Dpi.ToString());
            (chip ?? DpiOther).IsChecked = true;
            _quiet = false;
            FreeDpiRow.Visibility = chip == null ? Visibility.Visible : Visibility.Collapsed;
            FreeDpiBox.Text = Dpi.ToString();
            ShowFreeDpiNote();
        }

        private void ShowFreeDpiNote()
        {
            int read = ReadDpi(Dpi, _film);
            FreeDpiText.Text = read == Dpi ? $"da {MinDpi} a {MaxDpi}: letti così dallo scanner" : $"da {MinDpi} a {MaxDpi}: letti a {read} dpi e ridotti";
        }

        private void SetDpi(int dpi)
        {
            dpi = Math.Max(MinDpi, Math.Min(MaxDpi, dpi));
            if (_film) _settings.FilmDpi = dpi;
            else _settings.Dpi = dpi;
        }

        private void FreeDpiKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) FreeDpiCommit(sender, null);
        }

        private void FreeDpiCommit(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(FreeDpiBox.Text.Trim(), out int dpi)) SetDpi(dpi);
            FreeDpiBox.Text = Dpi.ToString();
            ShowFreeDpiNote();
            if (IsLoaded) UpdateArea();
        }

        // ---- Turning and mirroring ----

        private void TurnLeftClick(object sender, RoutedEventArgs e) => Turn(3, false);
        private void TurnRightClick(object sender, RoutedEventArgs e) => Turn(1, false);
        private void MirrorClick(object sender, RoutedEventArgs e) => Turn(0, true);

        /// <summary>
        /// A quarter turn or a mirror for the scans of this preview. A mirror after a turn is the same as a mirror then
        /// the opposite turn, so the turns of the saved file are counted after the mirror.
        /// </summary>
        private void Turn(int turns, bool mirror)
        {
            var view = Current;
            if (mirror)
            {
                view.Mirror = !view.Mirror;
                view.Turns = (4 - view.Turns) % 4;
            }
            view.Turns = (view.Turns + turns) % 4;
            ShowTurn();
            ShowFrames();
            UpdateArea();
        }

        private void ShowTurn()
        {
            var view = Current;
            PreviewMirror.ScaleX = view.Mirror ? -1 : 1;
            PreviewTurn.Angle = 90 * view.Turns;
            string turn = new[] { "", "girata a destra", "capovolta", "girata a sinistra" }[view.Turns];
            TurnText.Text = string.Join(", ", new[] { view.Mirror ? "riflessa" : "", turn }.Where(s => s != ""));
            TurnText.Visibility = TurnText.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---- Photos on the glass ----

        private void FindPhotosChanged(object sender, RoutedEventArgs e)
        {
            _settings.FindPhotos = FindPhotosCheck.IsChecked == true;
            if (!IsLoaded || _quiet || _flatbedView.Linear == null) return;
            FindPhotos(_flatbedView);
            Render(_flatbedView, false);
            if (!_film) ShowPreview();
        }

        /// <summary>The photos on the glass of a flatbed preview become its windows, all chosen; without the option, none.</summary>
        private void FindPhotos(View view)
        {
            view.Frames.Clear();
            view.Windows = null;
            if (!_settings.FindPhotos) return;
            double k = ScaleOf(false);
            view.Windows = PhotoFinder.Find(view.Linear, view.Width, view.Height, PreviewDpi).Select(r =>
            {
                int x = (int)(r.X * k), y = (int)(r.Y * k);
                int w = Math.Min((int)Math.Ceiling(r.Width * k), ScanSettings.MaxWidth - x);
                int h = Math.Min((int)Math.Ceiling(r.Height * k), ScanSettings.MaxHeight - y);
                return (x, y, Math.Max(w, MinSide), Math.Max(h, MinSide));
            }).ToArray();
            view.Selection = null;
            for (int n = 1; n <= view.Windows.Length; n++) view.Frames.Add(n);
            Status(view.Windows.Length == 0 ? "Nessuna foto trovata sul vetro: si scansiona l'area scelta"
                : view.Windows.Length == 1 ? "Trovata una foto sul vetro" : $"Trovate {view.Windows.Length} foto sul vetro: un file ciascuna");
        }

        // ---- Start, end, keys ----

        /// <summary>When the window opens: the last previews shown again, or a new one, as chosen in the settings.</summary>
        private void ShowStartPreview()
        {
            if (_settings.StartPreview == AppSettings.StartNew)
            {
                if (_dll != null) PreviewClick(this, null);
                return;
            }
            if (_settings.StartPreview != AppSettings.StartLast) return;
            bool any = false;
            foreach (var (view, film, key) in AllViews)
            {
                var last = LastPreview.Load(key);
                if (last == null) continue;
                var p = last.Value;
                view.Linear = p.Linear;
                view.Width = p.Width;
                view.Height = p.Height;
                view.Content = p.Content;
                view.Windows = p.Windows;
                view.Adjust = Enumerable.Repeat(ToneAdjust.None, Math.Max(1, p.Windows?.Length ?? 0)).ToArray();
                if (!film) FindPhotos(view);
                Render(view, film);
                any |= view == Current;
            }
            ShowPreview();
            if (any) Status("Anteprima dell'ultima volta: rifalla se sul vetro o nella guida c'è altro");
        }

        /// <summary>A sound at the end of a scan, if chosen: the usual one, or the error one.</summary>
        private void Chime(bool ok)
        {
            if (_settings.Sound) (ok ? SystemSounds.Asterisk : SystemSounds.Hand).Play();
        }

        /// <summary>Ctrl+P preview, Ctrl+S scan, as in ScanGear.</summary>
        private void ShortcutKey(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control || _busy) return;
            if (e.Key == Key.P && PreviewButton.IsEnabled) PreviewClick(this, null);
            else if (e.Key == Key.S && ScanButton.IsEnabled) ScanClick(this, null);
            else return;
            e.Handled = true;
        }

        private void SaveLastPreview(View view)
        {
            var (_, film, key) = AllViews.First(v => v.View == view);
            Task.Run(() => LastPreview.Save(key, view.Linear, view.Width, view.Height, view.Content, film ? view.Windows : null));
        }
    }
}
