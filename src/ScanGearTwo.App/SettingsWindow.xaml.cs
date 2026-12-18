using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ScanGearTwo.App
{
    /// <summary>
    /// The general settings: where the scans of each mode are saved, the folder of the temporary files, what the window
    /// does at the start and at the end of a scan, the lamp, the colour space of the files and the theme.
    /// The theme is tried at once and put back if the window is closed without saving.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        private readonly AppSettings _settings;
        private bool _saved;

        internal SettingsWindow(AppSettings settings)
        {
            InitializeComponent();
            _settings = settings;
            SourceInitialized += (s, e) => Theme.TitleBar(this);

            FlatbedBox.Text = settings.FlatbedFolder;
            NegativeBox.Text = settings.NegativeFolder;
            SlideBox.Text = settings.SlideFolder;
            RememberCheck.IsChecked = settings.RememberFolder;
            TempBox.Text = settings.TempFolder;
            ShowSpace();

            Choose(StartChoices, settings.StartPreview);
            Choose(LampChoices, settings.LampMinutes.ToString());
            Choose(SpaceChoices, settings.ColorSpace);
            SoundCheck.IsChecked = settings.Sound;
            CloseCheck.IsChecked = settings.CloseAfterScan;
            HelperCheck.IsChecked = ButtonsHelper.AutoStart;
            HelperCheck.IsEnabled = ButtonsHelper.Available;

            foreach (var chip in ThemeChoices.Children.OfType<RadioButton>())
            {
                chip.IsChecked = (string)chip.Tag == settings.Theme;
                chip.Checked += (s, e) => Theme.Apply((string)((RadioButton)s).Tag);
            }
            Closed += (s, e) =>
            {
                if (!_saved) Theme.Apply(_settings.Theme);
            };
        }

        /// <summary>The chip with the value; a value without its chip (minutes set by hand in app.ini) takes the nearest one after.</summary>
        private static void Choose(Panel choices, string tag)
        {
            var chips = choices.Children.OfType<RadioButton>().ToList();
            var chip = chips.FirstOrDefault(c => (string)c.Tag == tag);
            if (chip == null && int.TryParse(tag, out int n))
                chip = chips.FirstOrDefault(c => int.TryParse((string)c.Tag, out int m) && m >= n) ?? chips.Last();
            (chip ?? chips[0]).IsChecked = true;
        }

        private static string Chosen(Panel choices) =>
            (string)choices.Children.OfType<RadioButton>().First(c => c.IsChecked == true).Tag;

        private void BrowseClick(object sender, RoutedEventArgs e)
        {
            var box = (TextBox)FindName((string)((Button)sender).Tag);
            string start = box == TempBox && box.Text.Trim() == "" ? AppSettings.DefaultTempFolder : box.Text.Trim();
            string folder = FolderPicker.Pick(this, "Scegli la cartella", start);
            if (folder != null) box.Text = folder;
        }

        private void DefaultTempClick(object sender, RoutedEventArgs e) => TempBox.Text = "";

        private void TempChanged(object sender, TextChangedEventArgs e) => ShowSpace();

        /// <summary>The temporary folder in use and the free space on its disk.</summary>
        private void ShowSpace()
        {
            if (TempSpace == null) return;   // while the window is built
            string folder = TempBox.Text.Trim() == "" ? AppSettings.DefaultTempFolder : TempBox.Text.Trim();
            string text = TempBox.Text.Trim() == "" ? "In uso: " + folder : "";
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)));
                if (drive.IsReady)
                    text += (text == "" ? "" : " · ") + $"liberi {drive.AvailableFreeSpace / 1e9:0.#} GB su {drive.Name.TrimEnd('\\')}";
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException
                                       || ex is UnauthorizedAccessException) { }
            TempSpace.Text = text;
        }

        /// <summary>The folders are created if they are missing; one that cannot be is said, and nothing is saved.</summary>
        private void SaveClick(object sender, RoutedEventArgs e)
        {
            var boxes = new[] { (FlatbedBox, "piano"), (NegativeBox, "negativi"), (SlideBox, "diapositive"), (TempBox, "temporanei") };
            foreach (var (box, name) in boxes)
            {
                string folder = box.Text.Trim();
                if (folder == "")
                {
                    if (box == TempBox) continue;
                    Error($"Manca la cartella dei {name}.");
                    return;
                }
                try
                {
                    if (!Path.IsPathRooted(folder)) throw new ArgumentException();
                    Directory.CreateDirectory(folder);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is NotSupportedException
                                           || ex is UnauthorizedAccessException)
                {
                    Error($"Non riesco a usare la cartella dei {name}: {folder}");
                    box.Focus();
                    return;
                }
            }
            bool helper = HelperCheck.IsChecked == true;
            if (helper != ButtonsHelper.AutoStart && ButtonsHelper.Set(helper) is string why)
            {
                Error($"Non riesco a {(helper ? "attivare" : "togliere")} i tasti ad app chiusa: {why}");
                return;
            }

            _settings.FlatbedFolder = FlatbedBox.Text.Trim();
            _settings.NegativeFolder = NegativeBox.Text.Trim();
            _settings.SlideFolder = SlideBox.Text.Trim();
            _settings.RememberFolder = RememberCheck.IsChecked == true;
            _settings.TempFolder = TempBox.Text.Trim();
            _settings.StartPreview = Chosen(StartChoices);
            _settings.LampMinutes = int.Parse(Chosen(LampChoices));
            _settings.ColorSpace = Chosen(SpaceChoices);
            _settings.Sound = SoundCheck.IsChecked == true;
            _settings.CloseAfterScan = CloseCheck.IsChecked == true;
            var theme = ThemeChoices.Children.OfType<RadioButton>().FirstOrDefault(c => c.IsChecked == true);
            if (theme != null) _settings.Theme = (string)theme.Tag;
            _saved = true;
            DialogResult = true;
        }

        /// <summary>The report of the assisted calibration (<see cref="ScanGearTwo.Device.CalibrationCheck"/>), in a window of its own.</summary>
        private void CalibrationClick(object sender, RoutedEventArgs e)
        {
            string report;
            try { report = ScanGearTwo.Device.CalibrationCheck.Report(new ScanGearTwo.Device.CalibrationStore()); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { report = "Non riesco a leggere le calibrazioni: " + ex.Message; }
            var text = new TextBox
            {
                Text = report, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(16), FontSize = 13,
                VerticalContentAlignment = VerticalAlignment.Top,
            };
            text.SetResourceReference(BackgroundProperty, "PanelBackground");
            text.SetResourceReference(ForegroundProperty, "TextBrush");
            var window = new Window
            {
                Title = "Controllo della calibrazione", Owner = this, Width = 640, Height = 480, Content = text,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontFamily = FontFamily,
            };
            window.SetResourceReference(BackgroundProperty, "PanelBackground");
            // Without it the window is named after its text, which a screen reader would read out whole.
            System.Windows.Automation.AutomationProperties.SetName(window, window.Title);
            window.SourceInitialized += (s, a) => Theme.TitleBar(window);
            window.ShowDialog();
        }

        private void Error(string text)
        {
            ErrorText.Text = text;
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
