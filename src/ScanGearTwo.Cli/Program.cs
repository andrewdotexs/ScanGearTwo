using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using ScanGearTwo.Device;

namespace ScanGearTwo.Cli
{
    internal static class Program
    {
        private const string Usage =
@"sg2 — prove della libreria ScanGearTwo (CanoScan 4200F)

  sg2 info [-v]                      stato dello scanner, sola lettura
  sg2 fw   [--dll F | --fw F]        controlla il firmware Canon, senza scanner
  sg2 init [--dll F | --fw F] [--force] [--lamp] [-v]
                                     inizializza come il driver Canon (firmware, AFE);
                                     --force ricarica il firmware anche se è già attivo,
                                     --lamp accende poi la lampada del piano

  sg2 scan FILE.tif [--dpi N] [--height H] [--warmup S] [-v]
                                     legge il piano a 67, 200, 400, 800, 1600 o 3200 dpi (--dpi, 67), alto H
                                     (1/3200 di pollice, tutto il piano), RGB 16 bit, con lo shading
                                     dalla striscia bianca (--no-shading per i dati grezzi);
                                     salva anche FILE.png (8 bit sRGB, per guardarla) e FILE.raw;
                                     --warmup: secondi massimi di riscaldamento se la lampada era spenta
                                     (300; si ferma prima quando il bianco è stabile);
                                     prima calibra l'AFE sulla striscia (--no-afe per saltarla,
                                     --gain R,G,B / --offset R,G,B esadecimali come partenza o valori fissi),
                                     partendo dai valori salvati in %LOCALAPPDATA%\ScanGearTwo\Calibrazione;
                                     --riusa-bianco M: usa il bianco salvato se ha meno di M minuti e la
                                     lampada era già accesa, senza leggere la striscia
  sg2 shade FILE.raw BIANCO.raw OUT.tif [--dpi N] [--fase 0|1] [--lettura L] [--width W]
                                     rifà lo shading su una scansione già salvata, senza scanner
  sg2 startpos [--misura]            mostra la posizione di partenza; --misura trova la fine della
                                     striscia bianca e l'inizio del vetro che ne risulta
  sg2 afe [--dpi N] [--prove G:O,G:O,...]
                                     calibra guadagni e offset AFE sulla striscia bianca alla risoluzione
                                     data e salva la calibrazione; con --prove legge invece la striscia con ogni coppia
                                     guadagno:offset (esadecimale, uguale sui tre canali)
  sg2 lampada [--secondi S]          legge la striscia finché il bianco della lampada è stabile (al massimo
                                     S secondi, 300) e stampa il verde in 8 zone lungo la riga
  sg2 pellicola FILE.tif [--dpi N] [--lampada] [--no-shading] [--mappa|--senza-mappa] [--y Y] [--height H] [--x X] [--width W]
                                     legge la finestra della pellicola (400–3200 dpi, 400), coordinate
                                     relative alla finestra; --lampada spegne la lampada del piano (come
                                     Canon: si riaccende al prossimo comando del piano), accende quella del
                                     coperchio, la scalda e calibra AFE e bianco sul vetro libero sopra la
                                     guida; senza, si vede solo la luce riflessa dalla lampada del piano;
                                     --mappa: con la guida vuota, salva la mappa della luce della guida,
                                     poi applicata a ogni lettura (--senza-mappa per non correggere);
                                     calibrazione salvata come per il piano (pellicola-<dpi>.cal);
                                     --riusa-bianco M: se la lampada del coperchio era già accesa e il
                                     bianco salvato ha meno di M minuti, niente riscaldamento né bianco;
                                     con la lampada la finestra parte dal bordo della guida trovato
                                     (--posizione-fissa: Y 9842, X 11276);
                                     --fotogramma N (strisce, 1–4) / --diapositiva N (1–2): solo quello;
                                     --posa-lunga F: una seconda lettura con posa × F (1–4) e lo stesso
                                     AFE, salvata come FILE-xF.tif, per la multi-esposizione
  sg2 inverti NEG.tif POS.png [--dpi N] [--nero 1/N] [--bn] [--luce L] [--contrasto C]
                                     [--saturazione S] [--caldo T] [--magenta M] (regolazioni, −1…+1)
                                     inverte un negativo letto con sg2 pellicola (tutta la guida, 400 dpi):
                                     ogni fotogramma con la sua gamma di densità; non usa lo scanner
  sg2 unisci NORM.tif LUNGA.tif OUT.tif [--fattore F]
                                     unisce una lettura normale e una con posa × F (multi-esposizione)
  sg2 migliora IN OUT [--ingrandisci 1|2|4] [--liscia A] [--rumore N] [--cpu] [--prova-rumore N]
                    [--polvere P] [--difetti chiari|scuri|entrambi] [--maschera M.png] [--bianco F] [--colora]
                                     correzioni AI su un file (TIFF, PNG, JPEG): --rumore N toglie rumore
                                     e grana (livello 0–50), --ingrandisci la super-risoluzione, --liscia
                                     quanto essa leviga (0–1, 0,5); --prova-rumore N aggiunge rumore
                                     gaussiano N e misura quanto ne toglie (controllo del modello);
                                     --polvere P toglie polvere e graffi col nostro rilevatore (P è la
                                     probabilità oltre cui un pixel è un difetto, 0,5; più bassa ne trova
                                     di più), chiari sui negativi (di base), scuri sulle diapositive;
                                     --maschera salva in rosso quel che ha trovato; --bianco F toglie la
                                     dominante con la nostra rete (F = quota, 0–1); --colora dà i colori a
                                     una foto in bianco e nero (DDColor)
  sg2 home                           riporta il carrello a casa
  sg2 calibrazione [--prova]         controlla le calibrazioni salvate: strisce anomale nel bianco e luce
                                     della lampada rispetto alla prima volta; non usa lo scanner. --prova
                                     mette in ogni bianco una macchia finta (8 % più scura, 0,3 mm) e
                                     dice se la trova
  sg2 tasti [--secondi S]            per S secondi (40) legge 0x2D, lo stato 0x40 e 0xFFE2 dieci volte al
                                     secondo e stampa ogni cambiamento: per trovare i pulsanti del fronte
  sg2 reg  R [V]                   legge il registro ASIC R (esadecimale), o vi scrive V
  sg2 regs A B                       legge i registri da A a B (esadecimale), 16 per riga
  sg2 reset                          invia 0xB0: lo scanner torna alla boot ROM
  sg2 dram A N                      legge N byte di DRAM dall'indirizzo A (parole, esadecimale)

  --dll F   CNQL3203.DLL del pacchetto Canon (risorsa IDR_FIRMWARE)
  --fw F    file CNQF3203.bin
  -v        stampa ogni comando inviato
  --winusb, --usbscan   trasporto: WinUSB o driver Canon (di solito si sceglie da solo)";

        private static int Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            if (args.Length == 0 || args[0] == "-h" || args[0] == "--help")
            {
                Console.WriteLine(Usage);
                return args.Length == 0 ? 1 : 0;
            }
            try
            {
                switch (args[0])
                {
                    case "info": return Info(args);
                    case "fw": return CheckFirmware(args);
                    case "init": return Init(args);
                    case "reg": return Register(args);
                    case "regs": return Registers(args);
                    case "reset": return Reset(args);
                    case "dram": return Dram(args);
                    case "motor": return Motor(args);
                    case "scan": return Scan(args);
                    case "home": return Home(args);
                    case "ferma": return Stop(args);
                    case "tasti": return Buttons(args);
                    case "shade": return Shade(args);
                    case "startpos": return StartPos(args);
                    case "afe": return Afe(args);
                    case "lampada": return Lamp(args);
                    case "calibrazione": return CheckCalibration(args);
                    case "pellicola": return FilmScan(args);
                    case "inverti": return Invert(args);
                    case "unisci": return Merge(args);
                    case "migliora": return Enhance(args);
                    default:
                        Console.Error.WriteLine($"Comando sconosciuto: {args[0]}\n\n{Usage}");
                        return 1;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Console.Error.WriteLine($"Errore: {e.Message}");
                if (args.Contains("--traccia")) Console.Error.WriteLine(e);
                return 2;
            }
        }

        private static int Info(string[] args)
        {
            using (var s = Open(args))
            {
                Console.WriteLine($"Dispositivo:     {s.Identity}");
                var status = s.ReadStatus();
                Console.WriteLine($"Stato 0x40:      {status}  ({(status.Ready ? "pronto" : "occupato")}," +
                                  $" {(status.FirmwareRunning ? "firmware attivo" : "boot ROM")})");
                byte ffe2 = s.ReadRegister(Scanner.RegFirmwareState);
                Console.WriteLine($"0xFFE2:          {ffe2:X2}  (firmware {((ffe2 & 0x80) != 0 ? "caricato" : "da caricare")})");
                if ((ffe2 & 0x80) != 0)
                    Console.WriteLine($"Versione 0x80:   {s.ReadFirmwareVersion()}");
                Console.WriteLine($"0xFE00:          {s.ReadRegister(Scanner.RegModel):X2}");
                Console.WriteLine($"0xFE1F:          {s.ReadRegister(Scanner.RegFE1F):X2}");
                Console.WriteLine($"0xFDF6:          {s.ReadRegister(Scanner.RegBootWarmup):X2}");
                Console.WriteLine($"Lampade:         0xFFB0={s.ReadRegister(Scanner.RegLampOut):X2}" +
                                  $" 0xFFB1={s.ReadRegister(Scanner.RegLampLevel):X2}" +
                                  $" 0xFFBF={s.ReadRegister(Scanner.RegFFBF):X2}");
            }
            return 0;
        }

        private static int CheckFirmware(string[] args)
        {
            var fw = LoadFirmware(args);
            string sha;
            using (var h = SHA256.Create())
                sha = BitConverter.ToString(h.ComputeHash(fw.Image)).Replace("-", "").ToLowerInvariant();
            Console.WriteLine($"Origine:   {fw.Source}");
            Console.WriteLine($"Versione:  {fw.Version}");
            Console.WriteLine($"Byte:      {fw.Image.Length} (inviati {fw.Padded().Length})");
            Console.WriteLine($"SHA-256:   {sha}");
            return 0;
        }

        private static int Init(string[] args)
        {
            var fw = LoadFirmware(args);
            using (var s = Open(args))
            {
                Console.WriteLine($"Dispositivo:  {s.Identity}");
                var r = s.Initialize(fw, args.Contains("--force"));
                Console.WriteLine(r.FirmwareLoaded
                    ? $"Firmware caricato da {fw.Source}" + (r.PreviousVersion != null ? $" (prima: {r.PreviousVersion})" : "")
                    : "Firmware già attivo, non ricaricato");
                Console.WriteLine($"Versione:     {r.FirmwareVersion}");
                Console.WriteLine($"Modello:      {r.ModelFlag}");
                if (args.Contains("--lamp"))
                {
                    s.FilmLampOff();
                    s.FlatbedLampOn();
                    Console.WriteLine("Lampada del piano accesa");
                }
                Console.WriteLine($"Stato 0x40:   {s.ReadStatus()}");
            }
            return 0;
        }

        private static int Register(string[] args)
        {
            ushort reg = Convert.ToUInt16(args[1], 16);
            using (var s = Open(args))
            {
                if (args.Length > 2 && args[2] != "-v") s.WriteRegister(reg, Convert.ToByte(args[2], 16));
                Console.WriteLine($"0x{reg:X4} = {s.ReadRegister(reg):X2}");
            }
            return 0;
        }

        /// <summary>
        /// Polls what Canon's STI driver polled every 0.51 s for the front buttons (0x40, 0xFFE2, 0x2D), ten times a
        /// second, and prints each change: press the buttons one at a time to see which byte and bit each one moves.
        /// </summary>
        private static int Buttons(string[] args)
        {
            double seconds = double.Parse(Option(args, "--secondi") ?? "40", System.Globalization.CultureInfo.InvariantCulture);
            using (var s = Open(args))
            {
                var r = s.Initialize(LoadFirmware(args));
                Console.WriteLine(r.FirmwareLoaded ? "Firmware caricato" : "Firmware già attivo");
                Console.WriteLine($"Per {seconds:0} s: premi COPY, SCAN, PDF ed E-MAIL uno alla volta, con qualche secondo fra l'uno e l'altro");
                string last = null;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < seconds)
                {
                    byte b2d = s.Query(0x2D, 0, 1)[0];
                    var status = s.ReadStatus().Raw;
                    byte ffe2 = s.ReadRegister(Scanner.RegFirmwareState);
                    string now = $"0x2D {b2d:X2} ({Convert.ToString(b2d, 2).PadLeft(8, '0')}), stato {BitConverter.ToString(status).Replace("-", " ")}, 0xFFE2 {ffe2:X2}";
                    if (now != last) Console.WriteLine($"{clock.Elapsed.TotalSeconds,6:0.0} s  {now}");
                    last = now;
                    System.Threading.Thread.Sleep(100);
                }
            }
            return 0;
        }

        private static int Registers(string[] args)
        {
            ushort from = Convert.ToUInt16(args[1], 16), to = Convert.ToUInt16(args[2], 16);
            using (var s = Open(args))
            {
                for (int row = from & ~0xF; row <= to; row += 16)
                {
                    var line = new System.Text.StringBuilder($"{row:X4}:");
                    for (int a = row; a < row + 16; a++)
                        line.Append(a < from || a > to ? "   " : $" {s.ReadRegister((ushort)a):X2}");
                    Console.WriteLine(line);
                }
            }
            return 0;
        }

        private static int Reset(string[] args)
        {
            using (var s = Open(args))
            {
                s.Send(Scanner.CmdStartFirmware, 0, new byte[] { 0, 0 }, wait: true);
                System.Threading.Thread.Sleep(100);
                Console.WriteLine($"Stato 0x40: {s.ReadStatus()}  0xFFE2: {s.ReadRegister(Scanner.RegFirmwareState):X2}");
            }
            return 0;
        }

        /// <summary>sg2 motor ydpi step exp a int d8 out.bin [--move] — builds a motor table without the scanner.</summary>
        private static int Motor(string[] args)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var canon = new CanonTables(Option(args, "--dll") ?? FindCanonDll());
            var t = MotorTable.Build(canon, int.Parse(args[1]), double.Parse(args[2], inv), double.Parse(args[3], inv),
                int.Parse(args[4]), int.Parse(args[5]), int.Parse(args[6]), move: args.Contains("--move"));
            File.WriteAllBytes(args[7], t.Table);
            Console.WriteLine($"timer={t.Timer} scan={t.ScanPeriod} 0x2B = " + string.Join(" ", t.Sections.Select(v => v.ToString("X4"))) + (t.ScanSpeedReachable ? "" : "  (velocità non raggiungibile)"));
            return 0;
        }

        private static int Dram(string[] args)
        {
            uint address = Convert.ToUInt32(args[1], 16);
            int count = int.Parse(args[2]);
            using (var s = Open(args))
            {
                var d = s.ReadDram(address, count);
                for (int i = 0; i < d.Length; i += 16)
                    Console.WriteLine($"{address + (uint)i / 2:X6}: " +
                        BitConverter.ToString(d, i, Math.Min(16, d.Length - i)).Replace("-", " "));
            }
            return 0;
        }

        /// <summary>sg2 ferma: ends a read left halfway (sg2 killed while reading), then brings the carriage home.</summary>
        private static int Stop(string[] args)
        {
            var canon = new CanonTables(Option(args, "--dll") ?? FindCanonDll());
            using (var s = Open(args))
            {
                s.Log = Console.WriteLine;
                Console.WriteLine($"Stato 0x40 prima: {s.ReadStatus()}");
                s.StopRead();
                s.ReturnHome(canon);
                Console.WriteLine($"Stato 0x40 dopo: {s.ReadStatus()}");
            }
            return 0;
        }

        private static int Home(string[] args)
        {
            var canon = new CanonTables(Option(args, "--dll") ?? FindCanonDll());
            using (var s = Open(args))
            {
                Console.WriteLine($"Posizione: {s.ReadPosition()}");
                s.ReturnHome(canon);
                Console.WriteLine($"Posizione: {s.ReadPosition()}");
            }
            return 0;
        }

        private static int Scan(string[] args)
        {
            string tif = args.Length > 1 && !args[1].StartsWith("-") ? args[1] : "scan.tif";
            string warm = Option(args, "--warmup");
            int warmup = warm != null ? int.Parse(warm) : (int)LampWarmUp.DefaultMaxSeconds;
            string dll = Option(args, "--dll") ?? FindCanonDll()
                ?? throw new FileNotFoundException("CNQL3203.DLL del pacchetto Canon non trovata: indicarla con --dll.");
            var canon = new CanonTables(dll);
            var fw = Firmware.FromCanonDll(dll);

            using (var s = Open(args))
            {
                bool lampWasOn = Prepare(s, fw, canon, warmup);

                var settings = new ScanSettings();
                string dpi = Option(args, "--dpi");
                if (dpi != null) settings.Dpi = int.Parse(dpi);
                string mode = Option(args, "--mode");
                if (mode != null) settings.Mode = Convert.ToByte(mode, 16);
                string aOpt = Option(args, "--a");
                if (aOpt != null) settings.A = int.Parse(aOpt);
                string chunk = Option(args, "--chunk");
                if (chunk != null) settings.ReadChunk = int.Parse(chunk);
                string width = Option(args, "--width"), height = Option(args, "--height");
                if (width != null) settings.Width = int.Parse(width);
                if (height != null) settings.Height = int.Parse(height);
                string x = Option(args, "--x"), y = Option(args, "--y");
                if (x != null) settings.X = int.Parse(x);
                if (y != null) settings.Y = int.Parse(y);
                if (args.Contains("--8bit")) settings.Bits16 = false;
                if (args.Contains("--muovi")) settings.MoveFirst = true;
                string ffe1 = Option(args, "--ffe1");
                if (ffe1 != null) settings.Ffe1Bits = Convert.ToByte(ffe1, 16);
                string depth = Option(args, "--depth");
                if (depth != null) settings.ReadDepth = int.Parse(depth);
                string exp = Option(args, "--exposure");
                if (exp != null) settings.ExposureMs = double.Parse(exp, System.Globalization.CultureInfo.InvariantCulture);

                // --startpos Y[,X]: temporary start position (0x29, in 1/3200"), restored after the return home.
                (int Y, int X)? savedStart = null;
                string sp = Option(args, "--startpos");
                if (sp != null)
                {
                    savedStart = s.ReadStartPosition();
                    var yx = sp.Split(',').Select(int.Parse).ToArray();
                    s.WriteStartPosition(yx[0], yx.Length > 1 ? yx[1] : savedStart.Value.X);
                    Console.WriteLine($"Posizione di partenza {savedStart} → {s.ReadStartPosition()}");
                }

                ShadingReference shading = null;
                // At 3200 dpi the reads stop before the padding past the sensor: the black comes from a read apart.
                bool blackApart = !s.ReadsPadding(settings);
                settings.AfeGain = Bytes3(Option(args, "--gain"));
                settings.AfeOffset = Bytes3(Option(args, "--offset"));
                if (!args.Contains("--no-shading"))
                {
                    // Saved AFE values start the calibration; with --riusa-bianco a recent saved white replaces the
                    // strip read, but only if the lamp was already on (after a warm-up it is not where it was).
                    string reuse = Option(args, "--riusa-bianco");
                    var cal = ScanCalibration.Prepare(s, canon, settings, new CalibrationStore(),
                        reuse != null && lampWasOn ? TimeSpan.FromMinutes(double.Parse(reuse, System.Globalization.CultureInfo.InvariantCulture)) : (TimeSpan?)null,
                        fixedAfe: args.Contains("--no-afe"), log: Console.WriteLine);
                    shading = cal.Reference;
                    if (cal.WhiteReused)
                        Console.WriteLine($"Bianco salvato riusato ({(DateTime.UtcNow - cal.Saved.TimeUtc).TotalMinutes:0} min fa), " +
                            $"AFE guadagno {AfeCalibration.Hex(cal.Saved.Gain)}, offset {AfeCalibration.Hex(cal.Saved.Offset)}");
                    else
                    {
                        if (cal.Afe != null)
                            Console.WriteLine($"AFE: guadagno {AfeCalibration.Hex(cal.Afe.Gain)}, offset {AfeCalibration.Hex(cal.Afe.Offset)} " +
                                $"in {cal.Afe.Reads} letture" + (cal.Saved != null ? ", partendo dai valori salvati" : "") +
                                (cal.Afe.Converged ? "" : " (obiettivi non raggiunti)"));
                        File.WriteAllBytes(Path.ChangeExtension(tif, ".white.raw"), cal.Strip.Data);
                    }
                    var dark = Enumerable.Range(0, shading.Pixels).Where(x => shading.BlackColumns[x]).ToArray();
                    int valid = shading.Valid.Count(v => v);
                    Console.WriteLine((cal.WhiteReused ? "Bianco salvato" : "Bianco dalla striscia") + $": nero R/G/B {ShadingReference.Describe(shading.Black)}, " +
                        (dark.Length > 0 ? $"colonne del nero {dark.First()}–{dark.Last()}" : "nero letto a parte") +
                        $", colonne valide {valid}, bianco − nero al centro " +
                        string.Join("/", shading.Span.Select(w => w[shading.Pixels / 2].ToString("0"))));
                }

                RawScan raw;
                double[][] scanBlack = null;
                try
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    int lastPct = -1;
                    // The data go straight to the .raw file: at 3200 dpi the whole glass is about 6 GB.
                    raw = s.ReadFlatbed(canon, settings, (got, total) =>
                    {
                        int pct = (int)(got * 100 / total);
                        if (pct / 10 != lastPct / 10) Console.Write($" {pct}%");
                        lastPct = pct;
                    }, Path.ChangeExtension(tif, ".raw"));
                    Console.WriteLine($"\nLetti {raw.DataLength} byte: {raw.Lines} righe × {raw.BytesPerLine} byte in {clock.Elapsed.TotalSeconds:0.0} s");
                    // A pause of seconds between two blocks: the scanner filled its buffer, backed up and restarted,
                    // which leaves a faint seam in the image.
                    int restarts = raw.ReadTimesMs.Zip(raw.ReadTimesMs.Skip(1), (a, b) => b - a).Count(g => g > 1000);
                    if (restarts > 0) Console.WriteLine($"Attenzione: lo scanner si è fermato ed è ripartito {restarts} volte (il PC non leggeva abbastanza in fretta).");
                    double slowest = raw.ReadTimesMs.Zip(raw.ReadTimesMs.Skip(1), (a, b) => b - a).DefaultIfEmpty(0).Max();
                    Console.WriteLine($"Pausa più lunga fra due blocchi {slowest:0.0} ms; raccolte del GC (gen. 0/1/2) " +
                        string.Join("/", raw.GarbageCollections));

                    File.WriteAllLines(Path.ChangeExtension(tif, ".times.txt"),
                        raw.ReadTimesMs.Select(t => t.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)));
                    s.ReturnHome(canon);
                    if (shading != null && blackApart) scanBlack = s.ReadPaddingBlack(canon, settings);
                    Console.WriteLine("Carrello a casa");
                }
                finally
                {
                    if (savedStart != null)
                    {
                        s.ReturnHome(canon);
                        s.WriteStartPosition(savedStart.Value.Y, savedStart.Value.X);
                        Console.WriteLine($"Posizione di partenza ripristinata: {s.ReadStartPosition()}");
                    }
                }
                if (shading != null && scanBlack == null) scanBlack = ScanBlack(shading, raw);
                Develop(raw, shading, scanBlack, tif, settings.Dpi);
            }
            return 0;
        }

        /// <summary>
        /// Black of a read from its padding columns. If the padding holds image, the read is shifted by a lost USB
        /// packet and the black of the strip is used instead.
        /// </summary>
        private static double[][] ScanBlack(ShadingReference shading, RawScan raw)
        {
            var black = shading.MeasureBlack(raw, out int shifted);
            if (shifted < 0) return black;
            Console.WriteLine($"Attenzione: lettura sfasata dalla riga {shifted} (pacchetto USB perso: fermare stisvc).");
            return shading.Black;
        }

        /// <summary>
        /// Shading (when <paramref name="shading"/> is given), colour assembly and files: 16-bit TIFF, PNG preview and
        /// per-channel statistics. One row at a time, so a read of several GB on disk goes through.
        /// </summary>
        /// <param name="after">Correction of each assembled row after the shading (film light map), or null.</param>
        private static void Develop(RawScan raw, ShadingReference shading, double[][] black, string tif, int dpi,
            double target = ShadingReference.DefaultTarget, Action<int, ushort[]> after = null)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (shading != null) Console.WriteLine($"Shading con il nero R/G/B {ShadingReference.Describe(black)}");
            // Raw samples at full scale within the image: the AFE gain is too high for what is on the glass.
            var saturated = new long[3];
            raw.ForEachLine((y, buf, offset) =>
            {
                for (int c = 0; c < 3; c++)
                    for (int x = 0, i = offset + c * raw.Pixels * 2; x < raw.OutputPixels; x++, i += 2)
                        if (buf[i] == 0xFF && buf[i + 1] == 0xFF) saturated[c]++;
            });
            Console.WriteLine($"Campioni grezzi saturi R/G/B {string.Join("/", saturated)} " +
                $"({string.Join("/", saturated.Select(n => (100.0 * n / ((long)raw.OutputPixels * raw.Lines)).ToString("0.000")))} %)");
            int w = raw.OutputPixels, h = LineAssembler.Height(raw);
            var preview = new PreviewImage(w, h, dpi);
            var min = new[] { 65535, 65535, 65535 };
            var max = new int[3];
            var sum = new long[3];
            using (var tiff = new TiffWriter(tif, w, h, dpi))
                LineAssembler.AssembleRows(raw, shading?.LineCorrector(raw, black, target), (y, row) =>
                {
                    after?.Invoke(y, row);
                    tiff.WriteRow(row);
                    preview.AddRow(y, row);
                    for (int i = 0; i < row.Length; i += 3)
                        for (int c = 0; c < 3; c++)
                        {
                            int v = row[i + c];
                            sum[c] += v;
                            if (v < min[c]) min[c] = v;
                            if (v > max[c]) max[c] = v;
                        }
                });
            string png = Path.ChangeExtension(tif, ".png");
            if (shading != null) ImageFiles.WriteSrgbPng(png, preview.Pixels, preview.Width, preview.Height);
            else ImageFiles.WritePreviewPng(png, preview.Pixels, preview.Width, preview.Height);
            Console.WriteLine($"Immagine {w} × {h}, salvata in {tif} in {clock.Elapsed.TotalSeconds:0.0} s" +
                (preview.Factor > 1 ? $"; anteprima ridotta 1:{preview.Factor}" : ""));
            for (int c = 0; c < 3; c++)
                Console.WriteLine($"  {"RGB"[c]}: min {min[c]}, media {sum[c] / ((long)w * h)}, max {max[c]}");
        }

        /// <summary>
        /// Initialises the scanner and switches the flatbed lamp on, warming it up if it was off. Returns whether the
        /// lamp was already on.
        /// </summary>
        private static bool Prepare(Scanner s, Firmware fw, CanonTables canon, int warmup, bool keepFilmLamp = false)
        {
            Console.WriteLine($"Dispositivo:  {s.Identity}");
            var r = s.Initialize(fw);
            Console.WriteLine(r.FirmwareLoaded ? "Firmware caricato" : "Firmware già attivo");
            s.WriteDefaultStartPosition();

            bool lampOn = (s.ReadRegister(Scanner.RegLampLevel) & 0x0C) == 0x0C;
            // Film: the flatbed lamp stays as it is (FilmScan switches it off), and so does the film lamp.
            if (keepFilmLamp) return lampOn;
            s.FilmLampOff();
            s.FlatbedLampOn();
            if (!lampOn && warmup > 0)
            {
                Console.WriteLine($"Lampada accesa, riscaldamento fino a {warmup} s, finché il bianco non è stabile");
                Report(LampWarmUp.Run(s, canon, warmup, Console.WriteLine));
            }
            return lampOn;
        }

        private static int StartPos(string[] args)
        {
            string dll = Option(args, "--dll") ?? FindCanonDll()
                ?? throw new FileNotFoundException("CNQL3203.DLL del pacchetto Canon non trovata: indicarla con --dll.");
            var canon = new CanonTables(dll);
            using (var s = Open(args))
            {
                Prepare(s, Firmware.FromCanonDll(dll), canon, (int)LampWarmUp.DefaultMaxSeconds);
                Console.WriteLine($"Posizione di partenza: {s.ReadStartPosition()}");
                if (args.Contains("--misura"))
                {
                    int end = s.MeasureStripEnd(canon);
                    Console.WriteLine($"Fine della striscia bianca: Y {end}; inizio del vetro: Y {end + Scanner.GlassAfterStripEnd} " +
                        $"(predefinita {Scanner.DefaultStartY})");
                }
            }
            return 0;
        }

        /// <summary>
        /// Response of the AFE: the white strip read with each gain:offset pair, and per channel the black (padding
        /// columns), the white − black at the median and at the 1st percentile of the valid columns, and the brightest
        /// white (clipping shows as 65535).
        /// </summary>
        private static int Afe(string[] args)
        {
            string dll = Option(args, "--dll") ?? FindCanonDll()
                ?? throw new FileNotFoundException("CNQL3203.DLL del pacchetto Canon non trovata: indicarla con --dll.");
            var canon = new CanonTables(dll);
            using (var s = Open(args))
            {
                Prepare(s, Firmware.FromCanonDll(dll), canon, (int)LampWarmUp.DefaultMaxSeconds);
                var settings = new ScanSettings();
                string dpi = Option(args, "--dpi");
                if (dpi != null) settings.Dpi = int.Parse(dpi);
                string prove = Option(args, "--prove");
                if (prove == null)
                {
                    settings.AfeGain = Bytes3(Option(args, "--gain"));
                    settings.AfeOffset = Bytes3(Option(args, "--offset"));
                    var store = new CalibrationStore();
                    var afe = ScanCalibration.Prepare(s, canon, settings, store, log: Console.WriteLine).Afe;
                    Console.WriteLine($"Salvata in {store.PathFor(settings.Dpi)}");
                    Console.WriteLine($"AFE a {settings.Dpi} dpi: guadagno {AfeCalibration.Hex(afe.Gain)} " +
                        $"(×{string.Join("/", afe.Gain.Select(g => AfeCalibration.Factor(g).ToString("0.00")))}), " +
                        $"offset {AfeCalibration.Hex(afe.Offset)}, {afe.Reads} letture" + (afe.Converged ? "" : ", obiettivi non raggiunti"));
                    return 0;
                }
                var trials = prove.Split(',').Select(t => t.Split(':'))
                    .Select(t => (Gain: Convert.ToByte(t[0], 16), Offset: Convert.ToByte(t[1], 16))).ToArray();
                bool blackApart = !s.ReadsPadding(settings);
                foreach (var (gain, offset) in trials)
                {
                    settings.AfeGain = new[] { gain, gain, gain };
                    settings.AfeOffset = new[] { offset, offset, offset };
                    var strip = s.ReadWhiteStrip(canon, settings);
                    string save = Option(args, "--salva");
                    if (save != null)
                    {
                        File.WriteAllBytes(Path.Combine(save, $"afe-{settings.Dpi}-{gain:X2}-{offset:X2}.raw"), strip.Data);
                        Console.WriteLine($"  {strip.Pixels} pixel × {strip.Lines} righe");
                    }
                    var r = ShadingReference.FromStrip(strip, blackApart ? s.ReadPaddingBlack(canon, settings) : null);
                    var valid = Enumerable.Range(0, r.Pixels).Where(x => r.Valid[x]).ToArray();
                    if (valid.Length == 0)
                    {
                        Console.WriteLine($"guadagno {gain:X2} offset {offset:X2}: {LampWarmUp.NoLight}");
                        continue;
                    }
                    string Per(Func<int, double> f) => string.Join("/", Enumerable.Range(0, 3).Select(c => f(c).ToString("0")));
                    double Pct(int c, double p)
                    {
                        var v = valid.Select(x => (double)r.Span[c][x]).OrderBy(x => x).ToArray();
                        return v[(int)(p * (v.Length - 1))];
                    }
                    Console.WriteLine($"guadagno {gain:X2} offset {offset:X2}: nero {ShadingReference.Describe(r.Black)}, " +
                        $"bianco − nero mediano {Per(c => Pct(c, 0.5))}, 1° percentile {Per(c => Pct(c, 0.01))}, " +
                        $"bianco massimo {Per(c => valid.Max(x => r.Span[c][x] + r.Black[c][x % 2]))}");
                }
            }
            return 0;
        }

        /// <summary>Watches the lamp on the white strip until it is stable, whether or not it was already on.</summary>
        /// <summary>sg2 calibrazione: the report of <see cref="CalibrationCheck"/>, or its check with a dip put in.</summary>
        private static int CheckCalibration(string[] args)
        {
            var store = new CalibrationStore();
            if (!args.Contains("--prova"))
            {
                Console.WriteLine(CalibrationCheck.Report(store));
                return 0;
            }
            foreach (var f in Directory.GetFiles(store.Folder, "*.cal"))
            {
                var name = Path.GetFileNameWithoutExtension(f).Split('-');
                var cal = store.Load(int.Parse(name[1]), name[0]);
                var r = cal.Reference;
                // In the middle of the lit columns: the brightest stretch of green.
                int lit = Enumerable.Range(0, r.Pixels).Where(x => r.Valid[x]).OrderByDescending(x => r.Span[1][x]).ElementAt(r.Pixels / 50);
                int width = Math.Max(1, (int)Math.Round(0.3 / 25.4 * cal.Dpi));
                for (int c = 0; c < 3; c++)
                    for (int x = lit; x < lit + width && x < r.Pixels; x++) r.Span[c][x] *= 0.92f;
                var hit = CalibrationCheck.Streaks(cal).FirstOrDefault(s => s.Column <= lit + width && s.Column + s.Width >= lit);
                Console.WriteLine($"{name[0]} {cal.Dpi} dpi: macchia alla colonna {lit}, {width} px: " +
                    (hit == null ? "NON trovata" : $"trovata, colonne {hit.Column}–{hit.Column + hit.Width - 1}, {hit.Depth * 100:0} %"));
            }
            return 0;
        }

        private static int Lamp(string[] args)
        {
            string dll = Option(args, "--dll") ?? FindCanonDll()
                ?? throw new FileNotFoundException("CNQL3203.DLL del pacchetto Canon non trovata: indicarla con --dll.");
            var canon = new CanonTables(dll);
            double seconds = double.Parse(Option(args, "--secondi") ?? LampWarmUp.DefaultMaxSeconds.ToString(),
                System.Globalization.CultureInfo.InvariantCulture);
            using (var s = Open(args))
            {
                bool wasOn = Prepare(s, Firmware.FromCanonDll(dll), canon, 0);
                Console.WriteLine(wasOn ? "Lampada già accesa" : "Lampada accesa ora");
                Report(LampWarmUp.Run(s, canon, seconds, Console.WriteLine));
            }
            return 0;
        }

        private static void Report(LampWarmUp.Result r)
        {
            Console.WriteLine(r.Stable
                ? $"Lampada stabile dopo {r.Seconds:0} s ({r.Reads} letture)"
                : $"Attenzione: lampada non ancora stabile dopo {r.Seconds:0} s (variazione {100 * r.LastChange:0.00} % in {LampWarmUp.Window:0} s)");
            if (r.Evenness < LampWarmUp.DarkZone)
                Console.WriteLine($"Attenzione: una zona della lampada è al {100 * r.Evenness:0} % della più chiara: un'estremità non è accesa.");
        }

        /// <summary>
        /// Film read: the start position moved to the film window for the whole command, the film exposure, and with
        /// --lampada the film lamp, its warm-up and an AFE calibration on the bare glass above the holder.
        /// </summary>
        private static int FilmScan(string[] args)
        {
            string tif = args.Length > 1 && !args[1].StartsWith("-") ? args[1] : "pellicola.tif";
            string dll = Option(args, "--dll") ?? FindCanonDll()
                ?? throw new FileNotFoundException("CNQL3203.DLL del pacchetto Canon non trovata: indicarla con --dll.");
            var canon = new CanonTables(dll);
            bool lamp = args.Contains("--lampada");
            var store = new CalibrationStore();
            var settings = Film.Settings(int.Parse(Option(args, "--dpi") ?? "400"));
            // --fotogramma N / --diapositiva N: the window of one frame or slide; --x … --height still override it.
            string frame = Option(args, "--fotogramma"), slide = Option(args, "--diapositiva");
            if (frame != null || slide != null)
            {
                var (fx, fy, fw, fh) = frame != null ? Film.Frame(int.Parse(frame)) : Film.Slide(int.Parse(slide));
                settings.X = fx;
                settings.Y = fy;
                settings.Width = fw;
                settings.Height = fh;
            }
            string x = Option(args, "--x"), y = Option(args, "--y"), width = Option(args, "--width"), height = Option(args, "--height");
            if (x != null) settings.X = int.Parse(x);
            if (y != null) settings.Y = int.Parse(y);
            if (width != null) settings.Width = int.Parse(width);
            if (height != null) settings.Height = int.Parse(height);
            string exp = Option(args, "--exposure");
            if (exp != null) settings.ExposureMs = double.Parse(exp, System.Globalization.CultureInfo.InvariantCulture);

            using (var s = Open(args))
            {
                bool flatbedOn = Prepare(s, Firmware.FromCanonDll(dll), canon, (int)LampWarmUp.DefaultMaxSeconds, keepFilmLamp: lamp);
                if (!lamp && !flatbedOn) s.FlatbedLampOn();
                s.WriteStartPosition(Film.StartY, Film.StartX);
                try
                {
                    ShadingReference shading = null;
                    if (lamp)
                    {
                        bool wasOn = s.FilmLampSwitchedOn;
                        // As Canon: the flatbed lamp off first, then the film lamp. Its light reflected by the film
                        // would add up to 11 % of the white (red). It comes back on, with warm-up, at the next
                        // flatbed command.
                        s.FlatbedLampOff();
                        s.FilmLampOn();
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        while (!s.FilmLampLit && clock.Elapsed.TotalSeconds < 5) System.Threading.Thread.Sleep(100);
                        if (!s.FilmLampLit)
                            throw new ScannerException("La lampada del coperchio non risulta accesa: l'unità pellicola è collegata?");
                        Console.WriteLine(wasOn ? "Lampada del coperchio già accesa" : $"Lampada del coperchio accesa in {clock.Elapsed.TotalSeconds:0.0} s");
                        // With --riusa-bianco a recent saved white replaces both the warm-up and the white read, but
                        // only if the film lamp was already on: it was then switched on and warmed up by an earlier
                        // film command, at most that many minutes ago.
                        string reuse = Option(args, "--riusa-bianco");
                        var reuseWhite = reuse != null && wasOn
                            ? TimeSpan.FromMinutes(double.Parse(reuse, System.Globalization.CultureInfo.InvariantCulture)) : (TimeSpan?)null;
                        bool shade = !args.Contains("--no-shading");
                        var saved = store.Load(settings.Dpi, CalibrationStore.Film);
                        if (!shade || reuseWhite == null || saved == null || DateTime.UtcNow - saved.TimeUtc > reuseWhite.Value)
                            // Always checked otherwise: an old CCFL may not have struck yet even when it reads as lit.
                            Report(LampWarmUp.Run(s, canon, LampWarmUp.DefaultMaxSeconds, Console.WriteLine,
                                    w => Film.ReadWhite(s, canon, w), Film.Settings(800)));
                        // The window from the edges of the holder, unless --posizione-fissa; the fixed one when the
                        // edges are not where a holder can be.
                        if (!args.Contains("--posizione-fissa"))
                        {
                            var found = Film.FindHolder(s, canon, Console.WriteLine);
                            if (found != null) s.WriteStartPosition(found.Value.Y, found.Value.X);
                            else Console.WriteLine("Bordo della guida non trovato: posizione fissa");
                        }
                        if (shade)
                        {
                            var cal = ScanCalibration.Prepare(s, canon, settings, store, reuseWhite, log: Console.WriteLine,
                                kind: CalibrationStore.Film, readWhite: w => Film.ReadWhite(s, canon, w), targetSpan: Film.TargetSpan);
                            if (cal.WhiteReused)
                                Console.WriteLine($"Bianco salvato riusato ({(DateTime.UtcNow - cal.Saved.TimeUtc).TotalMinutes:0} min fa), " +
                                    $"AFE guadagno {AfeCalibration.Hex(cal.Saved.Gain)}, offset {AfeCalibration.Hex(cal.Saved.Offset)}");
                            else
                            {
                                Console.WriteLine($"AFE: guadagno {AfeCalibration.Hex(cal.Afe.Gain)}, offset {AfeCalibration.Hex(cal.Afe.Offset)} " +
                                    $"in {cal.Afe.Reads} letture" + (cal.Saved != null ? ", partendo dai valori salvati" : "") +
                                    (cal.Afe.Converged ? "" : " (obiettivi non raggiunti)"));
                                File.WriteAllBytes(Path.ChangeExtension(tif, ".white.raw"), cal.Strip.Data);
                                // Through the white mat the light is a third of the bare lamp's, and even the
                                // highest gain falls short.
                                if (cal.Afe.Gain.Contains((byte)0xFF))
                                    Console.WriteLine("Attenzione: luce della pellicola troppo debole anche al guadagno massimo. " +
                                        "Il tappetino bianco è ancora nel coperchio?");
                            }
                            shading = cal.Reference;
                        }
                    }
                    else Console.WriteLine("Lampada del coperchio spenta: solo luce riflessa");

                    // --bianco: the white read itself (bare glass above the holder), raw, to look at it.
                    var raw = args.Contains("--bianco") ? Film.ReadWhite(s, canon, settings,
                            int.Parse(Option(args, "--bianco-y") ?? Film.WhiteY.ToString()),
                            int.Parse(Option(args, "--bianco-altezza") ?? Film.WhiteHeight.ToString()))
                        : s.ReadFlatbed(canon, settings, null, Path.ChangeExtension(tif, ".raw"));
                    if (raw.Data != null) File.WriteAllBytes(Path.ChangeExtension(tif, ".raw"), raw.Data);
                    Console.WriteLine($"Letti {raw.DataLength} byte: {raw.Lines} righe × {raw.Pixels} pixel");
                    var start = s.ReadStartPosition();
                    s.ReturnHome(canon);
                    var black = shading != null ? ScanBlack(shading, raw) : null;
                    // --mappa: the read is the empty holder, and becomes its light map.
                    bool build = args.Contains("--mappa");
                    if (build)
                    {
                        if (shading == null) throw new ArgumentException("La mappa si fa con --lampada, senza --no-shading.");
                        var map = FilmMap.Build(FilmMap.DefaultHolder, raw, settings, start, shading, black);
                        map.Save(store);
                        var picture = map.Picture(out int pw, out int ph);
                        ImageFiles.WritePreviewPng(Path.ChangeExtension(tif, ".mappa.png"), picture, pw, ph);
                        Console.WriteLine($"Mappa della guida ({map.Columns} × {map.Rows} celle) salvata in {FilmMap.PathFor(store, FilmMap.DefaultHolder)}");
                    }
                    else if (shading != null && Option(args, "--fotogramma") == null && Option(args, "--diapositiva") == null)
                        Console.WriteLine($"Contenuto della guida: {Film.RecogniseContent(raw, settings, shading, black)}");
                    FilmMap light = null;
                    if (!build && shading != null && !args.Contains("--senza-mappa"))
                    {
                        light = FilmMap.Load(store, FilmMap.DefaultHolder);
                        Console.WriteLine(light != null ? $"Mappa della guida del {light.TimeUtc.ToLocalTime():g}"
                            : "Nessuna mappa della guida (sg2 pellicola --lampada --mappa con la guida vuota): luce non corretta lungo la guida");
                    }
                    Develop(raw, shading, black, tif, settings.Dpi, Film.ShadingTarget, light?.RowCorrector(settings, start));

                    // --posa-lunga F: a second read of the same area, exposure × F with the same AFE, for multi-exposure:
                    // the bare glass saturates, the dense parts of the film get F times the light. Shaded with the same
                    // white, so it comes out about F times brighter.
                    string longer = Option(args, "--posa-lunga");
                    if (longer != null && shading != null && !build)
                    {
                        double f = double.Parse(longer, System.Globalization.CultureInfo.InvariantCulture);
                        if (f <= 1 || f > 4) throw new ArgumentException("--posa-lunga va da 1 a 4 (Canon arriva a 2).");
                        if (f > FilmJob.LongFactor(settings.Dpi, f) + 1e-9)
                            throw new ArgumentException($"A {settings.Dpi} dpi la posa lunga arriva a × {FilmJob.LongFactor(settings.Dpi, f):0.#}: " +
                                "il carrello non va più piano che con Canon.");
                        var second = settings.Clone();
                        second.ExposureMs = (settings.ExposureMs ?? Film.DefaultExposureMs(settings.Dpi)) * f;
                        Console.WriteLine($"Seconda lettura con posa {second.ExposureMs:0.##} ms, AFE {AfeCalibration.Hex(second.AfeGain)}");
                        string tif2 = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(tif)),
                            Path.GetFileNameWithoutExtension(tif) + $"-x{longer}.tif");
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        var raw2 = s.ReadFlatbed(canon, second, null, Path.ChangeExtension(tif2, ".raw"));
                        if (raw2.Data != null) File.WriteAllBytes(Path.ChangeExtension(tif2, ".raw"), raw2.Data);
                        Console.WriteLine($"Letti {raw2.DataLength} byte: {raw2.Lines} righe × {raw2.Pixels} pixel in {clock.Elapsed.TotalSeconds:0} s");
                        var start2 = s.ReadStartPosition();
                        if (start2 != start) Console.WriteLine($"Attenzione: partenza {start2} invece di {start}");
                        s.ReturnHome(canon);
                        Develop(raw2, shading, ScanBlack(shading, raw2), tif2, settings.Dpi, Film.ShadingTarget, light?.RowCorrector(settings, start));
                    }
                }
                finally
                {
                    s.ReturnHome(canon);
                    s.WriteDefaultStartPosition();
                }
            }
            return 0;
        }

        private static int Shade(string[] args)
        {
            int dpi = int.Parse(Option(args, "--dpi") ?? "67");
            int phase = int.Parse(Option(args, "--fase") ?? "0");   // start position X + X, mod 2 (3200 dpi)
            // Width of the read in 1/3200" (glass plus the padding past the sensor), and of the image.
            int readWidth = int.Parse(Option(args, "--lettura") ?? ScanSettings.MaxWidth.ToString());
            int width = int.Parse(Option(args, "--width") ?? Math.Min(readWidth, ScanSettings.MaxWidth).ToString());
            // The scan stays on disk and is read one line at a time; the strip is small and goes in memory.
            RawScan Load(string path, bool inMemory)
            {
                long length = new FileInfo(path).Length;
                int pixels = FlatbedMode.Pixels(readWidth, dpi, out _), output = width * dpi / 3200;
                return new RawScan
                {
                    Data = inMemory ? File.ReadAllBytes(path) : null, DataPath = path, DataLength = length,
                    Pixels = pixels, OutputPixels = output, ColorShift = FlatbedMode.For(dpi).ColorShift, Stagger = FlatbedMode.For(dpi).Stagger, StaggerPhase = phase,
                    BytesPerSample = 2, Lines = (int)(length / (pixels * 3 * 2)),
                };
            }
            var raw = Load(args[1], false);
            var shading = ShadingReference.FromStrip(Load(args[2], true));
            Console.WriteLine($"Nero del bianco R/G/B {ShadingReference.Describe(shading.Black)}");
            Develop(raw, shading, ScanBlack(shading, raw), args[3], dpi);
            return 0;
        }

        private static byte[] Bytes3(string hex)
        {
            if (hex == null) return null;
            var p = hex.Split(',');
            return Enumerable.Range(0, 3).Select(i => Convert.ToByte(p[Math.Min(i, p.Length - 1)], 16)).ToArray();
        }

        /// <summary>
        /// Inverts a negative saved by <c>sg2 pellicola</c> (linear TIFF of the whole holder, as the preview): each frame
        /// found by <see cref="StripFrames"/> with its own range, the rest with the range of frame 1. No scanner needed.
        /// </summary>
        private static int Invert(string[] args)
        {
            if (args.Length < 3) throw new ArgumentException("Uso: sg2 inverti NEGATIVO.tif POSITIVO.png [--dpi N]");
            int dpi = int.Parse(Option(args, "--dpi") ?? "400");
            double black = 1 / double.Parse(Option(args, "--nero") ?? "256", System.Globalization.CultureInfo.InvariantCulture);
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            double Value(string name) => double.Parse(Option(args, name) ?? "0", ic);
            var adjust = new ToneAdjust(Value("--luce"), Value("--contrasto"), Value("--saturazione"), Value("--caldo"), Value("--magenta"));
            var (rgb, w, h) = ReadTiff(args[1]);
            var s = Film.Settings(dpi);
            var strip = new StripFrames(s, w);
            var row = new ushort[w * 3];
            for (int y = 0; y < h; y++)
            {
                Array.Copy(rgb, (long)y * w * 3, row, 0, row.Length);
                strip.Add(y, row);
            }
            int unit = 3200 / dpi;
            var output = (ushort[])rgb.Clone();
            NegativeInverter first = null;
            var done = new bool[h];
            for (int n = 1; n <= Film.Frames; n++)
            {
                var f = strip.Window(n);
                int x = (f.X - s.X) / unit, y = (f.Y - s.Y) / unit, fw = f.Width / unit, fh = f.Height / unit;
                if (y >= h) continue;
                fh = Math.Min(fh, h - y);
                var colour = NegativeInverter.Measure(rgb, w, h, x, y, fw, fh, black);
                var inv = args.Contains("--bn") ? NegativeInverter.Measure(rgb, w, h, x, y, fw, fh, black, monochrome: true) : colour;
                first = first ?? inv;
                Console.WriteLine($"Fotogramma {n}: {fw} × {fh} px a ({x}, {y}), {inv}" +
                    (colour.LooksMonochrome ? " (sembra bianco e nero)" : " (maschera arancione: a colori)"));
                for (int yy = y; yy < y + fh; yy++)
                {
                    Array.Copy(rgb, (long)yy * w * 3, row, 0, row.Length);
                    inv.Row(row, w);
                    adjust.Row(row, w);
                    Array.Copy(row, 0, output, (long)yy * w * 3, row.Length);
                    done[yy] = true;
                }
            }
            for (int yy = 0; yy < h; yy++)
            {
                if (done[yy] || first == null) continue;
                Array.Copy(rgb, (long)yy * w * 3, row, 0, row.Length);
                first.Row(row, w);
                adjust.Row(row, w);
                Array.Copy(row, 0, output, (long)yy * w * 3, row.Length);
            }
            ImageFiles.WriteSrgbPng(args[2], output, w, h);
            Console.WriteLine($"Positivo: {args[2]}");
            return 0;
        }

        /// <summary>
        /// Merges a normal read and a long one of the same area (<c>sg2 pellicola --posa-lunga F</c>) into one linear
        /// TIFF, and prints shift, factor and the noise of the normal read where the long one replaces it.
        /// </summary>
        private static int Merge(string[] args)
        {
            if (args.Length < 4) throw new ArgumentException("Uso: sg2 unisci NORMALE.tif LUNGA.tif UNITA.tif [--fattore F] [--dpi N]");
            double nominal = double.Parse(Option(args, "--fattore") ?? "2", System.Globalization.CultureInfo.InvariantCulture);
            int dpi = int.Parse(Option(args, "--dpi") ?? "400");
            var (a, w, h) = ReadTiff(args[1]);
            var (b, w2, h2) = ReadTiff(args[2]);
            if (w2 != w || h2 != h) throw new InvalidDataException($"Dimensioni diverse: {w} × {h} e {w2} × {h2}.");
            var m = ExposureMerge.Measure(a, b, w, h, nominal);
            Console.WriteLine($"Lettura lunga rispetto alla normale: {m}");
            foreach (var (low, high) in new[] { (300, 1000), (1000, 3000), (3000, 10000) })
            {
                var noise = m.Noise(a, b, w, h, low, high);
                Console.WriteLine($"Livelli {low}–{high}: rumore della normale R/G/B {noise[0]:0}/{noise[1]:0}/{noise[2]:0}");
            }
            var merged = m.Merge(a, b, w, h);
            long used = 0, total = (long)w * h * 3;
            for (long i = 0; i < total; i++)
                if (b[i] <= ExposureMerge.Full) used++;
            Console.WriteLine($"Campioni presi dalla lettura lunga: {100.0 * used / total:0} %");
            using (var t = new TiffWriter(args[3], w, h, dpi))
            {
                var row = new ushort[w * 3];
                for (int y = 0; y < h; y++)
                {
                    Array.Copy(merged, (long)y * w * 3, row, 0, row.Length);
                    t.WriteRow(row);
                }
            }
            Console.WriteLine($"Unita: {args[3]}");
            return 0;
        }

        /// <summary>An uncompressed RGB 16-bit TIFF as <see cref="TiffWriter"/> writes it (strips one after the other).</summary>
        private static (ushort[] Rgb, int Width, int Height) ReadTiff(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (BitConverter.ToUInt16(bytes, 0) != 0x4949 || BitConverter.ToUInt16(bytes, 2) != 42)
                throw new InvalidDataException("Serve un TIFF classico little-endian scritto da sg2.");
            int ifd = BitConverter.ToInt32(bytes, 4), count = BitConverter.ToUInt16(bytes, ifd);
            int width = 0, height = 0;
            long data = 0;
            for (int i = 0; i < count; i++)
            {
                int e = ifd + 2 + i * 12;
                ushort tag = BitConverter.ToUInt16(bytes, e), type = BitConverter.ToUInt16(bytes, e + 2);
                int n = BitConverter.ToInt32(bytes, e + 4);
                long value = type == 3 && n == 1 ? BitConverter.ToUInt16(bytes, e + 8) : BitConverter.ToUInt32(bytes, e + 8);
                if (tag == 256) width = (int)value;
                else if (tag == 257) height = (int)value;
                else if (tag == 273) data = n == 1 ? value : BitConverter.ToUInt32(bytes, (int)value);
            }
            var rgb = new ushort[(long)width * height * 3];
            Buffer.BlockCopy(bytes, (int)data, rgb, 0, rgb.Length * 2);
            return (rgb, width, height);
        }

        /// <summary>
        /// The AI corrections on a file, timed. With --prova-rumore the input first gets Gaussian noise of that
        /// level (8-bit steps): the gain in PSNR against the clean input checks the converted network.
        /// </summary>
        private static int Enhance(string[] args)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var e = new ScanGearTwo.AI.Enhancer
            {
                Scale = int.Parse(Option(args, "--ingrandisci") ?? "1"),
                ScaleSmoothing = double.Parse(Option(args, "--liscia") ?? "0.5", inv),
                Noise = double.Parse(Option(args, "--rumore") ?? "0", inv),
                Dust = double.Parse(Option(args, "--polvere") ?? "0", inv),
                WhiteBalance = double.Parse(Option(args, "--bianco") ?? "0", inv),
                Colorize = args.Contains("--colora"),
                DustKind = Option(args, "--difetti") == "scuri" ? ScanGearTwo.AI.DustKind.Dark
                    : Option(args, "--difetti") == "entrambi" ? ScanGearTwo.AI.DustKind.Both : ScanGearTwo.AI.DustKind.Light,
                CpuOnly = args.Contains("--cpu"),
                Log = Console.WriteLine,
            };
            using (e)
            {
                var image = ScanGearTwo.AI.RgbImage.Read(args[1]);
                Console.WriteLine($"{args[1]}: {image.Width} × {image.Height}, {image.Dpi} dpi");
                string test = Option(args, "--prova-rumore");
                ushort[] clean = null;
                if (test != null)
                {
                    clean = (ushort[])image.Pixels.Clone();
                    double sd = double.Parse(test, inv) * 257;
                    var rnd = new Random(1);
                    for (long i = 0; i < image.Pixels.LongLength; i++)
                    {
                        double g = Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
                        image.Pixels[i] = (ushort)Math.Max(0, Math.Min(65535, Math.Round(image.Pixels[i] + g * sd)));
                    }
                    Console.WriteLine($"Con rumore {test}: PSNR {Psnr(clean, image.Pixels):0.00} dB");
                }
                var original = Option(args, "--maschera") != null ? (ushort[])image.Pixels.Clone() : null;
                var (w, h) = e.OutputSize(image.Width, image.Height);
                var output = new ushort[(long)w * h * 3];
                string last = null;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                e.Run(image, (y, r) => Array.Copy(r, 0, output, (long)y * r.Length, r.Length), (step, f) =>
                {
                    if (step != last) { Console.WriteLine($"{step}…"); last = step; }
                });
                Console.WriteLine($"Fatto in {clock.Elapsed.TotalSeconds:0.0} s: {w} × {h}");
                var mask = e.LastDustMask;
                if (mask != null) Console.WriteLine($"Polvere e graffi: {e.LastDustCount} difetti");
                if (mask != null && original != null)
                {
                    // The input with what was found painted red.
                    for (long i = 0; i < mask.LongLength; i++)
                        if (mask[i] != 0) { original[i * 3] = 65535; original[i * 3 + 1] = 0; original[i * 3 + 2] = 0; }
                    ImageFiles.WritePng8(Option(args, "--maschera"), original, image.Width, image.Height);
                }
                if (clean != null && e.Scale == 1) Console.WriteLine($"Dopo la pulizia: PSNR {Psnr(clean, output):0.00} dB");
                var result = new ScanGearTwo.AI.RgbImage(w, h, image.Dpi * Math.Max(1, e.Scale), output);
                string ext = Path.GetExtension(args[2]).ToLowerInvariant();
                if (ext == ".tif" || ext == ".tiff")
                    using (var t = new TiffWriter(args[2], w, h, Math.Max(1, result.Dpi)))
                    {
                        var row = new ushort[w * 3];
                        for (int y = 0; y < h; y++)
                        {
                            Array.Copy(output, (long)y * row.Length, row, 0, row.Length);
                            t.WriteRow(row);
                        }
                    }
                else
                    ImageFiles.WritePng8(args[2], output, w, h);
                Console.WriteLine($"Salvato {args[2]}");
            }
            return 0;
        }

        private static double Psnr(ushort[] a, ushort[] b)
        {
            double sum = 0;
            for (long i = 0; i < a.LongLength; i++)
            {
                double d = (a[i] - b[i]) / 257.0;
                sum += d * d;
            }
            return 10 * Math.Log10(255.0 * 255 / (sum / a.LongLength));
        }

        private static Scanner Open(string[] args)
        {
            // WinUSB when it is the driver of the scanner, otherwise the Canon driver; --usbscan / --winusb force one.
            var s = args.Contains("--usbscan") ? Scanner.OpenUsbscan()
                : args.Contains("--winusb") ? Scanner.OpenWinUsb()
                : Scanner.Open();
            if (args.Contains("-v")) s.Log = line => Console.WriteLine("  " + line);
            return s;
        }

        private static Firmware LoadFirmware(string[] args)
        {
            string fw = Option(args, "--fw"), dll = Option(args, "--dll");
            if (fw != null) return Firmware.FromFile(fw);
            if (dll != null) return Firmware.FromCanonDll(dll);
            string found = FindCanonDll();
            if (found == null)
                throw new FileNotFoundException("CNQL3203.DLL del pacchetto Canon non trovata: indicarla con --dll o il firmware con --fw.");
            return Firmware.FromCanonDll(found);
        }

        /// <summary>Development default: vendor\extracted\setupsg\CNQ_X64\CNQL3203.DLL in a parent folder.</summary>
        private static string FindCanonDll() => CanonDll.Find();

        private static string Option(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
