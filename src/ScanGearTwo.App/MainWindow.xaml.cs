using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;
using ScanGearTwo.Device;
using Path = System.IO.Path;

namespace ScanGearTwo.App
{
    public partial class MainWindow : Window
    {
        /// <summary>Resolution of the flatbed preview: the whole glass in about a second of reading, 569 × 783 pixels.</summary>
        private const int PreviewDpi = 67;

        /// <summary>Exposure of the second read of a multi-exposure, times the normal one.</summary>
        private const double LongExposure = 4;

        /// <summary>Smallest side of a selection, in 1/3200": 1/20".</summary>
        private const int MinSide = 160;

        /// <summary>What the window shows for one source: its preview, the selection, and for film the frames chosen.</summary>
        private sealed class View
        {
            public BitmapSource Image;
            public int Width, Height;

            /// <summary>The preview as read, linear RGB 16 bit: shown as it is, or inverted as a negative.</summary>
            public ushort[] Linear;

            /// <summary>Film: the inversion measured in each window of <see cref="Windows"/>, for a negative.</summary>
            public NegativeInverter[] Inverters;

            /// <summary>Film: the manual corrections of each window (one entry when there are no windows).</summary>
            public ToneAdjust[] Adjust;

            /// <summary>The selected area in preview pixels, or null.</summary>
            public Rect? Selection;

            /// <summary>
            /// Film: what the holder carries and the window of each frame or slide, from the preview (null before one),
            /// and the frames chosen.
            /// </summary>
            public string Content;
            public (int X, int Y, int Width, int Height)[] Windows;
            public readonly SortedSet<int> Frames = new SortedSet<int>();

            /// <summary>The preview as corrected before the tones (for the histogram and the eyedroppers), and its histogram.</summary>
            public ushort[] Pre;
            public int[][] Histogram;

            /// <summary>The backlight correction measured on it, and the faded-colour tables (<see cref="MainWindow.FadeAt"/>).</summary>
            public Corrections.Backlight Backlight;
            public ushort[][] FadeAll;
            public ushort[][][] FadeWindows;

            /// <summary>Levels and curve, and their table (null when they change nothing).</summary>
            public Tones Tones = new Tones();
            public ushort[][] ToneLut;

            /// <summary>How its scans are saved: quarter turns clockwise after the mirror.</summary>
            public int Turns;
            public bool Mirror;
        }

        private readonly AppSettings _settings = AppSettings.Load();
        private readonly string _dll = CanonDll.Find();
        /// <summary>The previews of the three modes: negative and slide each keep their own read of the holder.</summary>
        private readonly View _flatbedView = new View(), _negativeView = new View(), _slideView = new View();
        private bool _film;
        private Point _dragStart;
        private bool _dragging, _dragMoved, _busy;

        /// <summary>Cancellation of the scan in progress (preview, scan or photocopy), or null.</summary>
        private CancellationTokenSource _cancel;

        /// <summary>The front buttons, watched while no job runs; null without the Canon DLL.</summary>
        private readonly ButtonWatcher _buttons;

        /// <summary>How long the window waits for ScanGearTwo Tasti to let the scanner go (it may be loading the firmware).</summary>
        private static readonly TimeSpan HelperWait = TimeSpan.FromSeconds(15);

        private readonly TimeEstimate _times;

        public MainWindow()
        {
            InitializeComponent();
            _times = new TimeEstimate(_settings.TimeFactors);
            BuildAdjustRows();
            BuildTonesPanel();
            SizeChanged += (s, e) => KeepPanelInside();
            (_settings.CopyGray ? CopyGray : CopyColour).IsChecked = true;
            (_settings.CopyFit ? CopyFit : CopyActual).IsChecked = true;
            Closed += (s, e) => _enhancer.Dispose();
            ShowChoices();
            ShowPresets();
            PreviewKeyDown += ShortcutKey;
            SourceInitialized += (s, e) => Theme.TitleBar(this);
            Closing += (s, e) => _settings.Save();
            if (_dll == null)
            {
                Error("CNQL3203.DLL del pacchetto Canon non trovata: serve per il firmware e le tabelle.");
                return;
            }
            _buttons = new ButtonWatcher(_dll, b => Dispatcher.BeginInvoke(new Action(() => OnButton(b))))
            {
                Log = line => Debug.WriteLine(line),
                LampOffAfter = TimeSpan.FromMinutes(_settings.LampMinutes),
            };
            Loaded += async (s, e) =>
            {
                // ScanGearTwo Tasti, if it runs, has the scanner while the app is closed: it lets it go first.
                if (!await Task.Run(() => ScannerHandover.TakeFromHelper(HelperWait)))
                    Error("ScanGearTwo Tasti non ha lasciato lo scanner: chiudilo dall'icona accanto all'orologio.");
                _buttons.Start();
                // Opened by a front button: the last preview gives its areas, a new one would only delay the job.
                var button = App.StartButton;
                if (button == ScannerButton.None || _settings.StartPreview != AppSettings.StartNew) ShowStartPreview();
                if (button != ScannerButton.None) OnButton(button);
            };
            Closed += (s, e) => _buttons.Dispose();
        }

        private View Current => _film ? FilmView : _flatbedView;

        /// <summary>The film preview of the film mode chosen (negative or slide), shown when in film.</summary>
        private View FilmView => _settings.FilmNegative ? _negativeView : _slideView;

        /// <summary>Every preview with what it is: flatbed or film, and its name on disk (<see cref="LastPreview"/>).</summary>
        private (View View, bool Film, string Key)[] AllViews => new[]
        {
            (_flatbedView, false, LastPreview.Flatbed), (_negativeView, true, LastPreview.Negative), (_slideView, true, LastPreview.Slide),
        };

        /// <summary>Units of 1/3200" per preview pixel.</summary>
        private double Scale => 3200.0 / (_film ? FilmJob.PreviewDpi : PreviewDpi);

        /// <summary>Size of what the preview covers, in 1/3200": the glass, or the film window.</summary>
        private int AreaWidth => _film ? Film.WindowWidth : ScanSettings.MaxWidth;
        private int AreaHeight => _film ? Film.PreviewHeight : ScanSettings.MaxHeight;

        private int Dpi => _film ? _settings.FilmDpi : _settings.Dpi;

        private static void Check(Panel choices, string tag)
        {
            var chips = choices.Children.OfType<RadioButton>().Where(c => c.Visibility == Visibility.Visible).ToList();
            (chips.FirstOrDefault(c => (string)c.Tag == tag) ?? chips[0]).IsChecked = true;
        }

        private void ChoiceChanged(object sender, RoutedEventArgs e)
        {
            var chip = (RadioButton)sender;
            if (chip.GroupName == "dpi")
            {
                bool other = (string)chip.Tag == "altra";
                FreeDpiRow.Visibility = other ? Visibility.Visible : Visibility.Collapsed;
                if (_quiet) return;
                if (other)
                {
                    FreeDpiBox.Text = Dpi.ToString();
                    ShowFreeDpiNote();
                    FreeDpiBox.Focus();
                }
                else SetDpi(int.Parse((string)chip.Tag));
            }
            else _settings.Format = (string)chip.Tag;
            if (IsLoaded) UpdateArea();
        }

        private void CopyChanged(object sender, RoutedEventArgs e)
        {
            _settings.CopyGray = CopyGray.IsChecked == true;
            _settings.CopyFit = CopyFit.IsChecked == true;
        }

        // ---- Mode ----

        /// <summary>Set while a choice is made by the program (after a preview), not by a click: no redrawing.</summary>
        private bool _quiet;

        /// <summary>
        /// A mode chosen in the bar. Negative and slide each show their own film preview, the last one read in that
        /// mode (none yet: the placeholder).
        /// </summary>
        private void ModeChanged(object sender, RoutedEventArgs e)
        {
            string mode = (string)((RadioButton)sender).Tag;
            bool film = mode != "piano";
            if (film) _settings.FilmNegative = mode == "negativo";
            if (!IsLoaded) return;
            if (film != _film) SetMode(film);
            else
            {
                ShowModeSettings();
                FilmKindChanged();
            }
        }

        private void SetMode(bool film)
        {
            _film = film;
            _settings.Film = film;
            ShowModeSettings();
            Dpi200.Visibility = film ? Visibility.Collapsed : Visibility.Visible;
            ShowDpi();
            PlaceholderText.Text = film ? "Premi Anteprima per vedere cosa c'è nella guida." : "Premi Anteprima per vedere cosa c'è sul vetro.";
            SetHelp(AreaHelp, film ? "Clicca un fotogramma nell'anteprima per sceglierlo (anche più d'uno), o trascina per un'area libera."
                : "Trascina sull'anteprima per scegliere l'area; un clic la toglie.");
            ShowPreview();
        }

        /// <summary>The settings column shows only what the mode uses.</summary>
        private void ShowModeSettings()
        {
            bool negative = _film && _settings.FilmNegative;
            ModeTitle.Text = !_film ? "Piano" : negative ? "Negativo" : "Diapositiva";
            SetHelp(ModeHelp, !_film ? "Appoggia l'originale sul vetro, a faccia in giù, e chiudi il coperchio."
                : (negative ? "Metti la striscia di negativi nella guida per pellicola" : "Metti le diapositive (o una striscia di positivi) nella guida per pellicola") +
                  " e togli il tappetino bianco dal coperchio. La lampada del piano si spegne; tornando al piano si riscalda di nuovo.");
            MonochromeCheck.Visibility = negative ? Visibility.Visible : Visibility.Collapsed;
            ExposureTab.Visibility = _film ? Visibility.Visible : Visibility.Collapsed;
            CopySection.Visibility = _film ? Visibility.Collapsed : Visibility.Visible;
            FindPhotosCheck.Visibility = DescreenSection.Visibility = _film ? Visibility.Collapsed : Visibility.Visible;
            ShowScanButton();
            KeepTabShown();
        }

        /// <summary>
        /// With a folder for the mode the main button saves there at once, and the arrow offers to choose name and folder;
        /// without one (a disk no longer there) the main button asks.
        /// </summary>
        private void ShowScanButton()
        {
            string folder = _settings.Folder;
            bool direct = FolderUsable(folder);
            ScanText.Text = direct ? "Scansiona" : "Scansiona e salva…";
            System.Windows.Automation.AutomationProperties.SetName(ScanButton, ScanText.Text);
            ScanButton.ToolTip = direct ? $"Salva subito in {folder} (Ctrl+S)" : "Scegli nome e cartella, poi scansiona (Ctrl+S)";
            ScanMoreButton.Visibility = direct ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>A folder that exists, or that can be made on a drive that is there.</summary>
        private static bool FolderUsable(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return false;
            try
            {
                return Directory.Exists(folder) || Directory.Exists(Path.GetPathRoot(Path.GetFullPath(folder)));
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>A hidden tab cannot stay chosen: the first one is shown instead.</summary>
        private void KeepTabShown()
        {
            if (ScanTabs.SelectedItem is TabItem tab && tab.Visibility == Visibility.Visible) return;
            ScanTabs.SelectedIndex = 0;
        }

        /// <summary>The help text of a "?" (in its tooltip, wrapped).</summary>
        private void SetHelp(ContentControl help, string text) =>
            help.ToolTip = new TextBlock { Text = text, Style = (Style)FindResource("HelpText") };

        private void MonochromeChanged(object sender, RoutedEventArgs e)
        {
            _settings.FilmMonochrome = MonochromeCheck.IsChecked == true;
            if (IsLoaded) FilmKindChanged(redraw: true);
        }

        /// <summary>
        /// Negative or slide chosen: the preview of that mode is shown. Black and white changed (<paramref name="redraw"/>):
        /// the negative is drawn again the new way.
        /// </summary>
        private void FilmKindChanged(bool redraw = false)
        {
            if (_quiet) return;
            var view = FilmView;
            if (view.Linear != null && (redraw || view.Image == null)) Render(view, film: true);
            if (_film) ShowPreview();
        }

        private void ExposureChanged(object sender, RoutedEventArgs e)
        {
            _settings.MultiExposure = (string)((RadioButton)sender).Tag == "multi";
            if (IsLoaded) UpdateArea();
        }

        // ---- Settings ----

        /// <summary>The general settings (folders, temporary files, theme), in their own window.</summary>
        private void SettingsChecked(object sender, RoutedEventArgs e) => Dispatcher.BeginInvoke(new Action(() =>
        {
            new SettingsWindow(_settings) { Owner = this }.ShowDialog();
            SettingsToggle.IsChecked = false;
            _settings.Save();
            if (_buttons != null) _buttons.LampOffAfter = TimeSpan.FromMinutes(_settings.LampMinutes);
            ShowScanButton();
        }));

        // ---- Preview ----

        private async void PreviewClick(object sender, RoutedEventArgs e)
        {
            if (_dll == null || _busy) return;
            var view = Current;
            bool film = _film;
            string kind = PreviewKind;
            double guess = PreviewGuess();
            SetBusy(true);
            var clock = Stopwatch.StartNew();
            try
            {
                ushort[] linear = null;
                int w = 0, h = 0;
                string content = null;
                (int X, int Y, int Width, int Height)[] windows = null;
                var settings = film ? FilmJob.PreviewSettings() : new ScanSettings { Dpi = PreviewDpi };
                string notes = await Run(settings, film, (width, height) => { w = width; h = height; linear = new ushort[w * h * 3]; },
                    (y, rgb) => Array.Copy(rgb, 0, linear, (long)y * w * 3, w * 3),
                    job =>
                    {
                        content = job.Content;
                        windows = job.Windows;
                    });
                // Only the places that hold a slide (all, if none looks held: the read did see mounts); mounts do not all
                // open where Canon's do: each window is fitted to its opening.
                if (film && content == Film.SlideContent && windows != null)
                {
                    var held = Film.HeldSlides(linear, w, h, settings.Dpi);
                    windows = Film.FitOpenings(linear, w, h, settings.Dpi, held.Length > 0 ? held : windows);
                }
                // The mode chosen stays, except that slides in their mounts are positives: the read goes to the slide
                // preview, and the negative one stays as it was.
                if (film && content == Film.SlideContent && _settings.FilmNegative)
                {
                    _quiet = true;
                    Check(ModeChoices, "diapositiva");
                    _quiet = false;
                    view = FilmView;
                }
                view.Linear = linear;
                view.Content = content;
                view.Windows = windows;
                view.Width = w;
                view.Height = h;
                view.Selection = null;
                view.Frames.Clear();
                view.Adjust = Enumerable.Repeat(ToneAdjust.None, Math.Max(1, windows?.Length ?? 0)).ToArray();
                SaveLastPreview(view);
                if (!film) FindPhotos(view);
                if (film && _settings.FilmNegative)
                {
                    // A negative strip with no orange mask is black and white; it can be changed afterwards.
                    _quiet = true;
                    MonochromeCheck.IsChecked = LooksMonochrome(view);
                    _quiet = false;
                }
                _times.Learn(kind, guess, clock.Elapsed.TotalSeconds);
                Render(view, film);
                if (view == Current) ShowPreview();
                if (film || view.Windows == null)
                    Status("Anteprima pronta" + (film ? ": " + (content == Film.SlideContent ? "diapositive" : "striscia di fotogrammi") : "") + notes);
            }
            catch (OperationCanceledException) { Status("Anteprima annullata"); }
            catch (Exception ex) { Error(ex.Message); }
            finally { SetBusy(false); }
        }

        /// <summary>
        /// Whether the film of a preview looks like a black-and-white negative: most of its windows, measured in colour,
        /// have no orange mask (<see cref="NegativeInverter.LooksMonochrome"/>).
        /// </summary>
        private static bool LooksMonochrome(View view)
        {
            int unit = 3200 / FilmJob.PreviewDpi;
            var windows = view.Windows?.Length > 0 ? view.Windows : new[] { (X: 0, Y: 0, Width: view.Width * unit, Height: view.Height * unit) };
            var measured = windows.Select(f => NegativeInverter.Measure(view.Linear, view.Width, view.Height,
                f.X / unit, f.Y / unit, f.Width / unit, f.Height / unit)).ToList();
            foreach (var m in measured) Debug.WriteLine($"Riconoscimento b/n: {m}, {(m.LooksMonochrome ? "senza" : "con")} maschera");
            return measured.Count(m => m.LooksMonochrome) * 2 > measured.Count;
        }

        /// <summary>A film row at <paramref name="y"/> inverted if a negative, then with the corrections of its window.</summary>
        private static void Correct(View view, bool negative, int y, ushort[] row, int pixels)
        {
            int n = WindowAt(view, y);
            if (negative) view.Inverters[Math.Min(n, view.Inverters.Length - 1)].Row(row, pixels);
            view.Adjust?[Math.Min(n, view.Adjust.Length - 1)].Row(row, pixels);
        }

        /// <summary>
        /// The window (index) for a row at <paramref name="y"/> (film coordinates): the one the row falls in, or the
        /// nearest one, so that a frame comes out the same in the preview, alone, or in a selection.
        /// </summary>
        private static int WindowAt(View view, int y)
        {
            var windows = view.Windows;
            if (windows == null || windows.Length == 0) return 0;
            int best = 0, distance = int.MaxValue;
            for (int n = 0; n < windows.Length; n++)
            {
                var f = windows[n];
                int d = y < f.Y ? f.Y - y : y >= f.Y + f.Height ? y - (f.Y + f.Height) + 1 : 0;
                if (d < distance) (best, distance) = (n, d);
            }
            return best;
        }

        // ---- Manual corrections (film) ----

        /// <summary>The corrections in the panel, in the order of <see cref="ToneAdjust.Values"/>: label and hint.</summary>
        private static readonly (string Label, string Hint)[] AdjustNames =
        {
            ("Luminosità", "− più scura, + più chiara (i mezzi toni; nero e bianco restano)"),
            ("Contrasto", "− più morbida, + più dura (nero e bianco restano)"),
            ("Saturazione", "− verso il grigio, + colori più vivi"),
            ("Temperatura", "− più fredda (blu), + più calda (rosso)"),
            ("Tinta", "− più verde, + più magenta"),
        };

        private Slider[] _adjustSliders;
        private TextBox[] _adjustBoxes;
        private bool _showingAdjust;
        private System.Windows.Threading.DispatcherTimer _renderTimer;

        /// <summary>One row per correction in the floating panel: name, slider from −100 to +100, box for the value.</summary>
        private void BuildAdjustRows()
        {
            _adjustSliders = new Slider[AdjustNames.Length];
            _adjustBoxes = new TextBox[AdjustNames.Length];
            for (int i = 0; i < AdjustNames.Length; i++)
            {
                AdjustRows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var label = new TextBlock { Text = AdjustNames[i].Label, VerticalAlignment = VerticalAlignment.Center, ToolTip = AdjustNames[i].Hint };
                var slider = new Slider
                {
                    Minimum = -100, Maximum = 100, SmallChange = 1, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true,
                    Tag = i, ToolTip = AdjustNames[i].Hint, Margin = new Thickness(0, 3, 8, 3),
                };
                var box = new TextBox { Text = "0", Tag = i, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                slider.ValueChanged += AdjustSliderChanged;
                box.KeyDown += (s, e) => { if (e.Key == Key.Enter) AdjustBoxCommit((TextBox)s); };
                box.LostKeyboardFocus += (s, e) => AdjustBoxCommit((TextBox)s);
                box.GotKeyboardFocus += (s, e) => ((TextBox)s).SelectAll();
                foreach (var (element, column) in new (UIElement, int)[] { (label, 0), (slider, 1), (box, 2) })
                {
                    Grid.SetRow(element, i);
                    Grid.SetColumn(element, column);
                    AdjustRows.Children.Add(element);
                }
                _adjustSliders[i] = slider;
                _adjustBoxes[i] = box;
            }
        }

        /// <summary>Indices of the windows the panel acts on: the chosen photos.</summary>
        private int[] AdjustTargets()
        {
            int count = FilmView.Adjust?.Length ?? 0;
            return FilmView.Frames.Select(n => n - 1).Where(i => i < count).ToArray();
        }

        /// <summary>Shows the panel over a film preview and puts it on the corrections of the first chosen photo.</summary>
        private void ShowAdjust()
        {
            var view = FilmView;
            bool show = _film && view.Linear != null && view.Adjust != null;
            AdjustPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) return;
            var targets = AdjustTargets();
            AdjustTarget.Text = targets.Length == 0 ? "Clicca una foto nell'anteprima per regolarla; con più foto scelte le regolazioni valgono per tutte."
                : targets.Length == 1 ? $"{FrameName(false)} {targets[0] + 1}"
                : $"{FrameName(true)} {string.Join(", ", targets.Select(i => i + 1))}: le modifiche valgono per tutte";
            AdjustRows.IsEnabled = AdjustReset.IsEnabled = targets.Length > 0;
            var values = targets.Length > 0 ? view.Adjust[targets[0]].Values : ToneAdjust.None.Values;
            _showingAdjust = true;
            for (int i = 0; i < values.Length; i++)
            {
                _adjustSliders[i].Value = Math.Round(values[i] * 100);
                _adjustBoxes[i].Text = Number(values[i] * 100);
            }
            _showingAdjust = false;
        }

        private static string Number(double v) => v > 0 ? $"+{v:0}" : $"{v:0}";

        /// <summary>A slider moved: that correction, and only that one, changes on every chosen photo.</summary>
        private void AdjustSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            var slider = (Slider)sender;
            int index = (int)slider.Tag;
            _adjustBoxes[index].Text = Number(slider.Value);
            if (_showingAdjust || !IsLoaded || FilmView.Adjust == null) return;
            foreach (int i in AdjustTargets()) FilmView.Adjust[i] = FilmView.Adjust[i].With(index, slider.Value / 100);
            RenderSoon();
        }

        /// <summary>A value typed in a box: moves its slider (which applies it), or puts the box back if it is not a number.</summary>
        private void AdjustBoxCommit(TextBox box)
        {
            var slider = _adjustSliders[(int)box.Tag];
            string text = box.Text.Trim().Replace("+", "");
            if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out double v))
                slider.Value = Math.Max(-100, Math.Min(100, Math.Round(v)));
            box.Text = Number(slider.Value);
        }

        private void AdjustResetClick(object sender, RoutedEventArgs e)
        {
            if (FilmView.Adjust == null) return;
            foreach (int i in AdjustTargets()) FilmView.Adjust[i] = ToneAdjust.None;
            ShowAdjust();
            RenderSoon();
        }

        /// <summary>Redraws the film preview once the corrections have been still for a moment.</summary>
        private void RenderSoon()
        {
            if (_renderTimer == null)
            {
                _renderTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                _renderTimer.Tick += (s, e) =>
                {
                    _renderTimer.Stop();
                    Render(FilmView, film: true);
                    if (_film) PreviewImage.Source = FilmView.Image;
                    ShowTones();
                };
            }
            _renderTimer.Stop();
            _renderTimer.Start();
        }

        // The panel floats: dragged by its title and kept inside the preview area; its button folds it to the title.

        private Point _panelGrab;
        private bool _panelDragging;

        private void AdjustHeaderDown(object sender, MouseButtonEventArgs e)
        {
            _panelGrab = e.GetPosition((UIElement)FloatingPanels.Parent);
            _panelDragging = true;
            ((UIElement)sender).CaptureMouse();
            e.Handled = true;
        }

        private void AdjustHeaderMove(object sender, MouseEventArgs e)
        {
            if (!_panelDragging) return;
            var p = e.GetPosition((UIElement)FloatingPanels.Parent);
            FloatingMove.X += p.X - _panelGrab.X;
            FloatingMove.Y += p.Y - _panelGrab.Y;
            _panelGrab = p;
            KeepPanelInside();
        }

        private void AdjustHeaderUp(object sender, MouseButtonEventArgs e)
        {
            _panelDragging = false;
            ((UIElement)sender).ReleaseMouseCapture();
        }

        /// <summary>Keeps the panels whole inside the preview area. They rest at the top right; the transform moves them from there.</summary>
        private void KeepPanelInside()
        {
            var area = (FrameworkElement)FloatingPanels.Parent;
            var m = FloatingPanels.Margin;
            double minX = Math.Min(0, -(area.ActualWidth - FloatingPanels.ActualWidth - m.Left - m.Right));
            double maxY = Math.Max(0, area.ActualHeight - FloatingPanels.ActualHeight - m.Top - m.Bottom);
            FloatingMove.X = Math.Max(minX, Math.Min(0, FloatingMove.X));
            FloatingMove.Y = Math.Max(0, Math.Min(maxY, FloatingMove.Y));
        }

        private void AdjustFoldClick(object sender, RoutedEventArgs e) => Fold(AdjustBody, AdjustFold);

        private void RetouchFoldClick(object sender, RoutedEventArgs e) => Fold(RetouchBody, RetouchFold);

        private static void Fold(UIElement body, Button button)
        {
            bool fold = body.Visibility == Visibility.Visible;
            body.Visibility = fold ? Visibility.Collapsed : Visibility.Visible;
            button.Content = fold ? "+" : "–";
            button.ToolTip = fold ? "Apri" : "Riduci";
        }

        private void ShowPreview()
        {
            var view = Current;
            bool has = view.Image != null;
            PreviewImage.Source = view.Image;
            if (has)
            {
                PreviewImage.Width = Overlay.Width = view.Width;
                PreviewImage.Height = Overlay.Height = view.Height;
            }
            PreviewArea.Visibility = PreviewTools.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            Placeholder.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            ShowTurn();
            ShowTones();
            ShowSelection();
            ShowFrames();
            UpdateArea();
        }

        // ---- Frames (film) ----

        private int FrameCount => Current.Windows?.Length ?? 0;

        /// <summary>
        /// Window of frame, slide or photo <paramref name="n"/>, in 1/3200" from the corner of what the preview covers,
        /// as the preview found it.
        /// </summary>
        private (int X, int Y, int Width, int Height) FrameWindow(int n) => Current.Windows[n - 1];

        private string FrameName(bool plural) => !_film ? "Foto" : FilmView.Content == Film.SlideContent
            ? (plural ? "Diapositive" : "Diapositiva") : (plural ? "Fotogrammi" : "Fotogramma");

        /// <summary>The frame under a point of the preview, or 0.</summary>
        private int FrameAt(Point p)
        {
            for (int n = 1; n <= FrameCount; n++)
            {
                var (x, y, w, h) = FrameWindow(n);
                if (new Rect(x / Scale, y / Scale, w / Scale, h / Scale).Contains(p)) return n;
            }
            return 0;
        }

        /// <summary>The frames of the holder drawn on the preview, the chosen ones in the accent colour.</summary>
        private void ShowFrames()
        {
            FrameLayer.Children.Clear();
            var view = Current;
            if (view.Image == null) return;
            // The preview is shrunk a lot to fit: lines and numbers in proportion to it.
            double line = Math.Max(1.5, view.Height / 400.0), font = Math.Max(12, view.Height / 45.0);
            for (int n = 1; n <= FrameCount; n++)
            {
                var (x, y, w, h) = FrameWindow(n);
                bool chosen = view.Frames.Contains(n);
                var box = new Rectangle { Width = w / Scale, Height = h / Scale, StrokeThickness = chosen ? line * 2 : line };
                box.SetResourceReference(Shape.StrokeProperty, chosen ? "AccentBrush" : "SecondaryTextBrush");
                Canvas.SetLeft(box, x / Scale);
                Canvas.SetTop(box, y / Scale);
                FrameLayer.Children.Add(box);
                var label = new TextBlock
                {
                    Text = n.ToString(), FontSize = font, FontWeight = FontWeights.SemiBold, Padding = new Thickness(font / 3, 0, font / 3, 0),
                    Foreground = Brushes.White,
                };
                label.SetResourceReference(TextBlock.BackgroundProperty, chosen ? "AccentBrush" : "ShadeBrush");
                // The preview may be turned or mirrored: the numbers stay upright.
                label.RenderTransformOrigin = new Point(0.5, 0.5);
                label.RenderTransform = new TransformGroup
                {
                    Children = { new RotateTransform(-90 * view.Turns), new ScaleTransform(view.Mirror ? -1 : 1, 1) },
                };
                Canvas.SetLeft(label, x / Scale + line * 2);
                Canvas.SetTop(label, y / Scale + line * 2);
                FrameLayer.Children.Add(label);
            }
        }

        // ---- Selection ----

        private Point Clamp(Point p) => new Point(Math.Max(0, Math.Min(Current.Width, p.X)), Math.Max(0, Math.Min(Current.Height, p.Y)));

        private void OverlayDown(object sender, MouseButtonEventArgs e)
        {
            if (_busy) return;
            if (_dropper != null)
            {
                Pick(e.GetPosition(Overlay));
                return;
            }
            _dragStart = Clamp(e.GetPosition(Overlay));
            _dragging = true;
            _dragMoved = false;
            Overlay.CaptureMouse();
        }

        private void OverlayMove(object sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            var r = new Rect(_dragStart, Clamp(e.GetPosition(Overlay)));
            if (!_dragMoved && r.Width < 3 && r.Height < 3) return;
            _dragMoved = true;
            Current.Selection = r;
            Current.Frames.Clear();
            ShowSelection();
            ShowFrames();
            UpdateArea();
        }

        private void OverlayUp(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            _dragging = false;
            Overlay.ReleaseMouseCapture();
            var view = Current;
            // A click: a frame chosen or left, or back to the whole area. A drag too small to see counts as none.
            if (!_dragMoved || view.Selection is Rect r && (r.Width < 3 || r.Height < 3))
            {
                view.Selection = null;
                int n = FrameAt(_dragStart);
                if (n > 0 && !view.Frames.Remove(n)) view.Frames.Add(n);
            }
            // On the flatbed the faded colours are measured on the area chosen.
            if (!_film && _settings.Fade > 0 && view.Linear != null)
            {
                Render(view, false);
                PreviewImage.Source = view.Image;
            }
            ShowSelection();
            ShowFrames();
            UpdateArea();
        }

        private void ShowSelection()
        {
            var view = Current;
            if (view.Selection is Rect r)
            {
                Canvas.SetLeft(SelectionBox, r.X);
                Canvas.SetTop(SelectionBox, r.Y);
                SelectionBox.Width = r.Width;
                SelectionBox.Height = r.Height;
                SelectionBox.StrokeThickness = Math.Max(1.5, view.Height / 400.0);
                SelectionBox.Visibility = Visibility.Visible;
                Shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude,
                    new RectangleGeometry(new Rect(0, 0, view.Width, view.Height)), new RectangleGeometry(r));
            }
            else
            {
                SelectionBox.Visibility = Visibility.Collapsed;
                Shade.Data = null;
            }
        }

        private ScanSettings NewSettings(int dpi) => _film ? Film.Settings(dpi) : new ScanSettings { Dpi = dpi };

        /// <summary>The area to scan in 1/3200", from the selection on the preview, at the given resolution.</summary>
        private ScanSettings Area(int dpi)
        {
            var s = NewSettings(dpi);
            if (Current.Selection is Rect r)
            {
                double k = Scale;
                s.X = Math.Min((int)Math.Round(r.X * k), AreaWidth - MinSide);
                s.Y = Math.Min((int)Math.Round(r.Y * k), AreaHeight - MinSide);
                s.Width = Math.Min(Math.Max((int)Math.Round(r.Width * k), MinSide), AreaWidth - s.X);
                s.Height = Math.Min(Math.Max((int)Math.Round(r.Height * k), MinSide), AreaHeight - s.Y);
            }
            return s;
        }

        /// <summary>What a scan reads: one area, or one per chosen frame, with the suffix of its file name.</summary>
        private List<(ScanSettings Settings, string Suffix)> Areas(int dpi)
        {
            dpi = ReadDpi(dpi, _film);
            if (Current.Frames.Count > 0)
                return Current.Frames.Select(n =>
                {
                    var s = NewSettings(dpi);
                    (s.X, s.Y, s.Width, s.Height) = FrameWindow(n);
                    return (s, "-" + n);
                }).ToList();
            return new List<(ScanSettings, string)> { (Area(dpi), "") };
        }

        private void UpdateArea()
        {
            ShowAdjust();
            var view = Current;
            var areas = Areas(Dpi);
            ShowTimes(areas);
            // Photos found on the glass differ in size: the largest one is shown.
            var s = areas.OrderByDescending(a => (long)a.Settings.Width * a.Settings.Height).First().Settings;
            bool same = areas.All(a => a.Settings.Width == s.Width && a.Settings.Height == s.Height);
            string what = view.Frames.Count > 0 ? $"{FrameName(view.Frames.Count > 1)} {string.Join(", ", view.Frames)}"
                : view.Selection != null ? "Selezione" : _film ? "Tutta la guida" : "Tutto il piano";
            AreaText.Text = what + (same ? ": " : ", la più grande: ") + $"{s.Width * 25.4 / 3200:0} × {s.Height * 25.4 / 3200:0} mm" +
                (areas.Count > 1 && same ? " ciascuno" : "");
            var (w, h) = OutputSize(s);
            if (Current.Turns % 2 == 1) (w, h) = (h, w);
            double mb = (double)w * h * (_settings.Format == ImageSaver.Tiff ? 6 : 3) / (1 << 20);
            if (ImageSaver.Fits(_settings.Format, w, h))
            {
                SizeText.Text = $"{w} × {h} pixel, " + (mb >= 1024 ? $"{mb / 1024:0.0} GB" : mb < 10 ? $"{mb:0.0} MB" : $"{mb:0} MB") +
                    (_settings.Format == ImageSaver.Tiff ? "" : " in memoria") + (areas.Count > 1 ? $", {areas.Count} file" : "");
                SizeText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            }
            else
            {
                SizeText.Text = $"{w} × {h} pixel: troppo per {_settings.Format.ToUpperInvariant()}. Usa il TIFF o un'area più piccola.";
                SizeText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
                return;
            }
            if (!AiOn) return;
            if ((long)w * h > AiMaxPixels) SizeText.Text += "; troppo grande per le correzioni AI";
            else if (_settings.AiScale > 1)
            {
                int k = _settings.AiScale;
                SizeText.Text += $"; con l'AI {w * k} × {h * k}" +
                    (ImageSaver.Fits(_settings.Format, w * k, h * k) ? "" : $", troppo per {_settings.Format.ToUpperInvariant()}");
            }
        }

        // ---- Time estimates ----

        private string PreviewKind => _film ? TimeEstimate.FilmPreview : TimeEstimate.FlatbedPreview;

        private double PreviewGuess() =>
            TimeEstimate.ReadSeconds(_film ? FilmJob.PreviewSettings() : new ScanSettings { Dpi = PreviewDpi }, _film);

        /// <summary>The reads of a scan, each with its second read when there is a multi-exposure.</summary>
        private double ScanGuess(List<(ScanSettings Settings, string Suffix)> areas) => areas.Sum(a =>
        {
            var (w, h) = FlatbedJob.ImageSize(a.Settings);
            bool twice = _film && _settings.MultiExposure && (long)w * h * 6 <= FilmJob.MultiExposureLimit;
            return TimeEstimate.ReadSeconds(a.Settings, _film, twice ? FilmJob.LongFactor(a.Settings.Dpi, LongExposure) : 0);
        });

        private double AiGuess(List<(ScanSettings Settings, string Suffix)> areas) => !AiOn ? 0 : areas.Sum(a =>
        {
            var (w, h) = FlatbedJob.ImageSize(a.Settings);
            return (long)w * h > AiMaxPixels ? 0
                : TimeEstimate.AiSeconds((long)w * h, _settings.AiScale, _settings.AiNoise > 0, _settings.AiDust,
                    _settings.AiBalance > 0 || _settings.AiColorize);
        });

        /// <summary>The estimates on the buttons: the preview of this mode, the scan of the area as chosen.</summary>
        private void ShowTimes(List<(ScanSettings Settings, string Suffix)> areas)
        {
            PreviewTime.Text = "circa " + TimeEstimate.Format(_times.Seconds(PreviewKind, PreviewGuess()));
            double scan = _times.Seconds(_film ? TimeEstimate.Film : TimeEstimate.Flatbed, ScanGuess(areas)) +
                _times.Seconds(TimeEstimate.Ai, AiGuess(areas));
            ScanTime.Text = "circa " + TimeEstimate.Format(scan);
        }

        // ---- Scan ----

        /// <summary>Scansiona: straight into the folder of the mode, or asking where if it cannot be used.</summary>
        private async void ScanClick(object sender, RoutedEventArgs e) => await ScanThenClose(ask: !FolderUsable(_settings.Folder));

        private void ScanMoreClick(object sender, RoutedEventArgs e) => ScanMenu.IsOpen = !ScanMenu.IsOpen;

        /// <summary>Scansiona e salva…: the name and folder from a dialog.</summary>
        private async void ScanAskClick(object sender, RoutedEventArgs e)
        {
            ScanMenu.IsOpen = false;
            await ScanThenClose(ask: true);
        }

        private async Task ScanThenClose(bool ask)
        {
            var files = await Scan(_settings.Format, ask);
            if (files != null && _settings.CloseAfterScan) Close();
        }

        /// <summary>
        /// Scans the current area (or each frame chosen) and saves it. With <paramref name="ask"/> the file name comes
        /// from a dialog; without, the name is automatic in <paramref name="folder"/> (the usual one if null). Returns the
        /// files saved, or null if nothing was.
        /// </summary>
        private async Task<List<string>> Scan(string format, bool ask, string folder = null)
        {
            if (_dll == null || _busy) return null;
            var areas = Areas(Dpi);
            var (w, h) = OutputSize(areas[0].Settings);
            if (!ImageSaver.Fits(format, w, h))
            {
                Error($"Immagine troppo grande per il {format.ToUpperInvariant()}: usa il TIFF o un'area più piccola.");
                return null;
            }
            // A negative is inverted with what the preview measured in its frames.
            var negative = _film && _settings.FilmNegative ? FilmView : null;
            if (negative != null && negative.Inverters == null)
            {
                Error("Per un negativo serve prima l'anteprima: da lì si misurano i colori della pellicola.");
                return null;
            }
            string ext = ImageSaver.Extension(format);
            string name = $"{(_film ? "pellicola" : "scansione")}-{DateTime.Now:yyyyMMdd-HHmmss}{ext}";
            string path;
            if (ask)
            {
                var dialog = new SaveFileDialog
                {
                    Filter = ImageSaver.Filter(format),
                    DefaultExt = ext,
                    FileName = name,
                    InitialDirectory = _settings.Folder,
                };
                if (dialog.ShowDialog(this) != true) return null;
                path = dialog.FileName;
                if (_settings.RememberFolder) _settings.Folder = Path.GetDirectoryName(path);
                _settings.Save();
            }
            else path = Path.Combine(folder ?? _settings.Folder, name);
            folder = Path.GetDirectoryName(path);
            try
            {
                Directory.CreateDirectory(folder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Error($"Non posso usare la cartella {folder}: {ex.Message}");
                return null;
            }

            bool film = _film;
            var view = Current;
            int dpi = Dpi;
            var options = SaveOptionsOf(view);
            string kind = film ? TimeEstimate.Film : TimeEstimate.Flatbed;
            double guess = ScanGuess(areas), aiGuess = AiGuess(areas), aiSeconds = 0;
            SetBusy(true);
            var clock = Stopwatch.StartNew();
            var saved = new List<string>();
            try
            {
                string notes = "";
                for (int i = 0; i < areas.Count; i++)
                {
                    _cancel.Token.ThrowIfCancellationRequested();
                    var (s, suffix) = areas[i];
                    string file = areas.Count == 1 ? path : Path.Combine(folder, Path.GetFileNameWithoutExtension(path) + suffix + ext);
                    if (areas.Count > 1) _stepPrefix = $"{FrameName(false)} {suffix.Substring(1)} ({i + 1} di {areas.Count}): ";
                    ImageSaver saver = null;
                    ScanGearTwo.AI.RgbImage kept = null;   // the scan with the sRGB curve, for the AI corrections
                    IRows chain = null;
                    // The faded colours of a flatbed area: those of the photo, or of the whole (film takes them row by row).
                    var fade = film ? null : FadeAt(view, false, s.X + s.Width / 2.0, s.Y + s.Height / 2.0);
                    try
                    {
                        int unit = 3200 / s.Dpi;
                        notes = await Run(s, film, (width, height) =>
                            {
                                var (ow, oh) = dpi == s.Dpi ? (width, height) : RowResampler.Size(width, height, (double)dpi / s.Dpi);
                                saver = new ImageSaver(file, format, ow, oh, dpi, options: options);
                                if (AiOn && (long)ow * oh <= AiMaxPixels) kept = new ScanGearTwo.AI.RgbImage(ow, oh, dpi);
                                chain = Chain(width, height, s.Dpi, dpi, film, (y, rgb) =>
                                {
                                    saver.Row(y, rgb);
                                    if (kept == null) return;
                                    long o = (long)y * rgb.Length;
                                    for (int k = 0; k < rgb.Length; k++) kept.Pixels[o + k] = ImageSaver.Srgb16[rgb[k]];
                                });
                            },
                            (y, rgb) =>
                            {
                                if (film) Correct(FilmView, negative != null, s.Y + y * unit, rgb, rgb.Length / 3);
                                Finish(view, film, s, y, rgb, rgb.Length / 3, fade);
                                chain.Row(y, rgb);
                            });
                        await Task.Run(() =>
                        {
                            chain.Finish();
                            saver.Finish();
                        });
                    }
                    finally { saver?.Dispose(); }
                    saved.Add(file);
                    _lastSaved = file;
                    if (AiOn)
                    {
                        var aiClock = Stopwatch.StartNew();
                        notes += kept == null ? ". Troppo grande per le correzioni AI: salvato solo l'originale"
                            : await Enhance(kept, AiName(file), format, options);
                        aiSeconds += aiClock.Elapsed.TotalSeconds;
                    }
                }
                // What it really took corrects the next estimates: the scanner, and the AI apart.
                _times.Learn(kind, guess, clock.Elapsed.TotalSeconds - aiSeconds);
                if (aiGuess > 0) _times.Learn(TimeEstimate.Ai, aiGuess, aiSeconds);
                UpdateArea();
                Status((areas.Count == 1 ? $"Salvata in {path}" : $"Salvate {areas.Count} immagini in {folder}") +
                    $" ({clock.Elapsed.TotalSeconds:0} s)" + notes);
                Chime(true);
                return saved;
            }
            catch (OperationCanceledException) { Status("Scansione annullata: il file in corso non è stato salvato"); }
            catch (Exception ex)
            {
                Error(ex.Message);
                Chime(false);
            }
            finally
            {
                _stepPrefix = "";
                SetBusy(false);
            }
            return null;
        }

        /// <summary>
        /// Runs a flatbed or film job on a worker thread. Returns notes for the status line (film: no light map, holder
        /// edge not found); <paramref name="preview"/> gets the film job after a film preview, for what the holder
        /// carries and where its frames are.
        /// </summary>
        private Task<string> Run(ScanSettings s, bool film, Action<int, int> begin, Action<int, ushort[]> row, Action<FilmJob> preview = null)
        {
            _lastStep = null;
            _lastPercent = -1;
            if (!film)
            {
                var job = new FlatbedJob(_dll)
                {
                    Log = line => Debug.WriteLine(line), Progress = OnProgress, Cancellation = _cancel.Token, TempFolder = _settings.TempPath,
                };
                return Task.Run(() =>
                {
                    job.Run(s, begin, row);
                    return "";
                });
            }
            var filmJob = new FilmJob(_dll)
            {
                Log = line => Debug.WriteLine(line), Progress = OnProgress, Cancellation = _cancel.Token, TempFolder = _settings.TempPath,
                LongExposure = _settings.MultiExposure ? LongExposure : 0,
            };
            return Task.Run(() =>
            {
                filmJob.Run(s, preview != null, begin, row);
                preview?.Invoke(filmJob);
                bool single = filmJob.LongExposure > 1 && preview == null && filmJob.Merge == null;
                return (filmJob.HolderFound ? "" : ". Bordo della guida non trovato: posizione fissa") +
                    (single ? ". Area troppo grande per la multi-esposizione: posa singola" : "") +
                    (filmJob.MapMissing ? ". Manca la mappa della luce della guida (sg2 pellicola --lampada --mappa con la guida vuota)" : "");
            });
        }

        // ---- AI corrections ----

        /// <summary>Largest scan the AI corrections take: 150 million pixels, 900 MB kept in memory.</summary>
        private const long AiMaxPixels = 150_000_000;

        private readonly ScanGearTwo.AI.Enhancer _enhancer = new ScanGearTwo.AI.Enhancer { Log = line => Debug.WriteLine(line) };

        /// <summary>The AI corrections apply only while the AI button of the bar is on, and one of them is chosen.</summary>
        private bool AiOn => _settings.AiEnabled && (_settings.AiScale > 1 || _settings.AiNoise > 0 || _settings.AiDust ||
                                                      _settings.AiBalance > 0 || _settings.AiColorize);

        private void AiToggled(object sender, RoutedEventArgs e)
        {
            _settings.AiEnabled = AiToggle.IsChecked == true;
            AiTab.Visibility = _settings.AiEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (_settings.AiEnabled && IsLoaded) AiTab.IsSelected = true;   // just turned on: show its choices
            KeepTabShown();
            if (IsLoaded) UpdateArea();
        }

        private static string AiName(string file) =>
            Path.Combine(Path.GetDirectoryName(file), Path.GetFileNameWithoutExtension(file) + "-ai" + Path.GetExtension(file));

        private void AiChanged(object sender, RoutedEventArgs e)
        {
            var chip = (RadioButton)sender;
            int v = int.Parse((string)chip.Tag);
            if (chip.GroupName == "aiscale") _settings.AiScale = v;
            else if (chip.GroupName == "aidust") _settings.AiDust = v > 0;
            else if (chip.GroupName == "aibalance") _settings.AiBalance = v;
            else if (chip.GroupName == "aicolorize") _settings.AiColorize = v > 0;
            else _settings.AiNoise = v;
            if (IsLoaded) UpdateArea();
        }

        /// <summary>
        /// The AI corrections chosen in the window on an image, saved to <paramref name="file"/> in
        /// <paramref name="format"/>. Returns a note for the status line. Runs on a worker thread; Cancel stops it.
        /// </summary>
        private async Task<string> Enhance(ScanGearTwo.AI.RgbImage image, string file, string format, SaveOptions options = null)
        {
            _enhancer.Scale = _settings.AiScale;
            _enhancer.Noise = _settings.AiNoise;
            // Dust on a negative holds back light, so it comes out light in the positive; on a slide it is dark; on
            // the flatbed it can be either.
            _enhancer.Dust = _settings.AiDust ? 0.5 : 0;
            _enhancer.WhiteBalance = _settings.AiBalance / 100.0;
            _enhancer.Colorize = _settings.AiColorize;
            _enhancer.DustKind = !_film ? ScanGearTwo.AI.DustKind.Both
                : _settings.FilmNegative ? ScanGearTwo.AI.DustKind.Light : ScanGearTwo.AI.DustKind.Dark;
            var (w, h) = _enhancer.OutputSize(image.Width, image.Height);
            if (!ImageSaver.Fits(format, w, h)) return $". Con l'ingrandimento sarebbe troppo grande per il {format.ToUpperInvariant()}: usa il TIFF";
            var token = _cancel.Token;
            var clock = Stopwatch.StartNew();
            ImageSaver saver = null;
            try
            {
                await Task.Run(() =>
                {
                    saver = new ImageSaver(file, format, w, h, image.Dpi * _enhancer.Scale, encoded: true,
                        options: options ?? new SaveOptions { Space = _settings.ColorSpace });
                    _enhancer.Run(image, saver.Row, (step, f) =>
                    {
                        token.ThrowIfCancellationRequested();
                        OnProgress(step, f);
                    });
                    saver.Finish();
                });
            }
            finally { saver?.Dispose(); }
            return $"; versione AI in {clock.Elapsed.TotalSeconds:0} s ({_enhancer.Device})" +
                (_enhancer.Dust > 0 ? $", {_enhancer.LastDustCount} difetti riparati" : "") +
                (_enhancer.LastColorNote != null ? ", " + _enhancer.LastColorNote : "");
        }

        private async void EnhanceFileClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (!AiOn)
            {
                Error(_settings.AiEnabled ? "Scegli prima una correzione: ingrandimento, rumore e grana, polvere e graffi, bianco o colori."
                    : "Accendi prima Migliora con l'AI (la stella nella barra a sinistra) e scegli le correzioni.");
                return;
            }
            var dialog = new OpenFileDialog
            {
                Filter = "Immagini (*.tif, *.png, *.jpg)|*.tif;*.tiff;*.png;*.jpg;*.jpeg",
                InitialDirectory = _settings.Folder,
            };
            if (dialog.ShowDialog(this) != true) return;
            string input = dialog.FileName, ext = Path.GetExtension(input).ToLowerInvariant();
            string format = ext == ".png" ? ImageSaver.Png : ext == ".jpg" || ext == ".jpeg" ? ImageSaver.Jpeg : ImageSaver.Tiff;
            string output = AiName(input);
            SetBusy(true);
            try
            {
                Status("Lettura del file…");
                var image = await Task.Run(() => ScanGearTwo.AI.RgbImage.Read(input));
                if ((long)image.Width * image.Height > AiMaxPixels)
                {
                    Error("Immagine troppo grande per le correzioni AI: oltre 150 milioni di pixel.");
                    return;
                }
                if (image.Dpi <= 0) image.Dpi = 300;
                string note = await Enhance(image, output, format);
                Status($"Salvata in {output}" + (note.StartsWith(";") ? $" ({note.Substring(2)})" : note));
            }
            catch (OperationCanceledException) { Status("Correzione annullata: il file non è stato salvato"); }
            catch (Exception ex) { Error(ex.Message); }
            finally { SetBusy(false); }
        }

        /// <summary>The last file a scan saved: the retouching window offers it first.</summary>
        private string _lastSaved;

        private void RetouchClick(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Immagini (*.tif, *.png, *.jpg)|*.tif;*.tiff;*.png;*.jpg;*.jpeg",
                InitialDirectory = _lastSaved != null ? Path.GetDirectoryName(_lastSaved) : _settings.Folder,
                FileName = _lastSaved != null && !_lastSaved.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                    ? Path.GetFileName(_lastSaved) : "",
            };
            if (dialog.ShowDialog(this) != true) return;
            new RetouchWindow(dialog.FileName) { Owner = this }.Show();
        }

        // ---- Photocopy ----

        private async void CopyClick(object sender, RoutedEventArgs e) => await Copy(ask: true);

        /// <summary>
        /// A photocopy with the choices in the window. Without <paramref name="ask"/> it goes to the last printer used
        /// without the print dialog; the dialog still opens when there is none yet.
        /// </summary>
        private async Task Copy(bool ask)
        {
            if (_dll == null || _busy || _film) return;
            var dialog = new PrintDialog { UserPageRangeEnabled = false };
            var queue = PhotoCopy.FindQueue(_settings.Printer);
            if (queue != null) dialog.PrintQueue = queue;
            if (ask || queue == null)
            {
                if (dialog.ShowDialog() != true) return;
                _settings.Printer = dialog.PrintQueue.FullName;
                _settings.Save();
            }

            var s = Area(PhotoCopy.Dpi);
            var copy = new PhotoCopy(_settings.CopyGray);
            bool fit = _settings.CopyFit;
            SetBusy(true);
            try
            {
                await Run(s, false, copy.Begin, copy.Row);
                Status("Stampa…");
                Progress.IsIndeterminate = true;
                CancelButton.Visibility = Visibility.Collapsed;   // the printing cannot be stopped from here
                // Let the status show before the printing, which holds the window for a few seconds.
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                copy.Print(dialog, s, fit);
                Status($"Fotocopia inviata a {dialog.PrintQueue.Name} (bianco a {copy.White:0.00} volte la striscia)");
            }
            catch (OperationCanceledException) { Status("Fotocopia annullata"); }
            catch (Exception ex) { Error(ex.Message); }
            finally { SetBusy(false); }
        }

        // ---- Front buttons ----

        /// <summary>Folder of the images attached to e-mails; they stay a day, for the mail program to read them.</summary>
        private string MailFolder => Path.Combine(_settings.TempPath, "posta");

        /// <summary>
        /// A front button, while the window is idle (the watcher is stopped during a job): COPY a photocopy to the last
        /// printer, SCAN the usual scan saved with an automatic name, PDF the same in PDF, E-MAIL a JPEG in a new message.
        /// </summary>
        private async void OnButton(ScannerButton button)
        {
            if (_busy || !IsLoaded) return;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            switch (button)
            {
                case ScannerButton.Copy:
                    if (_film) Error("Tasto COPY: la fotocopia si fa dal piano, non dalla pellicola.");
                    else await Copy(ask: false);
                    break;
                case ScannerButton.Scan:
                    await Scan(_settings.Format, ask: false);
                    break;
                case ScannerButton.Pdf:
                    await Scan(ImageSaver.Pdf, ask: false);
                    break;
                case ScannerButton.EMail:
                    CleanMailFolder();
                    Directory.CreateDirectory(MailFolder);
                    var files = await Scan(ImageSaver.Jpeg, ask: false, MailFolder);
                    if (files == null) return;
                    Status("Apertura di un nuovo messaggio con " + (files.Count == 1 ? "l'immagine allegata" : $"{files.Count} immagini allegate") + "…");
                    MailDraft.Open(files, "Scansione", code => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Error($"Il programma di posta non ha aperto il messaggio (MAPI {code}): l'immagine è in {files[0]}");
                        Process.Start("explorer.exe", $"/select,\"{files[0]}\"");
                    })));
                    break;
            }
        }

        private void CleanMailFolder()
        {
            if (!Directory.Exists(MailFolder)) return;
            foreach (var f in Directory.GetFiles(MailFolder))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-1))
                    try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        // ---- Status ----

        private string _lastStep, _stepPrefix = "";
        private int _lastPercent = -1;

        /// <summary>From the scanner thread, often: the window only hears of a new step or a new percent.</summary>
        private void OnProgress(string step, double? fraction)
        {
            int percent = fraction.HasValue ? (int)(fraction.Value * 100) : -1;
            if (step == _lastStep && percent == _lastPercent) return;
            _lastStep = step;
            _lastPercent = percent;
            string prefix = _stepPrefix;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // Once cancelled, the status says so until the job ends.
                if (_cancel?.IsCancellationRequested == true) return;
                Status(prefix + (percent >= 0 ? $"{step}… {percent} %" : $"{step}…"));
                Progress.IsIndeterminate = percent < 0;
                if (percent >= 0) Progress.Value = percent;
            }));
        }

        private void CancelClick(object sender, RoutedEventArgs e)
        {
            if (_cancel == null || _cancel.IsCancellationRequested) return;
            _cancel.Cancel();
            CancelButton.IsEnabled = false;
            Progress.IsIndeterminate = true;
            Status("Annullamento: lo scanner si ferma e il carrello torna a casa…");
        }

        private void SetBusy(bool busy)
        {
            // The job opens the scanner itself: the watcher lets it go, and takes it back afterwards.
            if (busy) _buttons?.Stop();
            else if (IsLoaded) _buttons?.Start();
            _busy = busy;
            _cancel?.Dispose();
            _cancel = busy ? new CancellationTokenSource() : null;
            CancelButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            CancelButton.IsEnabled = busy;
            PreviewButton.IsEnabled = ScanButton.IsEnabled = ScanMoreButton.IsEnabled = DpiChoices.IsEnabled = FormatChoices.IsEnabled =
                CopyButton.IsEnabled = CopyChoices.IsEnabled = ModeChoices.IsEnabled = AdjustPanel.IsEnabled =
                MonochromeCheck.IsEnabled = ExposureChoices.IsEnabled = AiToggle.IsEnabled = AiSection.IsEnabled =
                RetouchPanel.IsEnabled = FindPhotosCheck.IsEnabled = FreeDpiRow.IsEnabled = TonesPanel.IsEnabled =
                PreviewTools.IsEnabled = PresetChoices.IsEnabled = !busy;
            Progress.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
            Progress.IsIndeterminate = busy;
            Mouse.OverrideCursor = busy ? Cursors.AppStarting : null;
        }

        private void Status(string text)
        {
            StatusText.Text = text;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        }

        private void Error(string text)
        {
            StatusText.Text = text;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
        }
    }
}
