using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ScanGearTwo.App
{
    /// <summary>
    /// The choices remembered between sessions, in %LOCALAPPDATA%\ScanGearTwo\app.ini (key = value lines).
    /// </summary>
    internal sealed class AppSettings
    {
        public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScanGearTwo");

        private static string PathOf => Path.Combine(DataFolder, "app.ini");

        public string Theme { get; set; } = global::ScanGearTwo.App.Theme.Auto;

        /// <summary>Resolution of the flatbed and of film: any from 25 (film 100) to 3200; between the ones the scanner reads, reduced.</summary>
        public int Dpi { get; set; } = 400;
        public int FilmDpi { get; set; } = 1600;

        /// <summary>Film instead of the flatbed.</summary>
        public bool Film { get; set; }

        /// <summary>Film: a colour negative to invert, or a positive (slides) to keep as it is.</summary>
        public bool FilmNegative { get; set; } = true;

        /// <summary>Film: the negative is black and white (inverted in grey).</summary>
        public bool FilmMonochrome { get; set; }

        /// <summary>The kind of film as in app.ini and in the tags of the window: negativo, negativo-bn, positivo.</summary>
        public string FilmKind
        {
            get => !FilmNegative ? "positivo" : FilmMonochrome ? "negativo-bn" : "negativo";
            set
            {
                FilmNegative = value != "positivo";
                FilmMonochrome = value == "negativo-bn";
            }
        }

        /// <summary>What is scanned, as in app.ini and in the tags of the bar: piano, negativo, diapositiva.</summary>
        public string Mode
        {
            get => !Film ? "piano" : FilmNegative ? "negativo" : "diapositiva";
            set
            {
                Film = value != "piano";
                if (Film) FilmNegative = value != "diapositiva";
            }
        }

        /// <summary>Film: a second read with a longer exposure, merged with the first (less noise in the dense parts).</summary>
        public bool MultiExposure { get; set; } = true;
        public string Format { get; set; } = ImageSaver.Tiff;

        /// <summary>
        /// AI corrections: enlargement (1, 2, 4), the level of noise and grain removed (0 = none), dust and
        /// scratches found by our detector and filled, the share of the colour cast removed (0, 50, 100 %), and black
        /// and white pictures coloured.
        /// </summary>
        public bool AiEnabled { get; set; }
        public int AiScale { get; set; } = 1;
        public int AiNoise { get; set; }
        public bool AiDust { get; set; }
        public int AiBalance { get; set; }
        public bool AiColorize { get; set; }

        /// <summary>
        /// Corrections of the scan (<see cref="Corrections"/>, <see cref="RowFilter"/>): sharpness, backlight and faded
        /// colours 0 (none) to 3 (much), and the printing screen of magazines removed (flatbed).
        /// </summary>
        public int Sharpen { get; set; }
        public bool Descreen { get; set; }
        public int Backlight { get; set; }
        public int Fade { get; set; }

        /// <summary>Flatbed: the photos on the glass found after the preview, one file each.</summary>
        public bool FindPhotos { get; set; }

        /// <summary>The corrections of the time estimates, by kind of job (<see cref="TimeEstimate"/>): tempo-KIND in app.ini.</summary>
        public Dictionary<string, double> TimeFactors { get; } = new Dictionary<string, double>();

        /// <summary>
        /// Where the scans of each mode are saved (and where the save dialog opens). Until set they are all the Pictures
        /// folder, or the one folder of before (cartella).
        /// </summary>
        public string FlatbedFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        public string NegativeFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        public string SlideFolder { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

        /// <summary>A folder chosen in the save dialog becomes the one of its mode.</summary>
        public bool RememberFolder { get; set; } = true;

        /// <summary>Where scans are spooled while they are read, and the drafts of e-mail: empty for the Windows temp.</summary>
        public string TempFolder { get; set; } = "";

        public static string DefaultTempFolder => Path.Combine(Path.GetTempPath(), "ScanGearTwo");

        public string TempPath => string.IsNullOrWhiteSpace(TempFolder) ? DefaultTempFolder : TempFolder;

        /// <summary>The save folder of the current mode.</summary>
        public string Folder
        {
            get => !Film ? FlatbedFolder : FilmNegative ? NegativeFolder : SlideFolder;
            set
            {
                if (!Film) FlatbedFolder = value;
                else if (FilmNegative) NegativeFolder = value;
                else SlideFolder = value;
            }
        }

        /// <summary>A sound when a scan is saved (and another when it fails).</summary>
        public bool Sound { get; set; } = true;

        /// <summary>What the window shows when it opens: <see cref="StartNothing"/>, the last preview, or a new one.</summary>
        public string StartPreview { get; set; } = StartLast;
        public const string StartNothing = "niente", StartLast = "ultima", StartNew = "nuova";

        /// <summary>Minutes without scanning after which the flatbed lamp is switched off; 0 never.</summary>
        public int LampMinutes { get; set; }

        /// <summary>The window closes after a scan saved with the Scan button.</summary>
        public bool CloseAfterScan { get; set; }

        /// <summary>Colour space of the files: <see cref="ColorSpaces.Srgb"/> or <see cref="ColorSpaces.AdobeRgb"/>.</summary>
        public string ColorSpace { get; set; } = ColorSpaces.Srgb;

        /// <summary>Photocopy: in grey instead of colour, fitted to the sheet instead of 100 %, and the printer.</summary>
        public bool CopyGray { get; set; }
        public bool CopyFit { get; set; }
        public string Printer { get; set; } = "";

        /// <summary>Saved sets of scan choices, by name: the keys of <see cref="PresetKeys"/> (and the tones) as "key=value|…".</summary>
        public SortedDictionary<string, string> Presets { get; } = new SortedDictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);

        /// <summary>What a preset holds: the scan choices, not the folders nor the look.</summary>
        public static readonly string[] PresetKeys =
        {
            "modalita", "pellicola-tipo", "dpi", "dpi-pellicola", "formato", "multi-esposizione", "ai-attiva", "ai-ingrandimento",
            "ai-rumore", "ai-polvere", "ai-bianco", "ai-colora", "nitidezza", "retino", "controluce", "sbiaditi", "trova-foto",
        };

        private static string YesNo(bool v) => v ? "si" : "no";

        private static int Int(string v, int fallback) => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : fallback;

        /// <summary>Every setting as it is written to app.ini, in order.</summary>
        public IEnumerable<(string Key, string Value)> Pairs()
        {
            yield return ("tema", Theme);
            yield return ("modalita", Mode);
            yield return ("pellicola-tipo", FilmKind);
            yield return ("dpi", Dpi.ToString(CultureInfo.InvariantCulture));
            yield return ("dpi-pellicola", FilmDpi.ToString(CultureInfo.InvariantCulture));
            yield return ("formato", Format);
            yield return ("multi-esposizione", YesNo(MultiExposure));
            yield return ("ai-attiva", YesNo(AiEnabled));
            yield return ("ai-ingrandimento", AiScale.ToString(CultureInfo.InvariantCulture));
            yield return ("ai-rumore", AiNoise.ToString(CultureInfo.InvariantCulture));
            yield return ("ai-polvere", YesNo(AiDust));
            yield return ("ai-bianco", AiBalance.ToString(CultureInfo.InvariantCulture));
            yield return ("ai-colora", YesNo(AiColorize));
            yield return ("nitidezza", Sharpen.ToString(CultureInfo.InvariantCulture));
            yield return ("retino", YesNo(Descreen));
            yield return ("controluce", Backlight.ToString(CultureInfo.InvariantCulture));
            yield return ("sbiaditi", Fade.ToString(CultureInfo.InvariantCulture));
            yield return ("trova-foto", YesNo(FindPhotos));
            yield return ("cartella-piano", FlatbedFolder);
            yield return ("cartella-negativi", NegativeFolder);
            yield return ("cartella-diapositive", SlideFolder);
            yield return ("ricorda-cartella", YesNo(RememberFolder));
            yield return ("cartella-temporanei", TempFolder);
            yield return ("suono", YesNo(Sound));
            yield return ("avvio", StartPreview);
            yield return ("lampada-minuti", LampMinutes.ToString(CultureInfo.InvariantCulture));
            yield return ("chiudi-dopo", YesNo(CloseAfterScan));
            yield return ("colori", ColorSpace);
            yield return ("copia-colore", CopyGray ? "grigi" : "colori");
            yield return ("copia-scala", CopyFit ? "adatta" : "100");
            yield return ("stampante", Printer);
            foreach (var kv in TimeFactors) yield return ("tempo-" + kv.Key, kv.Value.ToString("0.###", CultureInfo.InvariantCulture));
            foreach (var kv in Presets) yield return ("preferito-" + kv.Key, kv.Value);
        }

        /// <summary>One setting from app.ini or from a preset; unknown keys and bad values are left out.</summary>
        public void Set(string key, string v)
        {
            switch (key)
            {
                case "tema": Theme = v; break;
                case "modalita": if (v == "pellicola") Film = true; else Mode = v; break;   // "pellicola" before slides had their own
                case "pellicola-tipo": { bool film = Film; FilmKind = v; Film = film; } break;
                case "dpi": Dpi = Int(v, Dpi); break;
                case "dpi-pellicola": FilmDpi = Int(v, FilmDpi); break;
                case "formato": Format = v; break;
                case "multi-esposizione": MultiExposure = v != "no"; break;
                case "ai-attiva": AiEnabled = v == "si"; break;
                case "ai-ingrandimento": AiScale = Int(v, AiScale); break;
                case "ai-rumore": AiNoise = Int(v, AiNoise); break;
                case "ai-polvere": AiDust = v == "si"; break;
                case "ai-bianco": AiBalance = Math.Max(0, Math.Min(100, Int(v, 0))); break;
                case "ai-colora": AiColorize = v == "si"; break;
                case "nitidezza": Sharpen = Math.Max(0, Math.Min(3, Int(v, 0))); break;
                case "retino": Descreen = v == "si"; break;
                case "controluce": Backlight = Math.Max(0, Math.Min(3, Int(v, 0))); break;
                case "sbiaditi": Fade = Math.Max(0, Math.Min(3, Int(v, 0))); break;
                case "trova-foto": FindPhotos = v == "si"; break;
                case "cartella": if (Directory.Exists(v)) FlatbedFolder = NegativeFolder = SlideFolder = v; break;   // the one folder of before
                case "cartella-piano": if (v != "") FlatbedFolder = v; break;
                case "cartella-negativi": if (v != "") NegativeFolder = v; break;
                case "cartella-diapositive": if (v != "") SlideFolder = v; break;
                case "ricorda-cartella": RememberFolder = v != "no"; break;
                case "cartella-temporanei": TempFolder = v; break;
                case "suono": Sound = v != "no"; break;
                case "avvio": StartPreview = v == StartNothing || v == StartNew ? v : StartLast; break;
                case "lampada-minuti": LampMinutes = Math.Max(0, Int(v, 0)); break;
                case "chiudi-dopo": CloseAfterScan = v == "si"; break;
                case "colori": ColorSpace = v == ColorSpaces.AdobeRgb ? ColorSpaces.AdobeRgb : ColorSpaces.Srgb; break;
                case "copia-colore": CopyGray = v == "grigi"; break;
                case "copia-scala": CopyFit = v == "adatta"; break;
                case "stampante": Printer = v; break;
                default:
                    if (key.StartsWith("tempo-") && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double factor))
                        TimeFactors[key.Substring(6)] = factor;
                    else if (key.StartsWith("preferito-") && key.Length > 10) Presets[key.Substring(10)] = v;
                    break;
            }
        }

        /// <summary>The scan choices of now as a preset, with the tones of the preview.</summary>
        public string PresetOf(Tones tones)
        {
            var keys = new HashSet<string>(PresetKeys);
            return string.Join("|", Pairs().Where(p => keys.Contains(p.Key)).Select(p => p.Key + "=" + p.Value)) + "|toni=" + tones;
        }

        /// <summary>Applies a preset; returns its tones.</summary>
        public Tones ApplyPreset(string preset)
        {
            var tones = new Tones();
            foreach (var part in preset.Split('|'))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                string key = part.Substring(0, eq), value = part.Substring(eq + 1);
                if (key == "toni") tones = Tones.Parse(value);
                else if (PresetKeys.Contains(key)) Set(key, value);
            }
            return tones;
        }

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (!File.Exists(PathOf)) return s;
                var lines = File.ReadAllLines(PathOf);
                // The mode last: it decides negative or slide over the kind of film.
                foreach (var line in lines.OrderBy(l => l.TrimStart().StartsWith("modalita") ? 1 : 0))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) s.Set(line.Substring(0, eq).Trim(), line.Substring(eq + 1).Trim());
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PathOf));
                File.WriteAllLines(PathOf, Pairs().Select(p => $"{p.Key} = {p.Value}"));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
