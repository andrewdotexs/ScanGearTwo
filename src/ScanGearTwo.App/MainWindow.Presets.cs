using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace ScanGearTwo.App
{
    /// <summary>
    /// Favourite settings, as in ScanGear: the scan choices of now saved with a name (<see cref="AppSettings.PresetOf"/>),
    /// one chip each in the Favourites tab. A click puts them back, the right button removes them.
    /// </summary>
    public partial class MainWindow
    {
        private void ShowPresets()
        {
            PresetChoices.Children.Clear();
            foreach (var name in _settings.Presets.Keys)
            {
                var chip = new Button { Content = name, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6), Tag = name };
                chip.Click += PresetClick;
                var remove = new MenuItem { Header = $"Elimina «{name}»" };
                remove.Click += (s, e) =>
                {
                    _settings.Presets.Remove(name);
                    _settings.Save();
                    ShowPresets();
                    Status($"Preferito «{name}» eliminato");
                };
                chip.ContextMenu = new ContextMenu { Items = { remove } };
                PresetChoices.Children.Add(chip);
            }
            PresetChoices.Visibility = _settings.Presets.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void PresetSaveClick(object sender, RoutedEventArgs e)
        {
            string name = PresetName.Text.Trim().Replace("|", "").Replace("=", "");
            if (name == "")
            {
                Error("Scrivi un nome per il preferito.");
                PresetName.Focus();
                return;
            }
            _settings.Presets[name] = _settings.PresetOf(Current.Tones);
            _settings.Save();
            PresetName.Text = "";
            ShowPresets();
            Status($"Preferito «{name}» salvato");
        }

        /// <summary>A preset chosen: its choices in the settings and in the window, its tones on the preview of its mode.</summary>
        private void PresetClick(object sender, RoutedEventArgs e)
        {
            string name = (string)((Button)sender).Tag;
            if (_busy || !_settings.Presets.TryGetValue(name, out var preset)) return;
            var tones = _settings.ApplyPreset(preset);
            ShowChoices();
            var view = Current;
            view.Tones = tones;
            view.ToneLut = tones.IsNone ? null : tones.Lut();
            foreach (var (v, film, _) in AllViews)
                if (v.Linear != null)
                {
                    if (!film) FindPhotos(v);
                    Render(v, film);
                }
            ShowPreview();
            Status($"Preferito «{name}»");
        }

        /// <summary>Every choice of the settings column as the settings have it (at start, and after a preset).</summary>
        private void ShowChoices()
        {
            _quiet = true;
            Check(FormatChoices, _settings.Format);
            MonochromeCheck.IsChecked = _settings.FilmMonochrome;
            FindPhotosCheck.IsChecked = _settings.FindPhotos;
            Check(ExposureChoices, _settings.MultiExposure ? "multi" : "singola");
            Check(AiScaleChoices, _settings.AiScale.ToString());
            Check(AiNoiseChoices, _settings.AiNoise.ToString());
            Check(AiDustChoices, _settings.AiDust ? "1" : "0");
            Check(AiBalanceChoices, _settings.AiBalance.ToString());
            Check(AiColorizeChoices, _settings.AiColorize ? "1" : "0");
            ShowCorrections();
            AiToggle.IsChecked = _settings.AiEnabled;
            Check(ModeChoices, _settings.Mode);
            _quiet = false;
            if (_film != _settings.Film || !IsLoaded) SetMode(_settings.Film);
            else
            {
                ShowModeSettings();
                ShowDpi();
            }
        }
    }
}
