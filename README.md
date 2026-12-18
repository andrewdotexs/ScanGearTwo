<p align="center">
  <img src="docs/immagini/icona.png" alt="Icona di ScanGearTwo" width="160">
</p>

# ScanGearTwo

**English summary.** ScanGearTwo is a new Windows 10/11 (x64) driver and app for the Canon CanoScan 4200F flatbed and film scanner (USB `04a9:221b`), whose original software stopped at Windows 7. It talks to the scanner directly through WinUSB. The calibration (lamp warm-up, AFE, shading) is its own, and so is the film handling: frame detection, negative inversion, multi-exposure. It also offers optional AI tools for upscaling, grain, dust, white balance and colourisation. The protocol was worked out by reverse engineering the original driver for interoperability; no Canon code or file is included. Canon's firmware and tables are read at run time from the official driver package, which the user downloads from Canon. The documentation is in Italian.

---

ScanGearTwo è un driver e un'app nuovi per il **Canon CanoScan 4200F** su Windows 10 e 11 a 64 bit. Il software originale di Canon si ferma a Windows 7.

## Cosa fa

- **Driver proprio:** comunica con lo scanner via WinUSB, senza il driver Canon. L'installer associa WinUSB allo scanner con un pacchetto firmato da un certificato creato sul PC al momento, come fa Zadig.
- **Calibrazione propria:**
  - riscaldamento della lampada controllato sulla striscia bianca;
  - AFE e shading in software;
  - calibrazioni salvate e riusate, con un controllo nel tempo.
- **Piano:** anteprima, scansione da 67 a 3200 dpi, più foto sul vetro, fotocopia, tasti frontali (anche ad app chiusa, con ScanGearTwo Tasti).
- **Pellicola:**
  - guida per negativi e diapositive, con i fotogrammi trovati da soli;
  - inversione dei negativi e multi-esposizione;
  - scansione in serie.
- **AI, facoltativa:**
  - ingrandimento con Real-ESRGAN;
  - rumore e grana con FFDNet;
  - polvere e graffi, bilanciamento del bianco e colorazione del bianco e nero con DDColor;
  - viene usata la GPU (DirectML) se c'è.
- **Riga di comando:** `sg2`, per prove e diagnostica.

## Cosa serve

- Windows 10 o 11 a 64 bit, .NET Framework 4.8.
- Un CanoScan 4200F.
- Il pacchetto driver Canon **ScanGear CS 8.6.2.0a per Windows x64** (`4200fvst648620a_64….exe`, dal sito Canon). Da qui ScanGearTwo prende soltanto `CNQL3203.DLL`, con le tabelle e il firmware dello scanner, che Canon non permette di distribuire. Il pacchetto non viene eseguito.

## Compilare

Serve l'SDK di .NET (il comando `dotnet`).

```powershell
# I modelli AI troppo grandi per il repository (DDColor, 210 MB), dalla release "modelli-1"
powershell -File tools\ai\scarica-modelli.ps1

# App, ScanGearTwo Tasti e sg2 (Debug)
dotnet build src\ScanGearTwo.App\ScanGearTwo.App.csproj -p:Platform=x64
dotnet build src\ScanGearTwo.Cli\ScanGearTwo.Cli.csproj -p:Platform=x64

# Installer: dist\ScanGearTwo-Setup-<versione>.exe
powershell -File src\ScanGearTwo.Setup\build.ps1
```

Per provare l'app senza installarla, `CNQL3203.DLL` (verificata per SHA-256) va messa accanto all'eseguibile.

## Struttura

| Cartella | Contenuto |
|---|---|
| `src/ScanGearTwo.Usb` | Trasporti USB: WinUSB e `usbscan.sys` |
| `src/ScanGearTwo.Device` | Protocollo, calibrazione, piano e pellicola |
| `src/ScanGearTwo.AI` | Modelli ONNX e la loro elaborazione |
| `src/ScanGearTwo.App` | L'app (WPF) |
| `src/ScanGearTwo.Tasti` | I tasti dello scanner ad app chiusa |
| `src/ScanGearTwo.Cli` | `sg2` |
| `src/ScanGearTwo.Setup` | Installer e disinstallatore |
| `docs/` | Piano del progetto, specifica del protocollo, note di reverse engineering |
| `tools/` | Script di analisi, addestramento dei modelli, icona, sonde usate durante lo studio |

## Stato

- **Windows 10 e 11:** provato su un solo scanner.
- **Windows 7:** previsto, non ancora fatto.
- **Firma:** l'installer non è firmato, quindi con Smart App Control attivo Windows lo blocca.

## Note legali

- **Canon:** ScanGearTwo non è un prodotto Canon né è approvato da Canon. Canon, CanoScan e ScanGear sono marchi di Canon Inc.
- **Protocollo:** è stato ricostruito per l'interoperabilità, osservando il traffico USB e analizzando il driver originale. Il codice di ScanGearTwo è scritto da zero.
- **File Canon:** nel repository non c'è nessun file Canon (driver, firmware, tabelle, catture USB).
- **Licenze:** il codice è sotto licenza [MIT](LICENSE). I modelli AI di terzi hanno le loro licenze: vedi [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
