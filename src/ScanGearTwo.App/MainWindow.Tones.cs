using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ScanGearTwo.App
{
    /// <summary>
    /// The Tones panel over the preview: histogram, levels of each channel or of all three with their eyedroppers, and
    /// the curve. The preview shows them at once; the scans of that preview get them too (<see cref="Finish"/>).
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Channel shown in the panel: 0 all three, 1–3 red, green, blue.</summary>
        private int _channel;

        private Slider[] _levelSliders;
        private TextBox[] _levelBoxes;
        private bool _showingLevels;

        /// <summary>The eyedropper waiting for a click on the preview: nero, grigio, bianco; or null.</summary>
        private string _dropper;

        private int _dragPoint = -1;
        private bool _dragOut;

        private static readonly (string Label, string Hint)[] LevelNames =
        {
            ("Nero", "Il tono che diventa nero: quelli più scuri si perdono"),
            ("Grigio", "Mezzi toni: a destra più chiari, a sinistra più scuri (il nero e il bianco restano)"),
            ("Bianco", "Il tono che diventa bianco: quelli più chiari si perdono"),
        };

        /// <summary>One row per level, as the corrections panel: name, slider, box. The grey is a gamma 0.25 … 4, the slider its logarithm.</summary>
        private void BuildTonesPanel()
        {
            _levelSliders = new Slider[3];
            _levelBoxes = new TextBox[3];
            for (int i = 0; i < 3; i++)
            {
                LevelRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new TextBlock { Text = LevelNames[i].Label, VerticalAlignment = VerticalAlignment.Center, ToolTip = LevelNames[i].Hint };
                var slider = new Slider
                {
                    Minimum = i == 1 ? -100 : 0, Maximum = i == 1 ? 100 : 255, SmallChange = 1, LargeChange = 10, TickFrequency = 1,
                    IsSnapToTickEnabled = true, Tag = i, ToolTip = LevelNames[i].Hint, Margin = new Thickness(0, 3, 8, 3),
                };
                var box = new TextBox { Tag = i, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                slider.ValueChanged += LevelSliderChanged;
                box.KeyDown += (s, e) => { if (e.Key == Key.Enter) LevelBoxCommit((TextBox)s); };
                box.LostKeyboardFocus += (s, e) => LevelBoxCommit((TextBox)s);
                box.GotKeyboardFocus += (s, e) => ((TextBox)s).SelectAll();
                foreach (var (element, column) in new (UIElement, int)[] { (label, 0), (slider, 1), (box, 2) })
                {
                    Grid.SetRow(element, i);
                    Grid.SetColumn(element, column);
                    LevelRows.Children.Add(element);
                }
                _levelSliders[i] = slider;
                _levelBoxes[i] = box;
            }
            foreach (var preset in Tones.Presets)
            {
                var button = new Button { Content = preset.Name, Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 4, 4) };
                button.Click += (s, e) =>
                {
                    Current.Tones.Curve = preset.Points.ToList();
                    TonesChanged();
                };
                CurvePresets.Children.Add(button);
            }
            Check(ChannelChoices, "0");
        }

        private void TonesFoldClick(object sender, RoutedEventArgs e) => Fold(TonesBody, TonesFold);

        private void ChannelChanged(object sender, RoutedEventArgs e)
        {
            _channel = int.Parse((string)((RadioButton)sender).Tag);
            if (_levelSliders != null) ShowTones();
        }

        /// <summary>The panel shows the tones of the preview of this mode, when there is one.</summary>
        private void ShowTones()
        {
            var view = Current;
            TonesPanel.Visibility = view.Image != null ? Visibility.Visible : Visibility.Collapsed;
            if (view.Image == null) return;
            var t = view.Tones;
            _showingLevels = true;
            _levelSliders[0].Value = Math.Round(t.Black[_channel] * 255);
            _levelSliders[1].Value = Math.Round(50 * Math.Log(t.Gamma[_channel], 2));
            _levelSliders[2].Value = Math.Round(t.White[_channel] * 255);
            _levelBoxes[0].Text = $"{t.Black[_channel] * 255:0}";
            _levelBoxes[1].Text = $"{t.Gamma[_channel]:0.00}";
            _levelBoxes[2].Text = $"{t.White[_channel] * 255:0}";
            _showingLevels = false;
            TonesReset.IsEnabled = !t.IsNone;
            ShowHistogram();
            ShowCurve();
        }

        /// <summary>The histogram of the channel shown, scaled so that the highest columns (but for the two ends) reach the top.</summary>
        private void ShowHistogram()
        {
            var view = Current;
            if (view.Histogram == null || HistogramShape == null) return;
            var bins = view.Histogram[_channel];
            double top = Math.Max(1, bins.Skip(1).Take(254).Max());
            var points = new PointCollection { new Point(0, 100) };
            for (int i = 0; i < 256; i++) points.Add(new Point(i + 0.5, 100 - Math.Min(100, 100 * bins[i] / top)));
            points.Add(new Point(256, 100));
            HistogramShape.Points = points;
            BlackMark.X1 = BlackMark.X2 = view.Tones.Black[_channel] * 256;
            WhiteMark.X1 = WhiteMark.X2 = view.Tones.White[_channel] * 256;
            if (_channel == 0) HistogramShape.SetResourceReference(Shape.FillProperty, "SecondaryTextBrush");
            else HistogramShape.Fill = new SolidColorBrush(_channel == 1 ? Colors.IndianRed : _channel == 2 ? Colors.MediumSeaGreen : Colors.CornflowerBlue);
        }

        private void LevelSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_showingLevels || !IsLoaded) return;
            var t = Current.Tones;
            int i = (int)((Slider)sender).Tag;
            double v = ((Slider)sender).Value;
            if (i == 0) t.Black[_channel] = Math.Min(v, t.White[_channel] * 255 - 2) / 255;
            else if (i == 1) t.Gamma[_channel] = Math.Pow(2, v / 50);
            else t.White[_channel] = Math.Max(v, t.Black[_channel] * 255 + 2) / 255;
            TonesChanged();
        }

        private void LevelBoxCommit(TextBox box)
        {
            int i = (int)box.Tag;
            string text = box.Text.Trim().Replace(',', '.');
            if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
                _levelSliders[i].Value = i == 1 ? Math.Round(50 * Math.Log(Math.Max(0.25, Math.Min(4, v)), 2)) : Math.Max(0, Math.Min(255, Math.Round(v)));
            ShowTones();
        }

        /// <summary>The tones changed: the table again, the panel, and the preview soon.</summary>
        private void TonesChanged()
        {
            var view = Current;
            view.ToneLut = view.Tones.IsNone ? null : view.Tones.Lut();
            ShowTones();
            RenderTonesSoon();
        }

        /// <summary>Only the last step of the preview again: the tones on what comes before them.</summary>
        private void RenderTonesSoon()
        {
            if (_tonesTimer == null)
            {
                _tonesTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
                _tonesTimer.Tick += (s, e) =>
                {
                    _tonesTimer.Stop();
                    var view = Current;
                    if (view.Pre == null) return;
                    var tone = view.ToneLut;
                    var pre = view.Pre;
                    var bgr = new byte[pre.Length];
                    for (int o = 0; o < pre.Length; o += 3)
                        for (int c = 0; c < 3; c++)
                            bgr[o + 2 - c] = ImageSaver.Srgb8[tone == null ? pre[o + c] : tone[c][pre[o + c]]];
                    view.Image = System.Windows.Media.Imaging.BitmapSource.Create(view.Width, view.Height, 96, 96, PixelFormats.Bgr24, null, bgr, view.Width * 3);
                    PreviewImage.Source = view.Image;
                };
            }
            _tonesTimer.Stop();
            _tonesTimer.Start();
        }

        private System.Windows.Threading.DispatcherTimer _tonesTimer;

        private void TonesResetClick(object sender, RoutedEventArgs e)
        {
            Current.Tones = new Tones();
            TonesChanged();
        }

        // ---- Eyedroppers ----

        private void DropperClick(object sender, RoutedEventArgs e)
        {
            _dropper = (string)((Button)sender).Tag;
            Overlay.Cursor = Cursors.Pen;
            Status($"Clicca nell'anteprima un punto che deve essere {(_dropper == "grigio" ? "grigio neutro" : _dropper)}");
        }

        /// <summary>
        /// A click with an eyedropper: the levels of the three channels set so that the tones of that point (a 3 × 3
        /// average, before the tones) become black, white, or a grey of their mean.
        /// </summary>
        private void Pick(Point p)
        {
            var view = Current;
            string dropper = _dropper;
            _dropper = null;
            Overlay.Cursor = Cursors.Cross;
            if (view.Pre == null) return;
            int px = (int)p.X, py = (int)p.Y;
            var e = new double[3];
            int n = 0;
            for (int y = Math.Max(0, py - 1); y <= Math.Min(view.Height - 1, py + 1); y++)
                for (int x = Math.Max(0, px - 1); x <= Math.Min(view.Width - 1, px + 1); x++, n++)
                    for (int c = 0; c < 3; c++) e[c] += ImageSaver.Srgb16[view.Pre[((long)y * view.Width + x) * 3 + c]] / 65535.0;
            for (int c = 0; c < 3; c++) e[c] /= Math.Max(1, n);
            var t = view.Tones;
            if (dropper == "nero")
                for (int c = 0; c < 3; c++) t.Black[c + 1] = Math.Min(e[c], t.White[c + 1] - 0.01);
            else if (dropper == "bianco")
                for (int c = 0; c < 3; c++) t.White[c + 1] = Math.Max(e[c], t.Black[c + 1] + 0.01);
            else
            {
                // Each channel's gamma so that its tone comes out as the mean: the colour cast goes, the brightness stays.
                var u = new double[3];
                for (int c = 0; c < 3; c++) u[c] = Math.Max(0.01, Math.Min(0.99, (e[c] - t.Black[c + 1]) / Math.Max(0.01, t.White[c + 1] - t.Black[c + 1])));
                double target = u.Average();
                for (int c = 0; c < 3; c++) t.Gamma[c + 1] = Math.Max(0.25, Math.Min(4, Math.Log(u[c]) / Math.Log(target)));
            }
            Status(dropper == "grigio" ? "Grigio neutro preso: la dominante è tolta" : $"Punto {dropper} preso");
            TonesChanged();
        }

        // ---- Curve ----

        private const double CurveSize = 200;

        private void ShowCurve()
        {
            var t = Current.Tones;
            var line = new PointCollection();
            for (int i = 0; i <= 100; i++)
            {
                double x = i / 100.0;
                line.Add(new Point(x * CurveSize, (1 - t.CurveAt(x)) * CurveSize));
            }
            CurveLine.Points = line;
            CurvePoints.Children.Clear();
            for (int i = 0; i < t.Curve.Count; i++)
            {
                var dot = new Ellipse { Width = 9, Height = 9, StrokeThickness = 1.5 };
                dot.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
                dot.SetResourceReference(Shape.FillProperty, i == _dragPoint && _dragOut ? "ErrorBrush" : "PanelBackground");
                Canvas.SetLeft(dot, t.Curve[i].X * CurveSize - 4.5);
                Canvas.SetTop(dot, (1 - t.Curve[i].Y) * CurveSize - 4.5);
                CurvePoints.Children.Add(dot);
            }
        }

        private (double X, double Y) CurveAt(MouseEventArgs e)
        {
            var p = e.GetPosition(CurveCanvas);
            return (p.X / CurveSize, 1 - p.Y / CurveSize);
        }

        private void CurveDown(object sender, MouseButtonEventArgs e)
        {
            var t = Current.Tones;
            var (x, y) = CurveAt(e);
            // A point near the click is taken; otherwise a new one goes on the curve there.
            _dragPoint = -1;
            for (int i = 0; i < t.Curve.Count; i++)
                if (Math.Abs(t.Curve[i].X - x) * CurveSize < 8 && Math.Abs(t.Curve[i].Y - y) * CurveSize < 8) _dragPoint = i;
            if (_dragPoint < 0)
            {
                x = Math.Max(0.01, Math.Min(0.99, x));
                int at = t.Curve.FindIndex(q => q.X > x);
                if (at <= 0 || x - t.Curve[at - 1].X < 0.02 || t.Curve[at].X - x < 0.02) return;
                t.Curve.Insert(at, (x, Math.Max(0, Math.Min(1, y))));
                _dragPoint = at;
            }
            _dragOut = false;
            CurveCanvas.CaptureMouse();
            TonesChanged();
        }

        private void CurveMove(object sender, MouseEventArgs e)
        {
            if (_dragPoint < 0) return;
            var t = Current.Tones;
            var (x, y) = CurveAt(e);
            int i = _dragPoint, last = t.Curve.Count - 1;
            // The two ends move only up and down; a point in between stays between its neighbours, or is dragged out.
            bool end = i == 0 || i == last;
            _dragOut = !end && (x < -0.08 || x > 1.08 || y < -0.08 || y > 1.08);
            if (end) x = t.Curve[i].X;
            else x = Math.Max(t.Curve[i - 1].X + 0.02, Math.Min(t.Curve[i + 1].X - 0.02, x));
            t.Curve[i] = (x, Math.Max(0, Math.Min(1, y)));
            TonesChanged();
        }

        private void CurveUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragPoint < 0) return;
            if (_dragOut) Current.Tones.Curve.RemoveAt(_dragPoint);
            _dragPoint = -1;
            _dragOut = false;
            CurveCanvas.ReleaseMouseCapture();
            TonesChanged();
        }
    }
}
