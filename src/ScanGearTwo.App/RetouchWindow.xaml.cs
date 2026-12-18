using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ScanGearTwo.AI;
using Path = System.IO.Path;

namespace ScanGearTwo.App
{
    /// <summary>
    /// Retouching of dust, hairs and scratches by hand, on a saved scan at its full resolution. Each stroke of the brush
    /// is filled when the button is released, from the border inwards and with the grain of a nearby patch
    /// (<see cref="DustRemoval.FillRegion"/>). Our detector can also mark the defects in red (<see cref="DustDetector"/>):
    /// the eraser takes off the wrong marks, then all the rest is repaired at once. The original file is left as it
    /// is: the result is saved as a copy.
    /// </summary>
    public partial class RetouchWindow : Window
    {
        /// <summary>Largest image the window opens: 100 million pixels (600 MB in 16 bit, 300 MB on screen).</summary>
        public const long MaxPixels = 100_000_000;

        /// <summary>
        /// One thing done, to undo: the pixels it changed with their values before (a fill changes only the pixels it
        /// fills), and the red marks it took off.
        /// </summary>
        private sealed class Step
        {
            public long[] Pixels;
            public ushort[] Before;
            public long[] Unmarked;
        }

        private readonly string _file;
        private RgbImage _image;
        private WriteableBitmap _bitmap, _marksBitmap;
        private byte[] _mask, _marks;   // the stroke being filled; the defects marked by the detector (1 = marked)
        private DustDetector _detector;
        private readonly List<Point> _points = new List<Point>();
        private readonly Stack<Step> _undo = new Stack<Step>();
        private bool _painting, _panning, _changed, _busy;
        private Point _panStart;
        private double _panX, _panY;

        public RetouchWindow(string file)
        {
            InitializeComponent();
            _file = file;
            Title = "Ritocco di polvere e graffi · " + Path.GetFileName(file);
            SourceInitialized += (s, e) => Theme.TitleBar(this);
            Loaded += async (s, e) => await Open();
            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) UndoClick(this, null);
            };
            Closing += (s, e) =>
            {
                if (_changed && MessageBox.Show(this, "Ci sono ritocchi non salvati. Chiudere lo stesso?", "Ritocco",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    e.Cancel = true;
            };
            Closed += (s, e) => _detector?.Dispose();
            BrushText.Text = $"{BrushSize.Value:0} px";
        }

        private async Task Open()
        {
            StatusText.Text = "Lettura del file…";
            try
            {
                _image = await Task.Run(() => RgbImage.Read(_file));
                if ((long)_image.Width * _image.Height > MaxPixels)
                {
                    StatusText.Text = "Immagine troppo grande per il ritocco: oltre 100 milioni di pixel.";
                    _image = null;
                    return;
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = ex.Message;
                return;
            }
            int w = _image.Width, h = _image.Height;
            _mask = new byte[(long)w * h];
            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr24, null);
            Show(0, 0, w, h);
            PictureImage.Source = _bitmap;
            PictureImage.Width = Paint.Width = w;
            PictureImage.Height = Paint.Height = h;
            // Start fitted to the window.
            double fit = Math.Min((Scroller.ActualWidth - 20) / w, (Scroller.ActualHeight - 20) / h);
            SetZoom(Math.Min(1, fit));
            UpdateButtons();
            StatusText.Text = $"{w} × {h} pixel. Passa il pennello sui difetti: al rilascio si riempiono con quello che c'è " +
                "intorno; oppure Trova difetti. Rotella: zoom; tasto destro o centrale trascinato: sposta; Ctrl+Z: annulla.";
        }

        private bool HasMarks => _marks != null && Array.IndexOf(_marks, (byte)1) >= 0;

        private void UpdateButtons()
        {
            bool open = _image != null && !_busy;
            FindButton.IsEnabled = open;
            RepairButton.IsEnabled = open && HasMarks;
            UndoButton.IsEnabled = open && _undo.Count > 0;
            SaveButton.IsEnabled = open && _undo.Count > 0;
        }

        /// <summary>Copies a rectangle of the red marks to the screen (palette: 0 clear, 1 red).</summary>
        private void ShowMarks(int x0, int y0, int width, int height)
        {
            if (_marksBitmap == null || width <= 0 || height <= 0) return;
            int w = _image.Width;
            _marksBitmap.WritePixels(new Int32Rect(x0, y0, width, height), _marks, w, y0 * w + x0);
        }

        /// <summary>The rectangle around some pixels, as x, y, width, height (width 0 if there are none).</summary>
        private (int X, int Y, int Width, int Height) Box(params long[][] sets)
        {
            int w = _image.Width, x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
            foreach (var set in sets)
                if (set != null)
                    foreach (long k in set)
                    {
                        int x = (int)(k % w), y = (int)(k / w);
                        x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                    }
            return x1 < 0 ? (0, 0, 0, 0) : (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        }

        private ushort[] Values(long[] pixels)
        {
            var values = new ushort[pixels.Length * 3];
            for (int i = 0; i < pixels.Length; i++) Array.Copy(_image.Pixels, pixels[i] * 3, values, i * 3, 3);
            return values;
        }

        // ---- The detector ----

        private async void FindClick(object sender, RoutedEventArgs e)
        {
            if (_image == null || _busy) return;
            var kind = (DustKind)Math.Max(0, KindChoice.SelectedIndex);   // the list is in the order of DustKind
            _busy = true;
            UpdateButtons();
            StatusText.Text = "Ricerca dei difetti…";
            try
            {
                var image = _image;
                var (marks, count) = await Task.Run(() =>
                {
                    if (_detector == null) _detector = new DustDetector();
                    return _detector.Find(image, kind, f => Dispatcher.BeginInvoke(new Action(() =>
                        StatusText.Text = $"Ricerca dei difetti… {f * 100:0} %")));
                });
                int w = image.Width, h = image.Height;
                _marks = marks;
                if (_marksBitmap == null)
                {
                    var palette = new BitmapPalette(new List<Color> { Colors.Transparent, Color.FromArgb(190, 255, 30, 50) });
                    _marksBitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Indexed8, palette);
                    MarksImage.Source = _marksBitmap;
                    MarksImage.Width = w;
                    MarksImage.Height = h;
                }
                ShowMarks(0, 0, w, h);
                StatusText.Text = count == 0 ? "Nessun difetto trovato." :
                    $"{count} difetti segnati in rosso ({_detector.Device}). Ingrandisci per controllarli: togli con la Gomma i " +
                    "segni sbagliati, poi Ripara segnati.";
            }
            catch (Exception ex) { StatusText.Text = ex.Message; }
            finally
            {
                _busy = false;
                UpdateButtons();
            }
        }

        private async void RepairClick(object sender, RoutedEventArgs e)
        {
            if (!HasMarks || _busy) return;
            var marked = new List<long>();
            for (long k = 0; k < _marks.LongLength; k++) if (_marks[k] != 0) marked.Add(k);
            var pixels = marked.ToArray();
            var step = new Step { Pixels = pixels, Before = Values(pixels), Unmarked = pixels };
            _busy = true;
            UpdateButtons();
            StatusText.Text = "Riparazione…";
            try
            {
                var image = _image;
                var marks = _marks;
                await Task.Run(() => DustDetector.Repair(image, marks, f => Dispatcher.BeginInvoke(new Action(() =>
                    StatusText.Text = $"Riparazione… {f * 100:0} %"))));
                Array.Clear(_marks, 0, _marks.Length);
                _undo.Push(step);
                _changed = true;
                var (x, y, width, height) = Box(pixels);
                Show(x, y, width, height);
                ShowMarks(x, y, width, height);
                StatusText.Text = "Riparati. Ctrl+Z li rimette com'erano, con i segni.";
            }
            catch (Exception ex) { StatusText.Text = ex.Message; }
            finally
            {
                _busy = false;
                UpdateButtons();
            }
        }

        /// <summary>Copies a rectangle of the image to the screen bitmap (8 bit, BGR).</summary>
        private void Show(int x0, int y0, int width, int height)
        {
            int w = _image.Width;
            var bgr = new byte[width * 3];
            for (int y = y0; y < y0 + height; y++)
            {
                long p = ((long)y * w + x0) * 3;
                for (int x = 0; x < width; x++, p += 3)
                {
                    bgr[x * 3] = (byte)((_image.Pixels[p + 2] + 128) / 257);
                    bgr[x * 3 + 1] = (byte)((_image.Pixels[p + 1] + 128) / 257);
                    bgr[x * 3 + 2] = (byte)((_image.Pixels[p] + 128) / 257);
                }
                _bitmap.WritePixels(new Int32Rect(x0, y, width, 1), bgr, bgr.Length, 0);
            }
        }

        // ---- Zoom and moving ----

        private void SetZoom(double z)
        {
            z = Math.Max(0.05, Math.Min(16, z));
            Zoom.ScaleX = Zoom.ScaleY = z;
            ZoomText.Text = $"zoom {z * 100:0} %";
            BrushRing.StrokeThickness = 1.5 / z;   // the ring stays thin on screen at any zoom
        }

        private void ScrollerWheel(object sender, MouseWheelEventArgs e)
        {
            if (_image == null) return;
            e.Handled = true;
            // Zoom around the point under the mouse.
            var before = e.GetPosition(Picture);
            double old = Zoom.ScaleX, z = old * (e.Delta > 0 ? 1.25 : 0.8);
            SetZoom(z);
            Picture.UpdateLayout();
            var screen = e.GetPosition(Scroller);
            Scroller.ScrollToHorizontalOffset(before.X * Zoom.ScaleX - screen.X);
            Scroller.ScrollToVerticalOffset(before.Y * Zoom.ScaleY - screen.Y);
        }

        // ---- The brush ----

        private double Radius => BrushSize.Value / 2;

        private static readonly Brush BrushInk = Frozen(Color.FromArgb(0x80, 0xFF, 0x30, 0x40)),
            EraserInk = Frozen(Color.FromArgb(0x80, 0x40, 0xA0, 0xFF));

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private void BrushSizeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (BrushText == null) return;
            BrushText.Text = $"{e.NewValue:0} px";
            BrushRing.Width = BrushRing.Height = e.NewValue;
        }

        private void PaintDown(object sender, MouseButtonEventArgs e)
        {
            if (_image == null) return;
            if (e.ChangedButton == MouseButton.Right || e.ChangedButton == MouseButton.Middle)
            {
                _panning = true;
                _panStart = e.GetPosition(Scroller);
                _panX = Scroller.HorizontalOffset;
                _panY = Scroller.VerticalOffset;
                Paint.CaptureMouse();
                return;
            }
            if (e.ChangedButton != MouseButton.Left || _busy) return;
            _painting = true;
            _points.Clear();
            Stroke.Points.Clear();
            Stroke.StrokeThickness = BrushSize.Value;
            Stroke.Stroke = EraserChip.IsChecked == true ? EraserInk : BrushInk;
            AddPoint(e.GetPosition(Paint));
            Paint.CaptureMouse();
        }

        private void PaintMove(object sender, MouseEventArgs e)
        {
            var p = e.GetPosition(Paint);
            BrushRing.Width = BrushRing.Height = BrushSize.Value;
            Canvas.SetLeft(BrushRing, p.X - Radius);
            Canvas.SetTop(BrushRing, p.Y - Radius);
            BrushRing.Visibility = Visibility.Visible;
            if (_panning)
            {
                var s = e.GetPosition(Scroller);
                Scroller.ScrollToHorizontalOffset(_panX - (s.X - _panStart.X));
                Scroller.ScrollToVerticalOffset(_panY - (s.Y - _panStart.Y));
            }
            else if (_painting) AddPoint(p);
        }

        private void PaintLeave(object sender, MouseEventArgs e)
        {
            if (!_painting && !_panning) BrushRing.Visibility = Visibility.Collapsed;
        }

        private void AddPoint(Point p)
        {
            _points.Add(p);
            Stroke.Points.Add(p);
        }

        private async void PaintUp(object sender, MouseButtonEventArgs e)
        {
            if (_panning)
            {
                _panning = false;
                Paint.ReleaseMouseCapture();
                return;
            }
            if (!_painting) return;
            _painting = false;
            Paint.ReleaseMouseCapture();
            var points = _points.ToArray();
            double r = Radius;
            int w = _image.Width, h = _image.Height;
            // The stroke as a mask: every pixel within r of its path.
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            void Mark(double cx, double cy)
            {
                for (int y = (int)Math.Floor(cy - r); y <= (int)Math.Ceiling(cy + r); y++)
                    for (int x = (int)Math.Floor(cx - r); x <= (int)Math.Ceiling(cx + r); x++)
                    {
                        if (x < 0 || y < 0 || x >= w || y >= h) continue;
                        double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                        if (dx * dx + dy * dy > r * r) continue;
                        _mask[(long)y * w + x] = 1;
                        x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                    }
            }
            for (int i = 0; i < points.Length; i++)
            {
                var a = points[i];
                var b = i + 1 < points.Length ? points[i + 1] : a;
                double length = (b - a).Length;
                int steps = Math.Max(1, (int)Math.Ceiling(length / Math.Max(1, r / 2)));
                for (int k = 0; k <= steps; k++) Mark(a.X + (b.X - a.X) * k / steps, a.Y + (b.Y - a.Y) * k / steps);
            }
            Stroke.Points.Clear();
            if (x1 < 0) return;
            // The pixels under the stroke, and the red marks there: done with, by either tool.
            var stroke = new List<long>();
            var unmarked = new List<long>();
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    long k = (long)y * w + x;
                    if (_mask[k] == 0) continue;
                    stroke.Add(k);
                    if (_marks != null && _marks[k] != 0)
                    {
                        _marks[k] = 0;
                        unmarked.Add(k);
                    }
                }
            if (EraserChip.IsChecked == true)
            {
                for (int y = y0; y <= y1; y++) Array.Clear(_mask, y * w + x0, x1 - x0 + 1);
                if (unmarked.Count == 0) return;
                _undo.Push(new Step { Unmarked = unmarked.ToArray() });
                ShowMarks(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
                UpdateButtons();
                return;
            }
            var pixels = stroke.ToArray();
            var step = new Step { Pixels = pixels, Before = Values(pixels), Unmarked = unmarked.ToArray() };
            int reach = (int)Math.Ceiling(r) + 2;
            _busy = true;
            await Task.Run(() => DustRemoval.FillRegion(_image, _mask, x0, y0, x1, y1, reach));
            _busy = false;
            for (int y = y0; y <= y1; y++) Array.Clear(_mask, y * w + x0, x1 - x0 + 1);
            _undo.Push(step);
            Show(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
            ShowMarks(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
            _changed = true;
            UpdateButtons();
        }

        private void UndoClick(object sender, RoutedEventArgs e)
        {
            if (_undo.Count == 0 || _busy) return;
            var step = _undo.Pop();
            if (step.Before != null)
                for (int i = 0; i < step.Pixels.Length; i++) Array.Copy(step.Before, i * 3, _image.Pixels, step.Pixels[i] * 3, 3);
            if (step.Unmarked != null && _marks != null)
                foreach (long k in step.Unmarked) _marks[k] = 1;
            var (x, y, width, height) = Box(step.Pixels, step.Unmarked);
            Show(x, y, width, height);
            ShowMarks(x, y, width, height);
            _changed = true;
            UpdateButtons();
        }

        // ---- Saving ----

        private async void SaveClick(object sender, RoutedEventArgs e)
        {
            string ext = Path.GetExtension(_file).ToLowerInvariant();
            string format = ext == ".png" ? ImageSaver.Png : ext == ".jpg" || ext == ".jpeg" ? ImageSaver.Jpeg : ImageSaver.Tiff;
            var dialog = new SaveFileDialog
            {
                Filter = ImageSaver.Filter(format),
                DefaultExt = ImageSaver.Extension(format),
                FileName = Path.GetFileNameWithoutExtension(_file) + "-ritoccata" + ImageSaver.Extension(format),
                InitialDirectory = Path.GetDirectoryName(_file),
            };
            if (dialog.ShowDialog(this) != true) return;
            string path = dialog.FileName;
            if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(_file), StringComparison.OrdinalIgnoreCase))
            {
                StatusText.Text = "Scegli un nome diverso dall'originale: l'originale resta com'è.";
                return;
            }
            SaveButton.IsEnabled = false;
            StatusText.Text = "Salvataggio…";
            try
            {
                var image = _image;
                await Task.Run(() =>
                {
                    var saver = new ImageSaver(path, format, image.Width, image.Height, image.Dpi > 0 ? image.Dpi : 300, encoded: true);
                    try
                    {
                        var row = new ushort[image.Width * 3];
                        for (int y = 0; y < image.Height; y++)
                        {
                            Array.Copy(image.Pixels, (long)y * row.Length, row, 0, row.Length);
                            saver.Row(y, row);
                        }
                        saver.Finish();
                    }
                    finally { saver.Dispose(); }
                });
                _changed = false;
                StatusText.Text = $"Salvata in {path}";
            }
            catch (Exception ex) { StatusText.Text = ex.Message; }
            finally { SaveButton.IsEnabled = true; }
        }
    }
}
