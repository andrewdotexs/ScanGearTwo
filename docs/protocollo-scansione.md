# CanoScan 4200F — protocollo di scansione (fase 1)

Specifica ricostruita dal driver Canon x64 `CNQL3203.DLL` (sha256 `4a432373…c49b`) con REA/Ghidra e verificata sulle catture USBPcap in `captures/`. Serve a scrivere la libreria `ScanGearTwo.Device` senza copiare codice Canon.

Legenda: **[O]** osservato nelle catture, **[C]** letto nel codice, **[I]** dedotto, **[?]** da verificare.

Indirizzi: base dell'immagine `0x400000`.

## 1. Trasporto

Si usano gli IOCTL di `usbscan.sys` sull'handle `\\.\usbscanN`. Funzione del driver: `FUN_00409ef0`, puntata dallo slot `0x442b80`.

| Operazione | IOCTL | Buffer di ingresso (24 byte) |
|---|---|---|
| Scrittura vendor | `0x80002010` | `{u32 req, u32 len+1, ptr dati, u32 wIndex}` |
| Lettura vendor | `0x8000200c` | `{u32 req, u32 len, ptr dati, u32 wIndex}` |

- **[C]** Nelle scritture il driver invia **un byte in più** del necessario: `len+1`, preso da un buffer `malloc` non inizializzato. Spiega i "37 byte" del comando `0x30`: i dati utili sono 36 byte, l'ultimo byte è spazzatura.
- **[O]** Sul cavo:
  - scrittura: `bmRequestType 0x40`, `wValue = req`;
  - lettura: `0xC0`.
  - Il `bRequest` vale 4 o 12 ed è scelto dal driver usbscan.

### Comandi base

| req | Dir. | Uso |
|---|---|---|
| `0xE0` | W, `wIndex`=registro | Scrive un registro ASIC (1 byte + spazzatura). |
| `0xE1` | R, `wIndex`=registro | Legge un registro ASIC (1 byte). |
| `0xD0` | W, `wIndex`=reg AFE | Scrive l'AFE Wolfson, 2 byte big-endian. |
| `0x40` | R, 8 byte | Stato. **[C]** Il byte 7 vale `0xAA` se la risposta è valida; con il byte 0 diverso da 0 e da `0x16` il motore è occupato (il driver aspetta con pause di 500 ms). |
| `0x23` | W, 8 byte | Motore avanti: byte 0 = 1 posizione assoluta, 0 spostamento relativo (§5). |
| `0x24` | W, 7 byte | Motore indietro / ritorno a casa. **[?]** Formato da confermare. **[O]** Con la pellicola: `01 00001CE8 01 00`, dopo il quale lo stato indica la posizione 7400 (`0x1CE8`). Potrebbe essere uno spostamento a una posizione assoluta. |
| `0x29` / `0x2A` | W 4(+1) / R 4 | Scrive / legge la **posizione di partenza** ("StartPos", bordo d'attacco), conservata nello scanner: `u32` LE = `Y \| X<<16` in 1/3200″. Il driver la trova all'avvio (`FindLeadingEdge`), la scrive con `0x29` e la salva nel `.cal` (§8). **[C]** `StartScan` legge `0x2A` e usa Y come offset in mezzi passi prima dell'area utile, ma solo nei modi a 1600–6400 dpi. **[O]** Piano: Y = `0x0686`–`0x06FA`, X = `0x011E`–`0x0136` secondo la sessione; pellicola: `3E 25 38 2C` (Y 9534, X 11 320) = `TA_Stagger_StartPos` del `.cal`. **[O]** All'accensione lo scanner tiene Y 349, X 2661 (`5D01650A`). Le letture con il bit `0x80` partono da partenza + Y (bersagli sotto ~280 partono da ~280), le stesse coordinate di `0x23`; la finestra in X si sposta di partenza X + X (X = 0 vale come ~1024). |
| `0x2B` / `0x2C` | W / R, `wIndex` = variabile | Scrive / legge una **variabile dello scanner** scelta da `wIndex` **[C][O]**:<br>• `wIndex` 8, W 10(+1) byte: i 5 `u16` BE della tabella del motore (§5.1);<br>• `wIndex` 0, 1 byte: **flag di sessione**. Il driver usa il bit 1 (posizione di partenza del piano già trovata) e il bit 2 (pellicola già trovata) con `SearchOnce` (§6.6); il bit 7 è sempre a 1. **[O]** Valori `0x80`…`0xA6`; il bit 4 compare durante le letture **[?]**;<br>• `wIndex` 1 (R 2 byte, W 2 byte) e 6 (R/W 1 byte): **[?]**. |
| `0x2D` | R, 1 byte | Il tasto del fronte premuto: 1 COPY, 2 SCAN, 3 PDF, 4 E-MAIL, 0 nessuno. **[O]** Resta finché non viene letto, poi torna 0; un tasto tenuto premuto dà una sola lettura (prova del 2/11/2026 con `sg2 tasti`). Risponde con il firmware attivo. Il driver STI di Canon lo interroga ogni 0,51 s insieme a `0x40` e `0xFFE2`, che premendo i tasti non cambiano. |
| `0xF0` / `0xF3` | W, 4 / 3 byte | Indirizzo in DRAM / numero di parole da 16 bit (u24 BE), seguiti da BULK OUT `0x02`. |
| `0x30` | W, 36 byte | **Avvio lettura immagine** (vedi §3). |
| `0x31` | W, 36 byte | Lettura di **una** riga di calibrazione a 8 bit, con lo stesso blocco di `0x30` (§3.1). **[O]** Serve a regolare l'AFE e a controllare la lampada (§6.3). |
| `0x70` | W, 1 byte | Fine lettura. Dopo, il driver chiama `ReturnCarriageHome`. |

## 2. Sequenza di una scansione dal piano

Catena delle chiamate TWAIN → LLD:
- `SetScanParameter` (`0x433280`) → `exSetScanParam` → `FUN_0041fb50` per il piano (`FUN_004200c0` / `FUN_004206e0` per la pellicola);
- `StartScan` (`0x4344f0`) → (calibrazione, se serve) → `exStartScan` → `FUN_00419970`;
- `ReadScan` (`0x4346d0`) → `exReadScanData` → `FUN_0041df30` → lettore in un thread (`vtable 0x404520`);
- `StopScan` → `FUN_0041ac60` → `FUN_00423070`, metodo +0x10 del lettore (vtable `0x404520`) **[C]**:
  - alza un flag globale, segnala l'evento del thread di lettura e lo aspetta fino a 60 s (poi `TerminateThread`);
  - manda `0x70` e chiama `ReturnCarriageHome`.
  - La fine normale e l'interruzione a metà seguono la stessa strada. **[O]** ScanGearTwo interrompe così, e in più scarta i dati rimasti in bulk IN: provato a metà lettura, durante il riscaldamento e durante la calibrazione (2/11/2026).

### 2.1 Parametri dall'applicazione (`SetScanParameter`, struttura di `u16`)

| Offset | Campo |
|---|---|
| `+0` | Risoluzione X (dpi). |
| `+2` | Risoluzione Y (dpi). |
| `+4`, `+6` | Origine X e Y, in **1/3200 di pollice**. |
| `+8`, `+10` | Larghezza e altezza, in 1/3200 di pollice. |
| `+0x11` (byte) | Sorgente: 0 = piano, 2 = pellicola. |
| `+0x12` (byte) | Bit: 8 = grigio 8, 16 = grigio 16, 24 = RGB 8, 48 = RGB 16. |
| `+0x1f` (byte) | Calibrazione richiesta. |

Limiti:
- **piano:**
  - larghezza ≤ `0x6A50` (27 216 = 8,5″);
  - altezza ≤ `0x9240` (37 440 = 11,7″);
  - X da 67 a 3200 dpi, Y da 67 a 6400 dpi;
  - dimensione minima `0x30`.
- **pellicola:** area dentro la finestra della guida; dpi da 400 a 3200 (Y fino a 6400).

Calcoli del driver:
- pixel per riga = `larghezza × dpiX / 3200`. Se è dispari, si aggiunge un pixel e lo si scarta in uscita;
- righe = `altezza × dpiY / 3200`.

Valori interni:
- formato: `0x20` = un canale, `0x10` = RGB, `0x30` = bianco e nero a 1 bit;
- sorgente: 0 = piano, 2 e 3 = pellicola (vedi §6).

A 67 dpi colore a 8 bit il driver forza Y = 67 (modalità anteprima).

### 2.2 Indice di modo (`DAT_00442e00`)

Sceglie una riga della tabella di esposizione `0x441060` (§4). Dipende da:
- dpi X: soglie a 67, 100, 200, 400, 800, 1600, 3200;
- colore o grigio;
- Y = 6400 oppure no;
- un flag di modello (`DAT_00442038`, 1 nel binario).

Le soglie e le righe risultanti sono in §4.

La modalità del CCD (`+0xa8`) vale 800 fino a 800 dpi, 1600 a 1600 dpi e 3200 sopra.

### 2.3 `FUN_00419970`: preparazione e invio di `0x30`

1. Solo nei modi ad alta risoluzione:
   - legge `0x2A`;
   - imposta la corrente del motore per 67 dpi;
   - fa `0x23` (motore avanti) di `offset + Y_origine` mezzi passi, con accelerazione 300 o `CropAccStep` (900 di default).
2. Imposta la corrente del motore per la risoluzione (§5) e la tabella del motore (`FUN_004106a0` → `0x2B`, `0xF0`, `0xF3` e BULK OUT di 12 800 byte). Contenuto e calcolo in §5.1.
3. Registro `0xFFEB` bit7: compressione lossless (`LosslessEnable`, di default spenta → bit a 0).
4. Registro `0xFFE1` bit3: filtro hardware (di default spento); i parametri del filtro sono in `0xFF60–0xFF77`.
5. AFE:
   - registro 8 = 0, campionamento V spento;
   - registro 3 = `CDSREF<<4 | RLCV`:
     - ≤ 800 dpi → `0<<4 | 4`;
     - 1600 dpi → `1<<4 | 8`;
     - 3200 dpi → `1<<4 | 12`.
   - **[O]** Nella cattura c'è `D0 idx 3 = 00 04` per l'anteprima.
   - **[O] Risposta misurata** (ScanGearTwo, 800 dpi, 2/11/2026):
     - guadagno `0x28–0x2A` = fattore `208 / (283 − g)`, come in §4: ×1 a `0x4B`;
     - offset `0x20–0x22`: il nero scende di circa 44 per passo a ×1. L'effetto scala con il guadagno: nero ≈ G · u(offset) − 435.
6. Avvio del lettore in un thread (§3.2), poi il comando `0x30`.

## 3. Comando `0x30`: avvio lettura

### 3.1 Blocco parametri (36 byte, little-endian)

| Off | Tipo | Campo |
|---|---|---|
| 0 | u16 | **Timer di riga**: `((a+1) · exp · 10⁶ / int) / (clk · d8 · 2 · 12,5)`, troncato, con i campi della riga scelta in §4 (record 0 per `0x30`). `clk` = `DAT_00442040/44/48` (≤ 800 / ≤ 1600 / oltre i dpi X): **[O]** valgono tutti 1. `a` può essere sostituito da `+0xb8` o, a 16 bit, da `+0xaa` (solo piano). Verifica sulle catture in §4. |
| 2 | u16 | dpi X. |
| 4 | u8 | Canali: 3 = RGB, 1 = grigio. |
| 5 | u8 | Bit:<br>• `0x40` = 8 bit;<br>• `0x41` = 10;<br>• `0x42` = 12;<br>• `0x43` = 14;<br>• `0x44` = 16;<br>• `0x47` = 1 bit. |
| 6 | u8 | Bit di shading e gamma:<br>• bit0 = offset dello shading hardware;<br>• bit1 = guadagno dello shading hardware;<br>• bit2 = LUT gamma hardware (solo ≤ 8 bit). |
| 7 | u8 | Bit di modo:<br>• `0xC3` = piano < 200 dpi;<br>• `0x43` = alta risoluzione;<br>• `0xD3` = ramo con il flag `+0x2c` **[?]** (pellicola a 400 dpi: `0xE3`);<br>• `|0x20` = "SSBackTrace";<br>• bit 4 visto a 1 nelle catture **[?]**. |
| 8 | u16 | Pixel per riga: a ≤ 8 bit la metà del numero di pixel, a 16 bit il numero intero. |
| 10 | u16 | X iniziale (1/3200″). |
| 12 | u32 | Y iniziale (1/3200″). |
| 16 | u16 | Larghezza (1/3200″). |
| 18 | u16 | 0. |
| 20 | u32 | Altezza (1/3200″). |
| 24 | u16 | Bit del motore:<br>• 8 = passo 0,5;<br>• 4 = passo 2;<br>• 2 = ritorno a casa a velocità normale;<br>• 1 = ritorno veloce. |
| 26 | u16 | Pixel per riga. |
| 28 | u32 | **Righe da leggere**, comprese quelle in più per lo sfasamento (§3.3). Formula:<br>• < 67 dpi: `h·dpi/3200+2`;<br>• 100 dpi: `h/16+…`;<br>• in generale cresce con i dpi;<br>• 3200 dpi: `h+0x66`;<br>• 6400 dpi Y: `2h+0xCC`. |
| 32 | u16 | Modalità CCD: 800, 1600 o 3200. |
| 34 | u8 | Bit della corrente del motore (`0xFFB1 & 0x30`). |
| 35 | u8 | 0. |

**[O]** Verifica sulla cattura dell'anteprima (`04-dev4.txt`, t = 157,85 s):

```
ad00 4300 | 03 40 07 f3 | 1d01 0000 | 00000000 | 576a 0000 | 40920000 | 0a00 3a02 | 11030000 | 2003 30 00 | (f8)
```

Decodifica:
- timer 173, 67 dpi, RGB 8 bit, shading e LUT attivi;
- 285 → 570 pixel;
- origine (0, 0), area 27 223 × 37 440;
- motore `0x0A`;
- 785 righe: `37440·67/3200 = 783`, più 2;
- CCD 800, corrente `0x30`.

**[O]** Lettura per lo shading a t = 149,63 s:
- 800 dpi RGB **16 bit** (`0x44`), 7025 pixel interi;
- altezza 60, 15 righe, byte 7 = `0x05`.

### 3.2 Lettura dei dati (BULK IN `0x81`)

- **[C]** Un thread legge in blocchi da 64 KB. Totale = `(righe + extra) × byte per riga grezza`, arrotondato a 512.
- **[O]** Anteprima: 1 342 464 byte = 785 × 1710 (570 px × 3 × 8 bit) = 1 342 350, arrotondato al multiplo di 512. Corrisponde esattamente alla previsione.
  - Lo scarto visto in un primo momento era un artefatto della cattura: USBPcap ha snaplen 65 535 e taglia gli ultimi 28 byte di ogni trasferimento da 64 KB.
  - La lunghezza reale si legge in `usb.data_len`.
- Dopo l'ultima riga il driver manda `0x70`, poi riporta il carrello a casa.
- Durante la lettura il buffer circolare ha 52 slot.

### 3.3 Formato della riga grezza

- **Colore, riga per piani:** `[piano0 | piano1 | piano2]`, ognuno di `pixel × byte per campione`. Piano 0 = R, 1 = G, 2 = B.
  - L'interlacciamento RGB lo fa il driver.
  - **[C]** Con `ReadScan` il canale c va nel componente c.
- **Campioni:**
  - 8 bit: 1 byte;
  - più di 8 bit: `u16` little-endian **allineato a sinistra**: 10 bit = valore >> 6, 12 bit >> 4, 14 bit >> 2.
- **Sfasamento tra i colori:** le tre linee del CCD sono distanti `d` righe di scansione.
  - Il pixel della riga n si compone così:
    - B dalla riga grezza n;
    - G dalla n + d;
    - R dalla n + 2d.
  - Se `DAT_00442e28` ≠ 0 l'ordine si inverte.
  - `d` = 48 righe a 3200 dpi (0,015″), scalato con la risoluzione:

| dpi Y | d (righe) | Righe extra lette |
|---|---|---|
| ≤ 67 | 1 | 2 |
| 100 | 3 | 6 |
| 200 | 3 | 6 |
| 400 | 6 | 12 |
| 800 | 12 | 24 |
| 1600 | 24 | 48 |
| 3200 | 48 | 6 + 96 |
| 6400 | 96 | 12 + 192 |

- **Sfasamento pari/dispari (CCD a 6 linee = 3 colori × 2 file sfalsate):** vale a 3200 dpi e oltre.
  - I pixel **dispari** di ogni piano vengono dalla riga corrente.
  - I pixel **pari** vengono dalla riga + 6, oppure + 12 a 6400 dpi Y.
  - **[O]** Pari e dispari vanno contati sulla colonna assoluta del piano (posizione di partenza X + X + x): con la partenza X = 2661 i pixel ritardati sono quelli dispari della lettura (ScanGearTwo, `captures/sg2-3200-half`). Le due file hanno anche neri diversi (circa 850 contro 1300).
  - Funzioni: `FUN_00421e10` e `FUN_004254d0`.
  - Fino a 1600 dpi lo sfasamento è già compensato dal sensore in binning (`FUN_00421bd0` / `FUN_004253a0`).
- **Grigio:** un solo piano; a 3200 dpi lo stesso sfasamento pari/dispari.
- **Pixel dispari in fondo:** l'ultimo pixel è copiato dal penultimo.
- **[O] Verifica sull'anteprima di `07-fullcal.pcap`** (t = 582 s, 67 dpi RGB 8 bit), ricomposta con `tools/recompose_pcap.py` in `captures/07-preview-ricomposta.png`:
  - righe per piani confermate: correlazione fra piano 0 e piano 1 della stessa riga 0,97;
  - sfasamento confermato:
    - il G meglio allineato al B è quello 1 riga dopo (correlazione dei gradienti verticali 0,98);
    - l'R è quello 2 righe dopo (0,97);
    - con d = 1 a 67 dpi;
  - con R, G e B composti come sopra esce una pagina di rivista nitida e con i colori giusti;
  - la parte destra è bianca: è il difetto dello shading presente quando è stata fatta la cattura, prima del proxy.
- **[O] Verifica ad alta risoluzione e a 16 bit** (cattura `12-scan3200-48bit.pcap`, snaplen 262 144, nessun byte perso):
  - **3200 dpi RGB 8 bit, piano** (t = 788 s, 2518 × 2518 px, 2 × 2 cm di una banconota):
    - i dati sono 19 791 872 byte = 2620 righe × 7554, arrotondati a 512, come previsto;
    - righe = 2518 + `0x66`;
    - il G combacia con il B a +48 righe (correlazione 0,97), l'R a +96;
    - pixel pari contro la media dei dispari vicini: errore minimo a **+6 righe** (3,6, contro 10,5 senza sfasamento);
    - immagine ricomposta nitida, senza seghettature né frange di colore: `captures/12-3200-stag6.png`.
  - **400 dpi RGB 16 bit, pellicola negativa** (t = 246 s, striscia di 4 fotogrammi, 454 × 2689 righe):
    - 7 325 184 byte = 2689 × 2724, arrotondati a 512;
    - G a +6 righe (0,95), R a +12 (0,86);
    - nessuno sfasamento pari/dispari (0,996 a 0);
    - campioni `u16` little-endian: il byte alto dà già l'immagine giusta, quindi i dati sono allineati a sinistra;
    - `captures/12-400-16bit.png` mostra il negativo con la maschera arancione;
    - la cattura 13 mostra che questa lettura a 400 dpi è l'**anteprima** della pellicola, non la scansione finale.
  - **1600 dpi RGB 16 bit, pellicola** (cattura `13-diapositive.pcap`, 4 fotogrammi, `captures/13-f1…f4.png`):
    - fotogramma 1: 21 986 816 byte = 2296 righe × 9576, arrotondati a 512;
    - righe = 2248 + 48;
    - G a +24 righe, R a +48;
    - nessuno sfasamento pari/dispari;
    - gli altri tre fotogrammi sono uguali, con 1664 px.
  - **3200 × 6400 dpi RGB 8 bit, piano** (cattura `15-scan6400.pcap`, t = 198–335 s, banconota da 10 €, ScanGear a 6400 dpi):
    - blocco `0x30`: `a003 800c 03 40 07 63 eb04 0000 00000000 d609 0000 861d0000 0600 d609 d83b0000 800c 20 00` → timer 928 (riga 16, come a 3200), 3200 dpi X, 2518 px, X = Y = 0, area 2518 × 7558, motore 6, **15 320 righe** = 2 × 7558 + `0xCC`, CCD 3200;
    - 115 727 360 byte = 15 320 righe × 7554, arrotondati a 512, nessun byte perso;
    - **G a +96 righe** (0,84), **R a +192** (0,43, il massimo netto);
    - **pari/dispari a +12 righe** (0,85);
    - immagine ricomposta nitida e con i colori giusti: `captures/15-6400-stag12.png`, 2518 × 15 116, che a schermo appare allungata il doppio in verticale perché i pixel non sono quadrati;
    - prima della lettura: `0x2A` = `0692 013e`, poi `0x23` assoluto a `0x692` con accelerazione 300 (§2.3);
    - shading caricato con 15 360 byte = (2518 − 1) × 3 × 2, arrotondati a 512. `0xFF4C–4E` = `08` / `08` / `18`, e anche `0xFF50–58` scritti, come previsto a 3200/6400 dpi;
    - nessuna lettura di nero o bianco in questa cattura, solo i 67 s di riscaldamento (`0x31` da t = 129,9 a 197,3 s). **[I]** Lo shading viene dalla calibrazione dell'anteprima fatta prima di avviare la cattura, oppure dalla cache `.shd`.
  - Byte 7 di `0x30`:
    - 3200 dpi piano = `0x63`, anche a 6400 dpi Y;
    - pellicola a 400 dpi = `0xE3`, non `0xD3`: il ramo `0xD3` dipende da un altro flag (`+0x2c`), da capire;
    - **[O]** con il bit `0x80` lo scanner porta da solo il carrello alla posizione di partenza + Y, ma non prima di un minimo che dipende dai dpi (la rincorsa del motore): circa 1784 a 67 dpi, 608 a 200, 288 a 400, 280 a 800. A 67 dpi la striscia bianca (fino a ~1312) non è quindi raggiungibile: Canon legge il bianco dell'anteprima a 800 dpi in X con il timer dei 67 dpi;
    - **[O]** senza il bit `0x80`, dopo uno spostamento con `0x23`, a 67 dpi il motore si blocca mentre il contatore della posizione continua: il ritorno a casa spinge poi il carrello oltre la casa. Canon usa questa sequenza solo a 1600 e 3200 dpi.
  - Byte 24 (motore) a 3200 dpi = 6: passo ×2 più ritorno normale. `MotorSpeedMode3200dpi` (default 2) sostituisce il passo della tabella.

### 3.4 Correzioni del driver dopo la lettura

- **Gamma, ≤ 8 bit:** tabella in DRAM.
  - Viene da `C3203.plg` (piano) o `C3203TA.plg` (pellicola), formato descritto sotto.
  - Il driver campiona la LUT a 16 bit → 8192 valori a 8 bit ("13 → 8") per canale.
  - `0xFFE4 = (x & 0x0F) | 0x40`.
  - Scrive con `DownloadToDramByBulkOut` a questi indirizzi DRAM (8192 byte ciascuno):

| Canale | Indirizzi DRAM |
|---|---|
| R | `0x15000`, `0x95000` |
| G | `0x16000`, `0x96000` |
| B | `0x17000`, `0x97000` |

  - In grigio carica tutte e tre.
- **Gamma, 16 bit:** la LUT si applica in software, `u16 → u16`, una tabella per canale.
- **Formato `.plg`:** intestazione di 9 byte, poi 3 × 65 536 `u16` (R, G, B). Le sezioni `[LUT]` dell'ini scelgono il file per sorgente e risoluzione (`FLB_800_LUT`, `PTA_3200_LUT`…).
- **Fine scansione** (`FUN_0041ac60`):
  - spegne la compressione (`0xFFEB` bit7 = 0);
  - con `InverterEnable` porta `0xFFB0` / `0xFFB1` / `0xFFBF` allo stato "lampada accesa" (bit 3 di `0xFFB1`).

### 3.5 Tabella di shading in DRAM (`FUN_00429bf0`, "WritePixelGainData")

Serve allo shading hardware abilitato dai bit 0–1 del byte 6 di `0x30`. **[C]** dal codice, **[O]** verificato decodificando le tabelle delle catture 13 e 14 con `tools/decode_shading.py`.

**Caricamento:**
1. registri di testa (sotto);
2. `0xF0` `00 00 08 00` + `0xF3` (numero di parole) + BULK OUT `0x02`.

Prima della lettura del nero il driver azzera la tabella (stesso indirizzo, tutti zeri) e azzera i registri `0xFF40–0xFF58`.

**Contenuto:** codifica **DPCM**. Per ogni pixel dopo il primo c'è la differenza dal pixel precedente, per guadagno e offset:
- `(pixel − 1) × 3` parole `u16` little-endian, interlacciate **R, G, B** per pixel;
- dimensione arrotondata a 512 byte. **[O]** 1596 px → 9570 → 9728 byte.
- Ogni parola contiene la differenza di **guadagno** nei bit bassi e quella di **offset** nei bit alti, entrambe con segno (complemento a 2). La divisione dipende da `BitAllocation` (ini `[Property]`), scritto in `0xFF4F`:

| `0xFF4F` | Uso (default) | Guadagno | Offset |
|---|---|---|---|
| 1 | Negativi (`NTA_BitAllocation`) | bit 0–9 | bit 10–15 |
| 2 | Piano e positivi (`FB_` / `PTA_BitAllocation`) | bit 0–11 | bit 12–15 |
| 0 | — | 8 bit | 8 bit |

- **Scala:** prima di essere scritte, le differenze sono spostate a destra di `shift` bit, con l'errore riportato sul pixel seguente. In decodifica: `valore[i] = valore[i−1] + (diff << shift)`. Lo `shift` è scelto per canale perché la differenza massima stia nei bit disponibili (al massimo `MaxGainAmpBit` / `MaxOffsetAmpBit`, default 8).

**Registri:**

| Registro | Contenuto |
|---|---|
| `0xFF40/41`, `0xFF42/43`, `0xFF44/45` | Guadagno del **primo pixel** R, G, B (u16 LE). **[O]** `0xB781`, `0xB6C1`, `0xB5C1`. |
| `0xFF46–0xFF4B` | Offset del primo pixel R, G, B (u16 LE). **[O]** 0. |
| `0xFF4C`, `0xFF4D`, `0xFF4E` | `shift_guadagno << 4 \| shift_offset`, per R, G, B. **[O]** Negativo `0x38` / `0x28` / `0x38`, positivo `0x18` / `0x08` / `0x18`. |
| `0xFF4F` | BitAllocation (sopra). |
| `0xFF50–0xFF58` | Solo a 3200 e 6400 dpi **[?]**. Altrimenti 0. |

**[O] Verifica.** Lo stesso fotogramma ha due tabelle con codifiche diverse:
- negativo: 10 + 6 bit, shift 3 / 2 / 3;
- positivo: 12 + 4 bit, shift 1 / 0 / 1.

Decodificate, danno **la stessa curva di guadagno** a meno di qualche unità: R da 45 353 a 59 863, con un andamento liscio a cupola lungo la riga.
- Le differenze di offset sono tutte 0: la correzione per pixel del nero non viene usata in hardware, il livello del nero lo regolano gli offset dell'AFE.
- **[?]** La scala del guadagno (probabilmente obiettivo / bianco, con `FB_TargetShadingWhite`) è ancora da ricavare.

**ScanGearTwo non usa lo shading hardware.** Imposta il byte 6 a 0 e corregge in software sui dati a 16 bit (decisione 4 in `ScanGearTwo-piano.md`). Questa sezione serve per leggere le catture e come ripiego.

**[O]** Nelle sue letture di nero e bianco il driver Canon lascia il byte 6 = 3, ma prima azzera la tabella e mette `0xFFFF` come guadagno del primo pixel. **[I]** `0xFFFF` corrisponde a guadagno ≈ 1, quindi i valori osservati (circa 45 000–60 000) sarebbero attenuazioni: bianco portato all'obiettivo.

## 4. Tabella di esposizione e motore (`0x441060`)

- 39 righe (0–38) da 104 byte: 3 record da 32 byte più 8 byte di coda. Dopo la riga 38 la memoria contiene altro.
- **Record 0** = scansione (blocco `0x30`). **Record 1** = letture `0x31` per l'AFE **[I]**, confermato da tre timer (sotto). **Record 2** = letture di nero e bianco per lo shading **[C]** (`FUN_00428690` / `FUN_00429030` passano `0x4410a0 + riga·0x68`). Il record 2 è quasi sempre uguale al record 1.
- Coda: `u16` a `+0x60`, copiato in `+0xaa` quando si legge a 16 bit (`+0x19 = 0x10`) e usato al posto di `a`.
- `+0xb8` (quando `+0xb4 ≠ 0`, dal parametro `+0x14` di `SetScanParameter`) = `a` del record 0, oppure 1 se la modalità CCD è < 67; a 16 bit almeno il valore della coda.

Formato del record:

| Off | Tipo | Campo |
|---|---|---|
| 0 | double | `exp`, esposizione **[I]** in ms. |
| 8 | u16 | `a`. |
| 10 | u16 | `int`. |
| 16 | double | Passo del motore (0,5 / 1 / 2). |
| 24 | u16 | `d8`. |
| 26 | u16 | dpi. |
| 28 | u16 | Modalità CCD. |

**[O]** Tabella completa (record 0 · record 1; `exp` è il valore scritto nel binario, sostituito all'avvio, vedi sotto):

| Righe | exp | a · a₁ | int · int₁ | Passo | d8 | dpi / CCD |
|---|---|---|---|---|---|---|
| 0–1, 9 | 3,0 | 0 · 0 | 24 · 48 | 0,5 | 27 | 67 / 800 |
| 2, 10 | 2,5 | 0 · 1 | 32 · 32 | 1 | 27 | 200 / 800 |
| 3–5, 11–13 | 2,5 | 0 · 1 | 16 · 16 | 1 | 27 | 200 / 400 / 800, CCD 800 |
| 6, 14 | 5,0 | 0 · 1 | 16 · 16 | 2 | 24 | 1600 / 1600 |
| 7, 15 | 8,8 | 0 · 1 | 16 · 16 | 1 | 24 | 3200 / 3200 |
| 8, 16 | 8,8 | 0 · 1 | 16 · 16 | 1 | 24 | 6400 / 3200 |
| 17–18, 26 | 3,0 | 0 · 7 | 24 · 16 | 0,5 | 27 | 67 / 800 |
| 19–22, 27–30 | 2,5 | 1 / 2 / 4 / 9 · 7 | 32 / 48 / 40 / 40 · 16 | 1 | 27 | 200 / 200 / 400 / 800, CCD 800 |
| 23, 31 | 5,0 | 9 · 15 | 40 · 16 | 1 | 24 | 1600 / 1600 |
| 24–25, 32–33 | 8,8 | 9 · 15 | 40 · 16 | 1 | 24 | 3200 e 6400 / 3200 |
| **34–35** (pellicola) | 10,0 | 0 · 0 | 16 · 16 | 1 | 27 | 400 e 800 / 800 |
| **36** (pellicola) | 10,0 | 0 · 0 | 16 · 16 | 1 | 24 | 1600 / 1600 |
| **37–38** (pellicola) | 10,0 | 0 · 0 | 16 · 16 | 1 | 24 | 3200 e 6400 / 3200 |

Nelle righe 19–25 e 27–33 la coda vale 1 / 2 / 4 / 9, come `a`.

**Scelta della riga** (`FUN_0041fb50`, in `SetScanParameter`):
- con il flag `+0x2c` (anteprima): riga 0;
- piano, con `DAT_00442038 = 1` (il valore nel binario): righe 9–16 secondo i dpi X (< 68, ≤ 100, ≤ 200, ≤ 400, ≤ 800, ≤ 1600, oltre; 16 se Y = 6400). Se il byte `+0x18` vale 3 **[?]**, le stesse soglie danno le righe 1–8;
- le righe 17–33 servono solo con `DAT_00442038 = 0`, quindi non vengono usate;
- pellicola: righe 34–38 (`0x22–0x26`).

**Esposizioni dal file ini.** Il piano le legge all'avvio (`FUN_0040af20`) e aggiunge 0,01 a ogni valore. La pellicola le rilegge a ogni `SetScanParameter` (`FUN_004200c0` positivo, `FUN_004206e0` negativo), **senza** aggiungere 0,01:

| Chiave | Default | Righe |
|---|---|---|
| `[FlatBed] FB_ExposureTime_67` | 2,8 | 0–1, 9, 17–18, 26 (tutti e 3 i record) |
| `FB_ExposureTime_800` | 2,5 | 2–5, 10–13, 19–22, 27–30 |
| `FB_ExposureTime_1600` | 5,0 | 6, 14, 23, 31 |
| `FB_ExposureTime_3200` | 8,9 | 7–8, 15–16, 24–25, 32–33 |
| `[TA_Positive] PTA_ExposureTime_400` | 5,0 (×2 se `[FAU] FAU_SupportDoubleRateMode = 0`) | 34 |
| `PTA_ExposureTime_800` | 5,0 (×2 come sopra) | 35 |
| `PTA_ExposureTime_1600` | 10,0 | 36 |
| `PTA_ExposureTime_3200` | 10,0 | 37–38 |
| `[TA_Negative] NTA_ExposureTime_400/800/1600/3200` | 5,0 / 5,0 / 10,0 / 10,0 (stesse regole) | 34–38 |

I valori del file ini valgono per tutti e 3 i record della riga. Le righe 34–38 sono scelte dai dpi Y: 34 fino a 400, 35 fino a 800, 36 fino a 1600, 37 a 3200, 38 a 3200 × 6400.

**Trasferimento del guadagno sull'esposizione [C][O]** (`FUN_00417a10`, calibrazione completa della pellicola, solo con il modo 3 = negativo, ma **[O]** visto anche nell'anteprima del positivo). Dopo aver trovato i guadagni AFE `g_c` (registri `0x28–0x2A`):
- fattore lineare di ogni canale: `G_c = 208 / (283 − g_c)`;
- `f = min(G_R, G_G, G_B)`, al massimo **2,0**;
- tutte le esposizioni della pellicola × `f`;
- nuovi guadagni: `g_c = 283 − trunc(208 · f / G_c)`, cioè il guadagno analogico scende dello stesso fattore.

Il canale più debole torna così al guadagno minimo e la differenza passa al tempo di esposizione, che fa meno rumore. È questo il «raddoppio» del negativo: la maschera arancione chiede guadagni alti, quindi `f` arriva quasi sempre al limite di 2. **[O]** Verifica sull'anteprima (catture 12, 13 e 14): guadagni `0xDF` / `0xAF` / `0xC4` → `f` = 208 / 108 = 1,926 → nuovi guadagni `0xA8` / `0x4B` / `0x74` ✓; esposizione 5,0 × 1,926 = 9,63 ms → timer 891 ✓.

**Esposizione delle scansioni finali** (`FUN_004193a0` = `SetAGData`, chiamata da ScanGear con i valori della calibrazione dell'anteprima): esposizioni × `u16[2] / u16[0]` (relativo al fattore già applicato) e guadagni `g_c = 283 − 208 / (u16[8+c] / 4096)`. **[I]** I timer osservati corrispondono a fattori 1,001 (positivo, 10,01 ms) e 2,002 (negativo, 20,02 ms).

**[O] Pose diverse con lo stesso AFE** (2/11/2026, ScanGearTwo, multi-esposizione): due letture della guida a 400 dpi, la seconda con posa × 2 e × 4 e gli stessi guadagni, combaciano riga per riga e colonna per colonna (spostamento 0). Il livello cresce di 2,03 e 4,12 volte, non esattamente 2 e 4 (lo 0,01 ms aggiunto e l'arrotondamento del timer). Il nero sale un poco con la posa: nel rosso +45 con × 2 (962 → 1007), +86 con × 4 (1032 → 1118). Il motore regge la posa di 20 ms a 400 dpi (62 s per la guida) e di 40 ms a 1600.

**[O]** Verifica del timer di §3.1 (`clk` = 1, quindi divisore `d8 · 25`):

| Timer osservato | Contesto | Calcolo | Risultato |
|---|---|---|---|
| 173 | anteprima 67 dpi | riga 9, rec. 0: 2,81·10⁶ / 24 / 675 | 173,5 ✓ |
| 86 | `0x31` a 67 dpi | rec. 1: int 48 | 86,7 ✓ |
| 928 | piano 3200 dpi | riga 15: 8,91·10⁶ / 16 / 600 | 928,1 ✓ |
| 1856 | calibrazione 3200 | rec. 1: a₁ = 1 → ×2 | 1856,3 ✓ |
| 1043 | `0x31` a 1600 | riga 14, rec. 1: 2 · 5,01·10⁶ / 16 / 600 | 1043,8 ✓ |
| 1042 | positivo 1600 | riga 36: 10,0 × 1,001 (`SetAGData`) / 16 / 600 | 1042,7 ✓ |
| 2085 | negativo 1600 | riga 36: 10,0 × 2,002 (`SetAGData`) | 2085,4 ✓ |
| 1041 | pellicola, calibrazione a CCD 3200 | riga 37: 10,0 (senza 0,01) | 1041,7 ✓ |
| 891 | anteprima pellicola 400 dpi (positivo e negativo) | riga 34: 5,0 × 1,926 (trasferimento del guadagno) / 16 / 675 | 891,6 ✓ |
| 462 | ricerca della guida della pellicola, grigio 800 dpi | riga 35, rec. 2 (`DAT_00441ed8`): 5,0, prima del trasferimento | 462,9 ✓ |
| 277 | ricerca del bordo sul piano, grigio 800 dpi | esposizione fissa 3,0 di `FUN_00408bb0` (§6.6) | 277,8 ✓ |

La formula vale per tutte le letture osservate.

**Significato fisico [I]:** `T · int · d8 · 25 ns = (a+1) · exp`, con un clock di base di 40 MHz. Con `a = 0` una riga dura `exp` ms; `int` e `d8` sono solo la scala del registro. **[O]** Torna con le durate: positivo 2296 righe × 10 ms = 23 s (cattura 14: 113,0–136,1 s); negativo × 20 ms = 46 s (§6.4).

## 5. Motore

- **Corrente** (`FUN_00414ec0`):
  - `0xFFB0 |= 0x30`;
  - `0xFFB1` bit 4 e 5 = corrente.
  - Valori di default per risoluzione da ini: 67 dpi = 3, 100–800 = 2, ≥ 1600 = 1 o 2; pellicola = 2; ritorno a casa = 3.
  - **Attenzione:** i bit 2 e 3 di `0xFFB1` sono la lampada (vedi la correzione con il proxy).
- **`0x23` motore avanti, 8 byte:**

| Byte | Campo |
|---|---|
| 0 | Direzione o flag. |
| 1–4 | Mezzi passi, **u32 big-endian**. |
| 5 | Velocità: 0 = ×0,5, 1 = ×1, 2 = ×2. |
| 6–7 | Passi di accelerazione, u16 big-endian. |

  - Poi si interroga `0x40` finché il byte 0 torna a 0.
  - **[O] Byte 0** (catture 12 e 14):
    - **1 = posizione assoluta.** Da casa, `01 00001D4C` porta lo stato a `0x1D4C`; ripetuto dalla stessa posizione non muove nulla; `01 00002A96` da 7500 si ferma a `0x2A96`;
    - **0 = spostamento relativo in avanti.** `00 00000064` da `0x1CE8` arriva a `0x1D4C`.
  - Un mezzo passo vale **1/3200″**, come le coordinate di `0x30`: il passo fra i fotogrammi è 4760 mezzi passi contro 4768 unità di Y.
- **`0x24` motore indietro, 6 byte (+1 di spazzatura):** `01`, destinazione assoluta u32 BE, velocità, 0. **[O]** `01 00001CE8 01 00` da `0x1D4C` va indietro fino a `0x1CE8`, con lo stato `0x23` durante il moto.
- **Stato `0x40` durante il moto [O]:**
  - byte 4–5 = posizione in mezzi passi (u16 BE);
  - byte 1 = `0xFF` dopo il primo movimento [?].
  - Byte 0:

| Byte 0 | Significato |
|---|---|
| `0x20` / `0x21` | Avvio / accelerazione in avanti. |
| `0x22` | Rallentamento in avanti. |
| `0x23` | All'indietro (`0x24`). |
| `0x06` | Durante la lettura. |
| `0x1A` / `0x1B` | Ritorno a casa. |
| `0x1F` | Arresto. |
| `0x00` | Fermo. |

- **Ritorno a casa:** non serve un comando. Se nel blocco `0x30` il byte 24 ha il bit 2, dopo `0x70` il carrello torna da solo a 0. **[O]** Da `0x3C93` a 0 in circa 2 s.
- **Velocità per risoluzione:** `MotorSpeedMode*dpi` in `FUN_0040b5f0` (0 → 0,5; 1 → 1; 2 → 2). Le tabelle di accelerazione sono a `0x440360` / `0x440960` (piano) e a `0x43a360` / `0x43a960` (variante).

### 5.1 Tabella del motore (`FUN_004106a0` = "DownloadMotorCurve")

Prima di ogni movimento o lettura il driver manda:
1. `0x2B` (`wIndex` = 8): 10 byte = 5 `u16` big-endian, più 1 di spazzatura;
2. `0xF0`: 4 byte, indirizzo **[I]** `80 64 00 00`;
3. `0xF3`: 3 byte, numero di parole da 16 bit in big-endian (`00 19 00` = 6400 parole);
4. BULK OUT `0x02` di **12 800 byte** (`0x3200`).

Lo stesso schema `0xF0` / `0xF3` + BULK OUT serve anche per lo shading (`00 00 08 00`) e le LUT. Talvolta segue un secondo trasferimento di 3072 byte allo stesso indirizzo, che riscrive solo la curva A.

**Struttura del buffer [C][O].** Ogni curva ha 1536 voci `u16`, divise in due piani: il byte alto a `base`, il byte basso a `base + 0x600`.

| Offset | Contenuto |
|---|---|
| `0x0000` / `0x0600` | **Curva A**: accelerazione dei movimenti veloci. È una tabella statica della DLL, una voce (periodo) per impulso del motore, scelta da `FUN_0040ae00` secondo il modo del motore e il double rate (≤ 800 dpi con `FAU_SupportDoubleRateMode` = 1, il default). Indirizzi (byte alti / bassi): passo 0,5 → `0x43F760`/`0x43FD60` (DR) o `0x43EB60`/`0x43F160`; passo 1 → `0x43A360`/`0x43A960` o `0x43AF60`/`0x43B560`; passo 2 → `0x43D360`/`0x43DF60` o `0x43BB60`/`0x43C760`, lunghe 3072 voci, di cui il buffer prende una ogni due. |
| `0x0C00` / `0x1200` | **Curva B**: rallentamento dopo la lettura, oppure avvio a velocità di lettura prima di un movimento. Lunghezza − 1 nel 2° valore di `0x2B`. |
| `0x1800` / `0x1E00` | **Curva C**: da fermo alla velocità di lettura, in voci del ciclo di riga. |
| `0x2400` / `0x2A00` | **Curva D**: uguale alla C. |
| `0x3000–0x303A` | 59 byte del generatore di temporizzazione, copiati da una tabella statica della DLL: `0x43A298` (double rate, ≤ 800 dpi), `0x43A2D8` (normale, fino a 1600), `0x43A318` (oltre 1600). Il resto fino a `0x30FF` è zero. |
| `0x3100` | "TgControl": impulsi del generatore di temporizzazione nel ciclo di riga (`a + 1` per riga). |
| `0x3140` | `0xF0` dove `0x3100` vale 1, altrimenti `0x80`. |
| `0x3180` | "MotorRotate": 1 dove il motore avanza dentro il ciclo. **[O]** Ogni 2 voci a 400 dpi, ogni 4 a 1600, ogni 8 nella lettura `0x31`. |
| `0x31C0` | `int` − 1 (`0x0F` = 16 voci, `0x17` = 24), poi gli indici 0, 1, 2, … |

I valori delle curve sono periodi nelle stesse unità del timer di riga.

**Calcolo [C][O]** (`FUN_004106a0`). Lo abbiamo riscritto in `tools/motor_curve.py`, che dà le stesse tabelle **byte per byte** su 8 catture: anteprima a 67 dpi, `0x31` a 1600, pellicola a 400 / 800 / 3200, negativo a 1600 (lettura e movimento), piano a 3200 × 6400. Ingressi: dpi Y, modo del motore (passo 0,5 / 1 / 2) e il record di §4 (`exp`, `a`, `int`, `d8`).
1. **Velocità di lettura.** Timer `T` come in §3.1. Impulsi per riga `p = ceil(passo · 3200 / ydpi)`; periodo per impulso durante la lettura `scan = T · int / p`.
2. **Passo di corsa** (1° valore di `0x2B`): il primo indice di A (dal 2 in su) con periodo ≤ obiettivo, arrotondato in su finché (n + 1) è multiplo di `int`. L'obiettivo è `scan` per una lettura, `min(scan, 3·10⁸ / (passo · 3200) / (d8 · 25))` per un movimento. Se nessuna voce basta: `Run<dpi>AccStep` dell'ini (default `0x2FF`).
3. **Curva B.**
   - Lettura: `0x90` voci (`0x30` a 67 dpi) a `scan`, poi una rampa lineare fino al periodo di A al passo di corsa, scritta al contrario. Lunghezza `0xA0` (`0x60` a 67 dpi), arrotondata come sopra.
   - Movimento: lunghezza `0x600`. Prima `scan` (almeno `0x30` voci), poi la curva A dalla prima voce ≤ `scan`.
4. **Ciclo di riga** (`int` voci):
   - TgControl / `0x3140`: `a + 1` impulsi distribuiti con un accumulatore;
   - MotorRotate: accumulatore con incremento `3200 / int` e periodo `ydpi / passo`. A 67 dpi l'incremento è arrotondato a un intero (+1 col passo 0,5, +0,5 col passo 1);
   - `ips` = `int` / numero di 1 di MotorRotate (voci del ciclo per impulso).
5. **Curve C e D:** `A[i] / ips` finché `A[i] > scan`, poi `scan / ips`. Eccezione a 1600 dpi con `ips` > 1: rampa lineare da `10⁹ / (300 · passo) / (d8 · 25) / ips` (`SS_1600_MinPPS` = 300) lunga (passi di ritorno − 200) voci, poi costante.
6. **Passi di ritorno** (3° e 4° valore di `0x2B`): `k + 0x90` (`k + int` a 67 dpi), dove `k` è il primo indice di A ≤ `scan`. Minimo 600 a 67 e 1600 dpi, `0x90` a 3200, `0x60` a 6400. Il risultato è arrotondato come sopra e limitato a `0x600 // int · int − 1`.
7. **5° valore:** sempre `0x5FF` (`BackHomeAccStep`).

**`0x2B` = [passo di corsa, lunghezza − 1 di B, ritorno, ritorno, ritorno a casa] [O]:**
- `000F 009F 025F 025F 05FF` prima di una lettura;
- `052F 05FF 025F 025F 05FF` prima di un movimento veloce (`0x23`); `02FF 05FF 025F 025F 05FF` prima del movimento al fotogramma del negativo a 1600 dpi;
- `02B7 005F 02CF 02CF 05FF` per l'anteprima a 67 dpi.

**Per ScanGearTwo:** le tabelle si generano con lo stesso algoritmo. La curva A e il blocco `0x3000` si leggono a runtime dalla DLL Canon del pacchetto ufficiale: sono dati di configurazione, che non distribuiamo.

## 6. Pellicola

### 6.1 Positivo e negativo

- `SetTPUMode` (`0x4330e0`), byte 3 del parametro:
  - 0 = piano: `exOpenLamp(0, 1600, …)`;
  - 1 = pellicola, con il byte 8 che sceglie il tipo (come `TWFM_POSITIVE` = 0 / `TWFM_NEGATIVE` = 1 di TWAIN):
    - 0 o 4 → **positivo (diapositive)**: lampada modo 2, sorgente interna 2, parametri da `FUN_004200c0`, LUT `PTA_*` (`C3203TA.plg`);
    - 1 o 5 → **negativo**: lampada modo 3, sorgente interna 3, parametri da `FUN_004206e0` ("SetScanParamTAN"), nessuna LUT.
- Stato della lampada nel byte `+0xdc`, mandato con `SendVendorCmdNoTest`: `0x10` piano, `0x40` positivo, `0x80` negativo.
- **[C] Esposizione dei negativi** da ini `[TA_Negative]`: `NTA_ExposureTime_400/800/1600/3200`, default 5,0 / 5,0 / 10,0 / 10,0. Raddoppiata se `FAU_SupportDoubleRateMode` = 0 (default 1).
- **[C] Modalità CCD:** fino a 800 dpi → 800 (double rate), 1600 → 1600, 3200 → 3200. Indici di modo della tabella §4: `0x22–0x26`.
- **[C] Posizioni** da ini `[KPaper]`: `TA_VisualHomePosY`, `TA_WhiteStartPosY`, `TA_ScanInAccPosY`, tutte 7500 (`0x1D4C`) mezzi passi di default.

### 6.2 Lampade e GPIO (`0xFFB0` direzione, `0xFFB1` uscita)

**[O]** `0xFFB0` vale sempre `0xBE`: i bit 0 e 6 di `0xFFB1` sono **ingressi**, gli altri uscite.

| Bit di `0xFFB1` | Uso |
|---|---|
| 7 | **Lampada pellicola** (uscita). `FUN_0040ed80` la accende, `FUN_004105a0` (piano) la spegne. |
| 6 | **[O] Ingresso: la lampada pellicola è accesa.** Segue il bit 7 con circa 1 s di ritardo, senza scritture del driver (es. `0x61` scritto → `0x21` letto 1,3 s dopo; `0xA1` scritto → `0xE1` letto). **[O]** ScanGearTwo (2/11/2026): già a 1 subito dopo l'accensione, prima che la lampada facesse luce. Come conferma non basta. |
| 4–5 | Corrente del motore (§5). |
| 1–3 | Lampada del piano (sotto). |
| 0 | Ingresso, sempre 1 nelle catture **[?]**. |

**[C] Lampada del piano** (`FUN_0040ee80`, con `[LampInverter] InverterEnable` = 1). Lo stato è in `DAT_00440fa4`; il codice non coincide con i bit:

| Stato | `0xFFB1` bit 3 / 2 / 1 | `0xFFBF` bit 2 | Quando |
|---|---|---|---|
| 8 | 1 / 0 / 0 | 1 | `Warmup<dpi>` = 0 |
| 10 | 1 / 1 / 0 | 0 | `Warmup<dpi>` = 1 (default a 800 e 1600 dpi; a 3200 il default è 0) |
| `0x8C` | 0 / 0 / 1 | 0 | quando il bit 7 dello stato è già a 1 |

Dopo ogni cambio aspetta `[LampInverter] SwitchDelayTime` ms (default 0). **[O]** Nella sessione dal piano si vedono `0x2D` (stato 10) e `0x29` (stato 8).

**[C] Accensione della pellicola** (`exOpenLamp` → `FUN_0041dc40`): `FUN_0040e8c0` spegne i bit 1–3 di `0xFFB1` e il bit 2 di `0xFFBF`, poi `FUN_0040ed80` accende il bit 7. **[O]** `0x3D → 0x39 → 0x31 → 0xB1`.

**[C] Riscaldamento** (`FUN_0041e5b0`, ini `[WarmUp]`):
- obiettivi `TA_WarmUpCCDTarget` = `0x7D`, `TA_S14LLTarget` = `0x23`, `TA_S18LLTarget` = `0x2D`;
- `TA_LampOnErrorThreshold` = 10;
- tempi in secondi: `FirstWarmTime` 3, `SecondWarmTime` 5, `FinalWarmTime` 60, `LowTempWarmTime` 110;
- errore `0x14` = lampada guasta, cioè uscita del CCD troppo bassa.

### 6.3 Sequenza osservata: anteprima (negativo, 400 dpi RGB 16 bit)

**[O]** Cattura `12-scan3200-48bit.pcap`, t = 236–246 s. Valori di `0x40` byte 4–5 = **posizione del carrello in mezzi passi** (u16 big-endian).

1. **236,02 — lampade:** piano spento, pellicola accesa (`0xB1`). `FUN_00414ba0` tocca `0xFE1F`, `0xFFEF` (|`0x20`), `0xFFB4` (|`0x20`), `0xFFED` (&3).
2. **236,06 — carrello alla finestra della pellicola:** `0x23` = `01 00001D4C 01 01F4` → 7500 mezzi passi, velocità ×1, accelerazione 500. Lo stato passa da `0x0A2D` a `0x175C` a `0x1D4C`.
3. **237,62 — controllo della lampada:** AFE offset `0x60`, guadagno `0x4B`; `0x31` legge **una** riga RGB 8 bit a 1600 dpi (CCD 1600), 7082 px → 42 496 byte.
4. **237,76 — ricerca della guida [I]:** AFE offset `0x80`, guadagno `0xD6`; `0x30` in **grigio 8 bit a 800 dpi**, X = 11 600, Y = 7500, area 2000 × 1600 → 500 px × 400 righe (200 192 byte), byte 7 = `0x44`. Subito dopo il driver scrive con `0x29` due posizioni di partenza (§1): `2FA820C0` (Y 8384, X 12 200), poi `2C38253E` (Y 9534, X 11 320), che è la `TA_Stagger_StartPos` salvata nel `.cal`. Algoritmo in §6.6.
5. **240,70 — guadagno AFE:** tre `0x31` a 3200 dpi (CCD 3200, 14 050, 84 480 byte). Prima con offset 0 e guadagno `0x4B`, poi guadagni R/G/B = `0xDF` / `0xAF` / `0xC4`; alla fine offset R/G/B = `0x68` / `0x56` / `0x60`.
6. **240,97:** `0x24` a 7400 (`0x1CE8`), poi `0x23` all'indietro di 100 mezzi passi.
7. **241,26 — shading a 3200 dpi:**
   - `0xFFE1` = `0x43`, registri `0xFF40–45` = `0xFF`, `0xFF46–58` = 0;
   - `0xF0` `00 00 08 00 1C` + `0xF3` `00 41 00 D5` + 33 280 byte di zeri: azzera la tabella di shading in DRAM;
   - **lampada pellicola spenta** (`0xE1 → 0x61`), attesa 1 s;
   - **nero:** `0x30` 3200 dpi RGB 16 bit, byte 6 = 3, byte 7 = `0x05`, X = 0, 5543 px, **20 righe**, nessun movimento;
   - lampada riaccesa (`0xA1`), attesa 0,5 s;
   - **bianco:** stesso `0x30` con byte 7 = `0x45` e **60 righe**.
8. **244,23 — ripetizione a 800 dpi** (risoluzione CCD della scansione):
   - `0x31` a 800 dpi (3512) con guadagni `0xA8` / `0x4B` / `0x74`; offset corretti a `0x68` / `0x51` / `0x5C`;
   - azzeramento shading (8704 byte), lampada spenta, nero a 800 dpi (1385 px, 60 righe, byte 7 = `0x05`);
   - lampada riaccesa e **subito** caricamento dello shading: `0xF3` `00 0B 00 D5` + 5632 byte. **[I]** 454 px × 3 canali × (offset + guadagno) × 2 byte = 5448, arrotondati a 512. Il bianco a 800 dpi non viene riletto: sembra ricavato da quello a 3200.
9. **246,10 — scansione:** `0x30` = timer 891, 400 dpi, RGB 16 bit, byte 6 = 3, byte 7 = `0xE3`, 454 px, X = 1030, Y = 0, larghezza 3632, altezza 21 416, motore 2, **2689 righe** (21 416 / 8 + 12), CCD 800, corrente `0x20`. Dati da t = 248 s in blocchi da 64 KB.

Timer: 1041 a CCD 3200 e 891 a CCD 800, entrambi a 16 bit.

### 6.4 Riscaldamento e scansione finale (1600 dpi RGB 16 bit)

**[O]** Cattura `13-diapositive.pcap`, nonostante il nome una striscia di **negativi**. ScanGear impostato su "Color Negative Film", 1600 dpi, tutti i fotogrammi.

- **Riscaldamento** ("Adjusting lamp", t = 55,8–122 s): circa 280 comandi `0x31` uguali, una riga a CCD 1600 ogni 0,23 s per **66 s**. Il byte 35 cambia (3 / 2 / 0) **[?]**. Poi l'anteprima a 400 dpi, identica a §6.3.
- **Ogni fotogramma è una scansione a sé**, con una calibrazione propria e ridotta:
  1. accensione con la stessa sequenza GPIO di §6.2;
  2. `0x23` alla posizione del fotogramma;
  3. una `0x31` a CCD 1600 per l'AFE: guadagni `0xC8` / `0xC8` / `0xF1`, offset `0x5E` / `0x60` / `0x6E`;
  4. azzeramento dello shading (16 896 byte);
  5. lampada spenta 1 s;
  6. nero: 60 righe, 2771 px, byte 7 = `0x05`;
  7. lampada riaccesa;
  8. caricamento dello shading: 9728 byte = (1596 − 1) × 3 × 2, arrotondati a 512, nel formato DPCM di §3.5. Per i 5632 byte di §6.3 il conto torna con i 908 pixel del CCD a 800;
  9. `0x30`.
- **Nessuna lettura del bianco per fotogramma:** il guadagno dello shading viene dal bianco letto nell'anteprima.
- **Blocco `0x30` del fotogramma 1:**
  - timer 2085, 1600 dpi, RGB 16 bit;
  - byte 6 = 3, byte 7 = `0x63`;
  - 1596 px, X = 1246, Y = 1352, area 3192 × 4496;
  - motore 6, 2296 righe, CCD 1600, corrente `0x20`.
- **Fotogrammi 2–4:** Y = 6112, 10 880, 15 648, cioè un passo di 4768 (1,49″ = 37,8 mm, il passo dei fotogrammi da 35 mm); 1664 px.
- **[O] ScanGearTwo (2/11/2026):** la finestra della guida contiene 4 fotogrammi. Con la guida di questa unità, nelle nostre coordinate, l'apertura delle strisce è larga 3080 (X da 1160 a 1232 al bordo sinistro, secondo il fotogramma e l'inclinazione della guida), quindi la X 1246 di Canon prende 70–135 di plastica a destra. I fotogrammi di una striscia sono alti 4560–4576, più dei 4496 della finestra. ScanGearTwo adatta ogni fotogramma alla pellicola partendo dall'anteprima (`StripFrames`).
- Ogni fotogramma richiede circa 46 s, quasi tutti di lettura: circa 0,14 s ogni 64 KB.

### 6.5 Positivo contro negativo (stesso fotogramma, 1600 dpi)

**[O]** Cattura `14-positivo.pcap`: la stessa striscia di negativi della cattura 13, scansionata con "Color Positive Film".

- **Sequenza identica** a §6.4: AFE, nero a lampada spenta, shading di 9728 byte, stessi blocchi `0x30` salvo il timer. Anche l'anteprima a 400 dpi ha un blocco identico (timer 891).
- **Differenze:**
  - **timer di riga:** 1042 nel positivo, 2085 nel negativo. Il negativo espone il doppio per il trasferimento del guadagno sull'esposizione (§4), non per l'ini;
  - **guadagni AFE** R/G/B: positivo `0xF4` / `0xD3` / `0xE1`, negativo `0xC8` / `0xC8` / `0xF1`;
  - **offset AFE:** positivo `0x6B` / `0x63` / `0x6B`, negativo `0x5E` / `0x60` / `0x6E`.
- **I dati grezzi sono in negativo in entrambi i modi** (`captures/14-f1.png` contro `13-f1.png`):
  - nel positivo si vede la maschera arancione;
  - nel negativo l'esposizione doppia, i guadagni AFE e lo shading la compensano quasi tutta, e i dati risultano violacei.
  - L'**inversione** del negativo e la LUT `PTA_*` del positivo, a 16 bit, si fanno **in software** nel driver: sull'USB non passano.
- **Movimento al fotogramma:** `0x23` con l'argomento = 7500 + Y + 2034 **[O]** (fotogramma 1: `0x2A96` con Y = 1368). L'accelerazione è 300 per il primo fotogramma e 900 (`CropAccStep`) per gli altri.

**Note per ScanGearTwo:**
- **[O] Luce del coperchio lungo Y** (ScanGearTwo, 400 dpi, ×1, 2/11/2026): sopra la guida comincia a ~7380 ed è piatta entro lo 0,5 % da 7550 a oltre 8500, con R/G/B ≈ 16 300/28 700/22 500. Il bianco Canon a 7400 sta quindi sul fronte di salita. Dentro la guida la luce che passa libera è più alta del 4–6 % in alto e del 10–13 % in fondo.
- Anche con la pellicola il nero si legge **a lampada spenta**, come sul piano. Qui la lampada resta spenta solo circa 1,3 s. La scansione parte 0,07 s dopo la riaccensione senza un nuovo bianco: va tenuto d'occhio se compaiono bande chiare all'inizio.
- Le coordinate X dello shading (X = 0) e della scansione (X = 1030) sembrano relative alla finestra della pellicola; quella della ricerca della guida (11 600) assoluta **[?]**.

### 6.6 Posizione di partenza e calibrazione nel codice [C]

**Preparazione delle posizioni** (`FUN_00416c50`, chiamata da `SetScanParameter` della pellicola e da `0x426b50`). Parametri: modo (0 piano, altrimenti pellicola), dpi, e se usare la posizione già salvata.
- **Con la posizione salvata:** la rilegge dal `.cal` (`FUN_00408940`) e la riscrive con `0x29`, seguita dalla rilettura `0x2A` (`FUN_00407700`). Default se manca: piano `0x026605E8` (Y 1512, X 614), pellicola `0x2DC82506` (Y 9478, X 11 720). Con `[Property] NoCalibration = 1` scrive invece `Default_X/Y` (`FUN_00407610`).
- **Senza:**
  - pellicola → ricerca del bordo (`FUN_00409240`, sotto);
  - piano → legge i flag `0x2C`. Se `FindLeadingEdgeEnable` = 1 (default), e non c'è insieme `SearchOnce` = 1 con il bit 1 dei flag a 1: scrive `0x29` = 0, cerca il bordo (`FUN_00408bb0`, partenza Y = 500), aggiunge gli offset (`FUN_004077b0`), rilegge `0x2A`, mette a 1 il bit 1 dei flag (`0x2B`, `wIndex` 0) e salva nel `.cal` (`FUN_00408a50`).
- **Posizioni del carrello** che ne derivano, in mezzi passi:
  - piano: `[KPaper] VisualHomePosY` (default 0). **Inizio del bianco** = max(StartPos.Y − `Y_Offset` (630) + `WhiteStartPosY` (−900), 0), almeno 100. `ScanInAccPosY` (default 0) si usa solo se l'inizio del bianco è ≤ `0x9240`. **[I]** Con `0x013E0692` (Y 1682) l'inizio del bianco è 1682 − 630 − 900 = 152;
  - pellicola: `TA_VisualHomePosY`, `TA_WhiteStartPosY`, `TA_ScanInAccPosY`, tutte 7500.

**Ricerca del bordo della pellicola** (`FUN_00409240` → `FUN_00408150`, punto 4 di §6.3):
1. Se `SearchOnce` = 1 e il bit 2 dei flag è già a 1, rilegge `TA_Stagger_StartPos` dal `.cal` e si ferma. Con `FindLeadingEdgeEnable` = 0 scrive `TA_Default_X/Y`.
2. Carrello a `TA_WhiteStartPosY` (7500), poi `0x29` = 0.
3. AFE: guadagno `TA_Lead_AfeGain*` = `0xD6`, offset `TA_Lead_AfeOffset*` = `0x80`. Lettura in grigio 8 bit a 800 dpi: X da 11 600 (`FAU_LeadingEdgeAreaStartX`) per 2000, Y da 7500 per 1600, cioè 500 × 400 px, con l'esposizione della riga 35.
4. Binarizzazione: pixel > `TA_Lead_Threshold` (30) → 200, altrimenti 0.
5. Ricerca (`FUN_00407fc0`): parte dalla colonna a 3/4 della larghezza e dalla riga a 1/4 dell'altezza.
   - Va a sinistra finché la somma di 5 pixel orizzontali scende sotto 5 · soglia: è x.
   - Da lì va in giù finché la somma di 5 pixel verticali scende sotto 5 · soglia: è y.
6. X = 4x + 11 600, Y = 4y + 7500 (in 1/3200″). Se uno dei due dista più di 10 000 da `TA_Default_X` / `TA_Default_Y` (`0x2DA2` / `0x2512`), resta il default. Scrive `0x29` e rilegge `0x2A`.
7. `FUN_004077b0` aggiunge `TA_X_Offset` (−880) e `TA_Y_Offset` (+1150), riscrive `0x29` e mette a 1 il bit 2 dei flag.

**[O]** Cattura 12: x = 150, y = 221 → `2FA820C0` (X 12 200, Y 8384) → + (−880, +1150) = `2C38253E` (X 11 320, Y 9534) ✓.

**[O]** ScanGearTwo, con la stessa guida nello stesso posto (2/11/2026): bordo X 12 156, Y 8692. Le letture di ScanGearTwo partono circa 300 unità prima di quelle di Canon dalla stessa posizione di partenza, quindi le coordinate Y delle due non coincidono: con la partenza trovata dalla nostra ricerca (Y 9842) i fotogrammi cadono dove li mette la geometria di Canon.

**Ricerca del bordo sul piano** (`FUN_00408bb0`). Come quella della pellicola, con queste differenze:
- AFE `FB_Lead_*` (`0xD6` / `0x80`), soglia `FB_Lead_Threshold` = 30, esposizione fissa 3,0 ms (timer 277);
- area: X da 0 a `0x3840` (14 400; `0x1C20` con `DAT_00442038` = 0), Y da partenza + `0xC0` a partenza + `0x480`, a 800 dpi;
- la ricerca parte dalla colonna a metà e dalla riga a 1/16;
- X = 4x, Y = 4y + partenza + `0xC0`; default `Default_X` / `Default_Y` = `0x2A8` / `0x640`;
- offset `X_Offset` = 150 e `Y_Offset` = 630.

**Calibrazione della pellicola:**
- `FUN_00417a10`, **calibrazione completa** (chiamata da `0x426c10`):
  - riporta il carrello all'inizio del bianco;
  - regola l'AFE (`FUN_0042d140`, `FUN_0042c630`) con letture a CCD 3200 (riga 37, record 2);
  - solo nel negativo applica il trasferimento del guadagno di §4;
  - calcola gli offset AFE (registri `0x20–0x22`) con l'oggetto di `FUN_00432a50` e il record 1;
  - fa lo shading con il record 2 della riga della scansione: 35 fino a 800 dpi col double rate (altrimenti 36), 36 a 1600, 37 a 3200.

  Sono i punti 5–8 di §6.3.
- `FUN_00418ad0`, **calibrazione ridotta di ogni fotogramma** (da `SetScanParameter` col flag di calibrazione, dopo `FUN_00416c50` se il bit 2 dei flag è a 0):
  - ricalcola solo gli offset AFE e tiene i guadagni (`0x28–0x2A`);
  - fa il nero e lo shading con il bianco già calcolato: `FUN_00428690` + `FUN_00429bf0`, oppure, con `PTA_` / `NTA_SoftwareShadingEnable`, `FUN_0042de00` dai file `.shd` (§8).

  È la sequenza di §6.4.
- `FUN_004193a0` = `SetAGData`: esposizione e guadagni dati da ScanGear per la scansione finale (§4).

## 7. Da fare (resto della fase 1)

1. ~~Tabella del motore: struttura, calcolo delle curve, blocco a `0x3000`, valori di `0x2B`~~ fatto e verificato byte per byte (§5.1, `tools/motor_curve.py`).
2. ~~Verificare `0x24` e il ritorno a casa~~ fatto (§5).
3. ~~Tabella §4 completa, `clk`, formula del timer, anteprima della pellicola (891), raddoppio del negativo~~ fatto e verificato (§4): tutti i timer osservati tornano.
4. Pellicola: ~~quale modo è negativo e quale positivo, `exOpenLamp`, sequenza di calibrazione, cattura del positivo, lettura in grigio del punto 4 di §6.3, valori di `0x29`, `FUN_00416c50` / `FUN_00418ad0`~~ fatto (§6, §6.6). Restano, tutti non bloccanti per ScanGearTwo:
   - l'algoritmo software di inversione del negativo, che ScanGearTwo rifà per conto suo;
   - se lo scanner usa anche la X della posizione di partenza;
   - la scala del guadagno della tabella di shading (§3.5): con lo shading in software non serve;
   - i bit 4–5 dei flag `0x2C`, le variabili `0x2B`/`0x2C` con `wIndex` 1 e 6 (`0x2D` sono i tasti, §1);
   - perché l'anteprima del positivo usa il trasferimento del guadagno, che nel codice è solo del negativo.
5. ~~Ruolo dei file `.DAT` e del `.cal`~~ fatto (§8).
6. ~~Prova pratica: ricomporre un'immagine da una cattura~~ fatta a 67, 400 (16 bit, pellicola), 1600 (pellicola), 3200 e 3200 × 6400 dpi (d = 96, pari/dispari 12), vedi §3.3.
7. ~~Pellicola: sequenza completa dalla cattura `12-scan3200-48bit.pcap`~~ descritta in §6.3.

## 8. File del driver Canon

Ci sono due gruppi di file: quelli del driver di basso livello (`CNQL3203.DLL`), che riguardano il protocollo, e quelli di ScanGear (la sorgente TWAIN), che riguardano solo l'elaborazione dell'immagine.

### 8.1 Driver di basso livello: cache di calibrazione

Stanno nella cartella temporanea dell'utente (`%TEMP%`, `DAT_00442e90`).

**`CNQL3203.cal`**: testo in formato ini, scritto dopo ogni calibrazione.
- `[CNQL_LeadingEdge]`: `FB_<modo>_StartPos` e `TA_Stagger_StartPos`, cioè la posizione di partenza di §1 (`0x29` / `0x2A`). **[O]** Sul PC dell'utente: `FB_Stagger_StartPos = 20842130` = `0x013E0692` (Y 1682, X 318), lo stesso valore restituito da `0x2A` nella cattura 15; `TA_Stagger_StartPos = 0x2C38253E`.
- `[CNQL_AFE]`: `FB_AFE_<modo>_DataExist`, `…GainR/G/B`, `…OffsetR/G/B`, cioè i guadagni e gli offset AFE trovati con le letture `0x31`. **[O]** Piano a 3200: guadagni 140 / 166 / 163, offset 83 / 84 / 89; pellicola: 223 / 175 / 196, offset 104 / 86 / 96.
- Con `[StartPos_Parm] SearchOnce = 1` la pellicola rilegge la posizione dal `.cal` invece di cercarla di nuovo (`FUN_00409240`). Se `FindLeadingEdgeEnable = 0` usa `TA_Default_X` / `TA_Default_Y` (`0x2DA2` / `0x2512`).

**`CNQ3203<sorgente><modo><Black|White>Shading.shd`**: la riga media di nero o di bianco.
- `<sorgente>`: `B` = piano, `F` = pellicola.
- `<modo>`, dalla riga della tabella §4:

  | Modo | Righe §4 | CCD | Pixel (piano / pellicola) |
  |---|---|---|---|
  | `Scan67` | 0–1, 9, 17–18, 26 | 800 (anteprima) | 7025 / — |
  | `Scan800` | 5, 13, 22, 30 / 35 | 800 | 7025 / 1385 |
  | `NoStagger` | 6, 14, 23, 31 / 36 | 1600 | — / 2771 |
  | `Stagger` | 7, 15, 24, 32 / 37 | 3200 | 28 100 / 5543 |

- **Formato [O]:** nessuna intestazione, `u16` little-endian a **piani**: tutto R, poi tutto G, poi tutto B, ciascuno di `pixel` valori. Dimensione = `pixel × 6` byte.
- **Calcolo [C]** (`FUN_00428690` nero, `FUN_00429030` bianco):
  1. legge `DarkShadingLines_FLB` (60) o `WhiteShadingLines_FLB` (150) righe a 16 bit; per la pellicola `…_TA` (20 / 60) **[?]**;
  2. per ogni pixel e canale **ordina** i valori delle righe e fa la media scartando i più bassi e i più alti (`FUN_0042edc0`, chiavi `FIX_BottomSkip…` / `FIX_TopSkip…`). Default: bianco del piano 60 + 60 su 150 (media dei 30 centrali); nero del piano nessuno scarto; bianco della pellicola 20 in basso;
  3. **nero:** salvato così com'è; con `[Calib_Parm] PixelDarkEnable = 0` è tutto zero;
  4. **bianco:** gli sottrae il nero letto dal file, poi lo moltiplica per `<modo>_Shading_Factor_R/G/B / 1000` (`FUN_00427a50`), con saturazione a 65 535.
- I bianchi della pellicola a 1600 e a 800 non vengono letti: sono **ricavati da quello a 3200** dimezzando i pixel ("SHD: Generate 1600/800 dpi Shading Gain"). Per questo hanno un pixel in più del nero corrispondente (2772 e 1386).
- **Uso [C]:**
  - `FUN_00416910` decide se la calibrazione si può saltare: servono `DataExist` e `StartPos` nel `.cal` e i due file `.shd` del modo.
  - `FUN_0042de00` li rilegge e ne ritaglia la finestra di scansione (`+0x14…+0x16`), dimezzando i pixel se `FAU_SupportDoubleRateMode = 0`. Da lì si calcola la tabella DRAM di §3.5.
  - È il caso della cattura 15: nessuna lettura di nero o bianco, solo lo shading ricaricato.
  - Il nome `BNoStagger` è nella lista ma il file non viene mai scritto per il piano. **[I]** A 1600 dpi il piano ricalibra ogni volta.
- **[O] File sul PC dell'utente** (con il proxy, quindi con il nero a zero): bianco del piano a 3200 di circa 44 800 / 46 200 / 47 300 in media su R / G / B, con il minimo intorno a 5000 sui bordi fuori dal vetro. Bianco della pellicola di circa 36 700.
- **File di debug** (solo con `[Debug]` attivo, `DAT_00443090`): `SoftDarkShading.dat`, `SoftWhiteShading.dat`, `BlackShading<dpi>dpi16bits<w>x<h>x3.raw`, `WhiteShading…raw`, `DramShading.bin`, `CNQ3203*Shading.dat`. **[I]** Sono gli unici `.dat` del driver di basso livello, e servono solo per il debug.

### 8.2 ScanGear (sorgente TWAIN): file `.DAT` in `C:\Windows\twain_32\CNQ4200`

L'INF li registra come valori di registro e li legge `TPM.DLL`; `CNQ4200.DAT` lo leggono anche `IOP.DLL`, `RSTCOL.DLL` e `SCRPRMV.DLL`. **Non passano mai sull'USB.**

| File | Chiave | Contenuto |
|---|---|---|
| `CNQ4200.DAT` (1,6 MB) | `SGIPPDEF` | Firma `SGIPPDEF`, poi una directory di 8 blocchi `IPPB` (id `0x01`, `0x03`–`0x07`, `0x09`, `0x0A`). Parametri dei filtri d'immagine di ScanGear; il blocco 7 da 1,5 MB **[?]**. |
| `CNQ4200R.DAT`, `P`, `N` (1 MB ciascuno) | `ExtDataR`, `ExtDataP`, `ExtDataN` | Correzione colore per piano (*Reflective*), positivi e negativi: una **matrice 3 × 3** di `s16` big-endian su 1000 (ogni riga somma 1000; per il negativo `890 90 20 / 6 868 126 / 12 84 904`), poi curve tonali `u16` big-endian da 65 536 valori. |
| `CNQ4200C.DAT` (384 byte) | `ExtDataC` | Piccola struttura quasi vuota (riempita con `0xCC`). **[?]** |
| `CNQS4200.DAT` (testo) | `ExtDataCaps` | Parametri del ritaglio automatico e della ricerca dei fotogrammi: guida della pellicola, posizioni dei telaietti delle diapositive (`Mount.x/y`), soglie per i divisori fra i fotogrammi positivi e negativi. |

Insieme ai profili ICC `CNS32E/F/G.ICC` (piano, positivo, negativo) sono l'elaborazione colore di ScanGear.

**Per ScanGearTwo:**
- Dal driver di basso livello serve solo l'idea della cache: salvare nero, bianco, AFE e posizione di partenza per ogni modo, e ricalibrare solo quando mancano o sono vecchi. Il formato lo decidiamo noi; quello Canon (piani `u16`) va benissimo.
- La media con scarto dei valori estremi è la stessa che la decisione 4 del piano prevede per lo shading software.
- I `.DAT` di ScanGear non servono per il protocollo. Le matrici e le curve di `R/P/N` possono fare da riferimento per i colori della prima versione, estratte dal pacchetto Canon come il firmware, finché non avremo profili nostri da un target IT8.
