# Note di reverse engineering — CanoScan 4200F

Sorgente: ScanGear CS 8.6.2.0a x64 (`4200fvst648620a_64en.exe`, sha256 `ceba3d9b…25fe`), estratto in `vendor/extracted/` con 7-Zip, senza eseguirlo.
Analisi statica con REA 6.8.0 + Ghidra 12.1.4. Gli ID `ev_…` sono le Evidence REA.

Legenda: **[O]** osservato nel binario · **[I]** inferenza · **[?]** da verificare con una cattura USB.

## Architettura del pacchetto

| File | Arch | Ruolo |
|---|---|---|
| `CNQ4200.INF` | — | **[O]** `Include=sti.inf / Needs=STI.USBSection`: usa `usbscan.sys` di Windows. Solo DLL in modalità utente. |
| `CNQ_X64\CNQL3203.DLL` | x64 | **[O]** Driver di basso livello ("LLD"). 70 export con nomi. Parla con il dispositivo. Contiene il firmware. |
| `CNQ_X64\CNQU86.DLL` | x64 | **[I]** STI USD (pulsanti), CLSID `{49B3BE24-…}`. |
| `CNQSG86\CISDS.DS`, `SCANINTF.DLL`, `CSUI.DLL`, `SGUI.DLL`, `TPM.DLL`… | x86 | Sorgente TWAIN ScanGear CS e interfaccia grafica (32 bit). |
| `CNQ4200\CNQA3203.DLL` | x86 | **[O]** Un solo export, `DoAgFunc`, senza I/O: auto-gain. |
| `CNQ4200\C3203.PLG`, `C3203TA.PLG` | dati | **[O]** 9 byte di intestazione + 3 × 65536 × u16: tabelle gamma (riflessivo / unità trasparenti). |
| `CNQ4200\CNQ4200{,C,R,N,P}.DAT`, `CNQS4200.DAT` | dati | **[?]** Parametri ScanGear (`SGIPPDEF`, `ExtDataR/N/P` = riflessivo, negativo, positivo, `ExtDataCaps`). |

ID interno del modello: **3203** (`ProductId "IX-32035H"`).

## Trasporto USB (CNQL3203.DLL) — `ev_27a6ac6c…`, `ev_54601120…`

- **[O]** Apertura: `CreateFileA("\\.\usbscan%d")` per N = 0..199. Verifica VID/PID con `IOCTL_GET_DEVICE_DESCRIPTOR` (`0x80002018`) contro `VID_04A9&PID_221B` (`FUN_0040ac40`, `FUN_0040aa00`).
- **[O]** Due backend, selezionati da `CNQL3203.ini [VendorCommand] BulkOnly` (`FUN_00414e10`):
  - default (control): `ctrl = FUN_00409ef0`, `wait = FUN_00409a80`, `bulk_out = FUN_0040d150`, `bulk_in = FUN_0040d3f0`;
  - bulk-only: `FUN_00409bc0`, `FUN_00409700`, `FUN_0040a030`, `FUN_0040a370`.
- **[O]** `ctrl(h, req, dir, index, outbuf, outlen, inbuf, inlen)`:
  - dir 0: `IOCTL_WRITE_REGISTERS` (`0x80002010`) con lunghezza `outlen+1`;
  - dir 1: `IOCTL_READ_REGISTERS` (`0x8000200C`);
  - struttura `IO_BLOCK = { uOffset=req, uLength, pbyData, uIndex=index }`, buffer massimo `0xE11` byte.
  - **[?]** Come `usbscan.sys` traduce `uOffset`/`uIndex` in `bRequest`/`wValue`/`wIndex` sul bus (e il `+1` sulla lunghezza) va confermato con USBPcap.
- **[O]** `wait(h, req)`: `IOCTL_READ_REGISTERS` con `uOffset=0x40`, 8 byte. Ripete ogni 10 ms (massimo 2000 volte) finché `byte0 == 0x00`; con `0x40` fallisce. È il flag "occupato".

### Comandi vendor (valore `req`)

| req | Dir | Dati | Significato | Fonte |
|---|---|---|---|---|
| `0xE0` | OUT | 1 byte | **Scrittura registro ASIC**, `index` = indirizzo a 16 bit | `WriteASICRegister` [O] |
| `0xE1` | IN | 1 byte | **Lettura registro ASIC** | `ReadASICRegister` [O] |
| `0xD0` | OUT | 2 byte BE | **Scrittura registro AFE** | `WriteAFERegister` [O] |
| `0xD1` | IN | 2 byte BE | **Lettura registro AFE** (0xFFFF se errore) | `ReadAFERegister` [O] |
| `0x80` | IN | 8 o 42 byte | Versione / identità (i primi 4 byte vengono confrontati con `"0025"`) | `FUN_0040ced0` [O] |

Circa 250 punti di chiamata a `ctrl` nell'intervallo `0x40cc30–0x4160c2`: sequenze di registri per inizializzazione, motore e lampada (da mappare).

## Sul bus USB — confermato dalla cattura `captures/01-poweron-preview.pcap` (01/11/2026)

Dispositivo all'indirizzo 4 dopo il ciclo di alimentazione. Decodifica con `tools/decode_pcap.py`, output in `captures/01-dev4.txt`.

- **[O]** `usbscan.sys` traduce `IOCTL_READ/WRITE_REGISTERS` così:
  - `bmRequestType = 0xC0` (lettura) o `0x40` (scrittura);
  - `bRequest = 0x0C` se `uLength == 1`, altrimenti `0x04`;
  - **`wValue = req`**, **`wIndex = indirizzo/indice`**, `wLength = uLength`.
- **[O]** Scrittura di un registro ASIC: `40 04 wValue=0x00E0 wIndex=<reg> wLength=2`, dati `[valore, 00]`. Il `+1` del driver è un byte di riempimento a zero.
- **[O]** Lettura di un registro ASIC: `C0 0C wValue=0x00E1 wIndex=<reg> wLength=1`.
- **[O]** Scrittura AFE: `wValue=0x00D0 wIndex=<reg AFE>`, 3 byte `[MSB, LSB, 00]`, per esempio `reg 0x20 ← 0x0060`.
- **[O]** Endpoint: bulk OUT `0x02`, bulk IN `0x81`, interrupt `0x83`.

### Comandi osservati (req = wValue)

| req | Dir | len | Esempio | Significato |
|---|---|---|---|---|
| `0xE0`/`0xE1` | W/R | 2/1 | `wIndex=0xFFE2` | registro ASIC |
| `0xD0` | W | 3 | `wIndex=0x20`, `00 60 00` | registro AFE |
| `0x40` | R | 8 | `00 00 00 0c 46 02 00 00` | stato / occupato (interrogato di continuo) |
| `0x2D` | R | 1 | `00` (una volta `ff`) | **[I]** pulsanti (interrogato dal servizio STI) |
| `0xF0` | W | 5 | `00 00 00 00 00` / `80 64 00 00 00` | **[I]** indirizzo DRAM per il trasferimento bulk |
| `0xF3` | W | 4 | `00 52 00 00` | lunghezza del BULK OUT in parole da 16 bit, big-endian (`0x5200`×2 = 41984) |
| `0xF4` | W | 4 | `00 52 00 00` | lunghezza del BULK IN (rilettura) |
| `0x2B` | W | 2/11 | `wIndex=8`: `000f009f025f025f05ff00` | **[I]** parametri del motore |
| `0x2C` | R | 1/2 | `wIndex=1` → `ff00` | **[I]** lettura del blocco parametri (coppia con `0x2B`) |
| `0x23`, `0x24` | W | 9/7 | `…0001 00 00 6d` | **[I]** movimento del motore (avanti/indietro) |
| `0x71` | W | 6 | `000000000001` | **[I]** ritorno del carrello / stop |
| `0xB0` | W | 3 | `000000` | ? (subito dopo il firmware) |

### Sequenza di avvio osservata (a freddo)
1. Lettura `0xFE1F` (=`26`). Lettura/scrittura di `0xFFEF←20`, `0xFFB4←2B`, `0xFFED←03`, `0xFFE3←05`.
2. Lettura `0xFFE2` = `00`, quindi firmware assente:
   - `F0 00000000 00`, `F3 00520000`, **BULK OUT 41984 byte** = `CNQF3203_0025.bin` riempito;
   - `F0 …`, `F4 00520000`, BULK IN 41984 byte (rilettura di verifica identica).
3. Lettura `0xFDF6` = `00` (riscaldamento della boot ROM), poi `B0 000000`.
4. AFE: `0x20–0x22 ← 0x0060`, `0x28–0x2A ← 0x004B`.
5. Bit di `0xFFB0` e `0xFFB1`. Tabelle del motore: `F0 8064000000`, `F3 00190000`, BULK OUT 12800 byte (curve di accelerazione). Poi `0x2B`/`0x24`/`0x23`/`0x71`.

Il log del driver (`C:\AC301 Debug\AC301Msg.log`, copiato in `captures/`) descrive le stesse fasi: `DownloadMotorCurve`, `Exposure time`, `MotorPosY`.

## ScanGear (TWAIN a 32 bit) su Windows x64 — verificato il 01/11/2026

Percorso osservato: `CISDS.DS` → `TPM.DLL` (`tpmOpen`/`tpmDispatch`/`tpmClose`) → `SCANINTF.DLL` → STI a 32 bit → servizio STI a 64 bit → `CNQU86.DLL` → `CNQL3203.DLL`.

- **[O]** `SCANINTF` usa STI solo se `IsWow64Process` è vero (`FUN_10009e30` → `FUN_10007aa0`). Esegue `StiCreateInstance` (versione 2) → `GetDeviceList`, confronta `pszDeviceDescription` con `DeviceName`, poi `CreateDevice(STI_DEVICE_CREATE_BOTH)` → `LockDevice(2000)` → `UnLockDevice`. `tools/sti_probe.cs` ripete questi passi da un processo a 32 bit e restituisce sempre `S_OK`.
- **[O]** I socket TCP di `SCANINTF` (`connect`/`send`/`recv`) servono solo al modello di rete `NetClient_CanoScan_D8000`.
- **[O] Causa del fallimento di NAPS2.** `CISDS.DS` carica `tpm.dll` con `LoadLibraryA(<InstallDirectory>\tpm.dll)`. `TPM.DLL` importa staticamente `SCANINTF`, `IOP`, `NBS4mb`, `jda_cimg`, `rmslantc` e `scrprmv`, che stanno solo in `C:\Windows\twain_32\CNQ4200`. Se quella cartella non è nel percorso di ricerca delle DLL, il caricamento fallisce e `MSG_OPENDS` restituisce `TWRC_FAILURE` senza mostrare errori (`captures/03-dbgtrace.txt`).
- Con `PATH=C:\Windows\twain_32\CNQ4200;…`, `OPENDS` ed `ENABLEDS` restituiscono 0 e il driver logga `exOpen \\.\Usbscan0`, `exInitializeScanner` e `DownloadMotorCurve` (`captures/03b-dbgtrace-path.txt`).
- Strumenti: `tools/twain_probe.cs` (client TWAIN minimo che salva BMP), `tools/dbgtrace.cs` (traccia caricamenti di DLL ed eccezioni), `tools/scan_probe.cmd` (lancia il client con il `PATH` corretto).

### Prima anteprima reale (`captures/04-scan.pcap`, `04-dev4.txt`, `04-AC301Msg-new.log`)

- **[O]** Riscaldamento lampada: `CCD output value is 64` contro `wCCDTarget=90`, eppure il log dice "Warm up OK".
- **[O]** Lettura della carta di riferimento a 8 bit (req `0x31` → BULK IN 21504): con guadagno AFE 75 il bianco vale R112/G96/B95 e il nero 22. Il driver alza il guadagno a 190/206/207 e l'offset a 110/117/115.
- **[O]** Shading a 16 bit (req `0x30` → BULK IN 65508): la lettura del nero ha mediana 2300 e quella del bianco 2337. Il valore ~0x0909 corrisponde a 9 su 255, quindi durante lo shading il CCD non vedeva luce. Fra le due letture il blocco parametri differisce di poco (byte 7 `0x05`→`0x45`).
- **[O]** Dopo il caricamento dello shading (BULK OUT 40960 + `0xFF40–0xFF58`), la scansione (req `0x30`, ~1,5 MB) è fatta solo di `0xFF`: immagine tutta bianca.
- **[O]** Profili lungo la riga (24 blocchi). La lettura a 8 bit è planare R|G|B, vede la vignettatura dell'ottica e con guadagno 190–207 arriva a ~250. Le letture a 16 bit sono piatte a 8–9/255, senza alcuna vignettatura: nessuna luce arriva al CCD in quella modalità.
- **[O]** La lampada è bianca, accesa e stabile per tutta l'anteprima (osservazione dell'utente, 2ª prova).
- **[O]** La calibrazione resta in memoria nel driver a 64 bit, che vive nel servizio STI: alla 2ª apertura il log dice "Calibration-less mode" e riusa lo shading sbagliato.
- **[O] La calibrazione è salvata su file** in `%TEMP%\CNQL3203.cal` (sezioni `[CNQL_LeadingEdge] FB_Scan67_StartPos`, `[CNQL_AFE] FB_AFE_Scan67_Gain*/Offset*`). Sopravvive allo spegnimento dello scanner; rinominandolo si forza una calibrazione completa. Copie in `captures/06-CNQL3203.cal` (sbagliata) e `07-CNQL3203.cal`.
- **[O] 3ª prova** (`07-fullcal.pcap`; dopo lo spegnimento lo scanner è all'**indirizzo 5**):
  - lettura di controllo del riscaldamento (`0x30`, byte5=`0x40`): tutta la riga illuminata (~180/255);
  - shading: lettura del nero (byte5=`0x44`, byte7=`0x05`) piatta; 1ª riga della lettura del bianco (byte7=`0x45`) ancora buia; righe 2–3 illuminate solo sul primo ~60 % dei pixel di ogni canale;
  - risultato: anteprima corretta solo nel terzo sinistro (~8,5 cm), il resto saturo.
- **[I]** Ipotesi principale: la lampada viene spenta per la lettura del nero e la CCFL invecchiata si riaccende lentamente, partendo da un'estremità. La lettura del bianco avviene prima che sia accesa del tutto. Il riscaldamento resta basso (`CCD output 64 < target 90`).
- **[O] 4ª prova** (`08-lamp.pcap`): l'utente vede la lampada **spegnersi e riaccendersi** all'inizio dell'anteprima. Il comando di lettura del bianco parte a 40,97 s, i dati arrivano a 41,51 e 41,76 s e sono tutti bui (~8/255). L'anteprima torna completamente bianca. Il tempo di riaccensione della CCFL supera ~0,8 s ed è variabile: nella 3ª prova si è riaccesa a metà lettura. Confermato: lampada spenta per il nero e riaccesa troppo tardi per il bianco.
- Chiavi `.ini` dell'LLD potenzialmente utili: `CheckWarmUpValueEveryTime`, `LowTempWarmTime`, `DarkShadingLines_FLB`, `FB_ExposureTime_*`, `FB_SoftwareShadingEnable`, `EnableHwShadingGain/Offset`.
- **[O] Sequenza dello shading del piano** (`FUN_004172a0`, `ev_aa393b68…`): `FUN_00428690` (nero) → `Sleep(500)` fisso → `FUN_00429030` (bianco, `ev_d2d15448…`, senza attese proprie).
  - `FUN_00428690`: spegne la lampada (`FUN_0040e8c0`: bit 2/4/8 a 1 in `0xFFB0` e a 0 in `0xFFB1`, più il bit 4 di `0xFFBF`), attende `[Shading_Parm] TurnOffLampDelayTime` (1000 ms), legge `DarkShadingLines_FLB` righe (60), poi riaccende con `FUN_004105a0` + `FUN_0040ee80`.
  - `FUN_0040ee80` (`ev_03dce3d3…`) riaccende la lampada e, se `[LampInverter] InverterEnable` (1) è attivo e il bit 7 di `DAT_00440fa4` è a 0 (valore iniziale `0x40`), attende **`[LampInverter] SwitchDelayTime`** ms (default **0**). È l'unica attesa configurabile fra la riaccensione e la lettura del bianco. Viene applicata a ogni accensione della lampada, non solo allo shading.
  - La lampada non si può lasciare accesa via `.ini`: `PixelDarkEnable=0` azzera solo il risultato del nero, ma lo spegnimento avviene comunque.
  - **[O] 5ª prova** (`09-switchdelay.pcap`, `SwitchDelayTime=15000`): l'attesa viene applicata (GPIO della lampada `0xFFB1`=`0x0c` a 242,54 s, lettura del bianco a 258,12 s), ma il primo blocco del bianco è ancora buio e il secondo è illuminato solo in parte. L'anteprima resta bianca. **La lampada si riaccende solo all'avvio della lettura del bianco**: lo stato della lampada è nel byte 7 del blocco `0x30`, `0x05` per il nero e `0x45` per il bianco, ed è fisso nel codice (`FUN_0040d5b0`, `ev_c2b273e5…`, parametro 9). Quindi `SwitchDelayTime` non serve. I bit `0x30` di `0xFFB1` sono ingressi (cambiano senza scritture), non la lampada.
  - **[O] Calcolo del bianco** (`FUN_0042edc0`, `ev_4ad51b51…`): per ogni pixel ordina in modo crescente i campioni delle `WhiteShadingLines_FLB` righe, scarta i `FIX_BottomSkipWhiteLines_FLB` più scuri e i `FIX_TopSkipWhiteLines_FLB` più chiari (60/60 per default) e fa la media dei restanti. Con 150 righe di cui ~75 al buio, la media cade nella parte buia. 6ª prova (`10-whitelines.pcap`): 800 righe, scartando le 600 più scure e le 40 più chiare.
  - **[O] Risultato della 6ª prova:** l'anteprima è corretta nei ~8,5 cm a sinistra (documento leggibile, senza strisce) e bianca nel resto. La lettura del bianco dura 4 s, in 8 URB da 4 MB (~100 righe ciascuno; riga = 7025 px × 3 canali × 2 byte, planare). Riallineando i campioni catturati (troncati a 64 KB per URB) per riga e pixel: dalla riga ~100 (0,5 s) in poi è acceso **solo il ~37 % sinistro del tubo** (valore ~120/255). Lo stato cambia da una riga all'altra (alcune righe tutte buie: la lampada sfarfalla) e il resto del tubo resta buio per tutti i 4 s. Nella lettura di controllo prima dello shading, con la lampada accesa dall'avvio, l'intera riga è illuminata. Quindi la CCFL riaccesa si accende solo in parte. 7ª prova (`11-whitelines4000.pcap`): 4000 righe (~20 s), scartando le 3500 più scure.
  - **[O] Risultato della 7ª prova:** la lettura dura 20 s (55,4→75,2 s). Riga intera buia fino alla ~600 (3 s), poi illuminato solo il ~37 % sinistro (~120/255) con righe buie intercalate. Il restante 63 % resta al livello del nero per tutti i 20 s. Dalla riga ~2600 la parte sinistra scende **sotto** il livello del nero (1–3/255): **il carrello avanza durante la lettura del bianco** ed è uscito dalla striscia di riferimento. Seguono i popup "Not at home position! Miss 107/109 half step" e "Cannot communicate with scanner"; lo scanner però continua a rispondere al polling (`0x40`). Letture lunghe quindi non sono praticabili: con 800 righe non si vedono effetti.
  - **[?] Contraddizione** (in parte risolta dall'8ª prova, vedi sotto): l'utente ha osservato la lampada in queste prove: gli sembra sempre accesa per tutta la lunghezza e fin da subito. L'ipotesi "CCFL che si riaccende solo in parte" non è confermata a occhio (uno sfarfallio alla frequenza di riga non sarebbe visibile). Altre cause possibili per la parte destra al livello del nero solo nella lettura del bianco: percorso dati ASIC/CCD in quella modalità (byte 5 `0x44`, tabella di shading hardware azzerata via BULK OUT 42496 prima del nero). Il confine si sposta fra le prove: ~60 % nella 3ª, ~37 % nella 6ª e nella 7ª.
  - L'LLD legge `CNQL3203.ini` dalla cartella della propria DLL (`InitializeDriver`, `ev_c9b69ce8…`), cioè `C:\Windows\System32`. `[RunTime] DriverVersion` vale per default "1006" ed è confrontato con la versione del file.
- **Strumento `tools/lld_probe.cs`** (x64, `lld_run.ps1` per lanciarlo con privilegi elevati):
  - carica l'LLD nel proprio processo ed esegue solo la calibrazione del piano, come ScanGear: `InitializeDriver` → `InitializeScanner` → `exOpenLamp(0, 1600, 0)` → `DoCalibration(0, 0, dpi)` → `TerminateDriver`;
  - **[O]** `DoCalibration` (`0x433890`) riempie i parametri predefiniti (`FUN_00434e20`), poi chiama `SetScanParameter`, `exDoCalibration`, `exAFESetting`, `exDoShading(0, 0, dpi)` e infine `MotorBackward` per riportare il carrello a casa;
  - **[O]** il trasporto passa da due puntatori impostati solo da `exOpen` (`FUN_00414e10`): `DAT_00442b80` = `ctrl(h, req, dir, idx, out, outlen, in, inlen)` (`FUN_00409ef0`) e `DAT_00442bb0` = `read(h, buf, len, &got)` (`FUN_0040a910`, `ReadFile` sovrapposto con timeout di 180 s). Lo strumento li sostituisce con hook che registrano ogni richiesta e salvano ogni lettura bulk intera (niente troncamento a 64 KB);
  - con `--dark-lamp-on` la lettura del nero parte con byte 7 = `0x45`: se la parte destra della riga si illumina anche così, la causa è lo spegnimento e la riaccensione della lampada; altrimenti è la modalità di lettura;
  - richiede il servizio `stisvc` fermo (tiene lo scanner con la sua copia dell'LLD). Salva e ripristina `%TEMP%\CNQL3203.cal` e `CNQ3203*.shd`.
  - `--check` verifica gli export senza toccare lo scanner.
  - **[O] Movimenti in `exDoShading`** (`FUN_004172a0`, `ev_aa393b68…`): `MotorBackward(h, 1, pos − 100)` cerca la posizione di casa, poi `MotorForward(h, 0, 100)` porta il carrello sulla striscia bianca, a 100 mezzi passi da casa. `MotorForward` usa `req 0x23` con 8 byte `[flag casa][passi u32 BE][velocità][0][0]`; `MotorBackward` usa `0x24` con 6 byte. Dopo la lettura del bianco, `MotorBackward` riporta indietro il carrello di quanto si è mosso durante la lettura (8948–9636 mezzi passi nei registri). Il chiave `.ini` `[Shading_Parm] FB_SoftwareShadingEnable` (default 0) attiva uno shading via software solo a 800/1600/3200 dpi.
  - `--white-offset N` (`lld_run.ps1 -WhiteOffset N`) invia quel `MotorForward(100)` come `100 + N`: le letture del nero e del bianco avvengono N mezzi passi più avanti, sul vetro. Serve per leggere un foglio bianco senza lo shading.
  - **[O] 10ª prova** (`captures/20261101-143423-lld-paper/`, `--white-offset 9310`, foglio A4 bianco sul vetro, coperchio chiuso): lo spostamento è applicato (`MotorForward` 9410). Il nero è tutto a 9. Il bianco (800 righe, sul foglio) dà **lo stesso risultato della striscia**: il 63 % destro è sempre a 8–9 e il 37 % sinistro è acceso solo in alcune righe, con lo stesso schema periodico.
    - **Esclusa** la causa "striscia di riferimento o posizione del carrello".
    - Restano l'ottica o il sensore/AFE, oppure una lampada che emette a impulsi non visibili alla telecamera.
    - Il confine fisso e lo schema che si ripete nel tempo fanno pensare all'elettronica più che a uno specchio sporco.
  - **[O] 11ª prova** (`captures/20261101-144426-lld-darklamp-paper/`, `-WhiteOffset 9310 -DarkLampOn`): foglio sul vetro, coperchio aperto, luce da tavolo sopra il foglio. Valori grezzi/16; il nero vale ~144.
    - **Lettura del nero** (lampada spenta da `0xFFB1`=`00`, modalità del bianco): profilo continuo a campana su tutta la riga, 147–184, **senza salto al pixel ~2600**. La luce esterna arriva al sensore anche nel 63 % destro.
    - **Lettura del bianco** (lampada accesa + luce esterna): 7 blocchi a sinistra a ~600–730, poi il blocco di transizione; a destra 147–184, cioè solo la luce esterna. Nel 63 % destro la lampada non aggiunge nulla.
    - **Conclusione:** sensore, AFE, specchi e lente funzionano su tutta la riga. Il buio a destra è **luce della lampada che manca durante le letture**, anche se a riposo la lampada si vede accesa per intero.
    - **Ipotesi:** pilotaggio della lampada diverso durante le letture. Prima del nero e del bianco il driver scrive `f0`=`00000800` e `f3`=`005300`/`005000`, mentre altrove scrive `80640000`/`001900` (`0x80` = abilitazione? `0x64` = 100 %?). Una CCFL invecchiata potrebbe accendersi solo in parte con impulsi brevi: questo spiegherebbe anche le righe accese a intermittenza. Da verificare forzando `f0`=`80640000` prima delle letture.
  - **[O] `f0`/`f3` NON riguardano la lampada** (ipotesi precedente smentita). `DownloadToDramByBulkOut` (`0x40cd10` → `DAT_00442ba8` = `FUN_0040d150`) invia `f0` (area della DRAM dello scanner) e `f3` (lunghezza in parole a 16 bit, 3 byte LE), poi i dati con un BULK OUT. Aree osservate:

    | `f0` | `f3` | Byte | Contenuto |
    |---|---|---|---|
    | `80640000` | `001900` | 12800 | curva del motore, prima di ogni lettura o movimento |
    | `00500100/0900`, `00600…`, `00700…` | `001000` | 8192 | gamma R/G/B (`exDownloadGamma` ×3) |
    | `00000800` | `005300` | 42496 | tabella di shading azzerata da `FUN_00428400`, con `ff40–45`=`ff` e `ff46–58`=`0` |
    | — | `000600` | 3072 | ? |

  - `--lamp-stay-on` (`lld_run.ps1 -LampStayOn`) forza i bit `0x0c` in ogni scrittura di `0xFFB1`: la lampada non viene mai spenta durante la calibrazione, come nella lettura di controllo `read01`.
  - **[O] 12ª prova — CAUSA TROVATA** (`captures/20261101-193352-lld-paper-lampon/`, `-WhiteOffset 9310 -LampStayOn`, foglio sul vetro, coperchio chiuso): lo strumento ha trasformato in `0c` le due scritture di spegnimento (`08`, poi `04`), quindi la lampada è rimasta accesa da `exOpenLamp` in poi.
    - **Bianco:** riga intera illuminata in **tutte** le 800 righe. Profilo G/256 su 20 blocchi: 181→253 al centro→180, ultimo blocco 25 (oltre il bordo). Nessun confine e nessuna riga buia.
    - **Nero:** ovviamente illuminato (149–253).
    - **Conclusione:** sensore, ottica e lampada funzionano. Il buio a destra e le righe intermittenti dipendono dallo **spegnimento e riaccensione della lampada** per la lettura del nero (`FUN_00428690` → `FUN_0040e8c0`/`FUN_004105a0`). Dopo la riaccensione il tubo non illumina correttamente la linea letta, nemmeno dopo 15 s (5ª prova). A riposo, o con la lampada mai spenta, va bene.
    - **Rimedio software:** non spegnere mai la lampada. Il nero va però ricavato in altro modo, per esempio con `[Calib_Parm] PixelDarkEnable=0` (nero = 0) oppure a lampada accesa con il guadagno AFE al minimo. Per ScanGear serve una DLL proxy `CNQL3203.DLL` che inoltri gli export e agganci `ctrl` dopo `exOpen`, come fa `lld_probe`. Per un driver proprio basta non spegnerla.
      - **DLL proxy** (`tools/lld_proxy/`):
        - `proxy.rs` + `proxy.def` + `proxy.rc`, compilati con `build.ps1`.
        - 69 export sono forwarder verso `CNQL3203_orig.dll`. `DoCalibration` invece è interno: per il piano (sorgente 0) sostituisce il puntatore `ctrl` (`DAT_00442b80`) con un hook che forza i bit `0x0c` nelle scritture su `0xFFB1`, solo durante la calibrazione.
        - La risorsa di versione "1, 0, 0, 6" serve per il controllo di `InitializeDriver` contro `[RunTime] DriverVersion`.
        - Il linker 14.51 rifiuta i forwarder in `/DEF` o `/EXPORT` (LNK2001) appena c'è un file oggetto. La tabella export si costruisce quindi prima con `lib.exe /DEF` e si linka il `.exp`.
        - `install.ps1` e `restore.ps1` (elevati) scambiano le DLL con verifica dello sha256 del vendor, installano `tools/CNQL3203.ini` (`PixelDarkEnable=0`, senza override di `[Shading_Parm]`) e mettono da parte `%TEMP%\CNQL3203.cal`.
        - Log: `C:\AC301 Debug\CNQL3203_proxy.log`.
        - **[O] Prova in ScanGear** (installato il 2026-11-01 19:46):
          - Il log riporta: hook su `ctrl` installato (originale `0x409ef0`); `DoCalibration(source=0, mode=3, dpi=67)`; le due scritture di spegnimento `08` e `04` su `0xFFB1` inviate come `0c`; esito 1.
          - Nuovo `CNQL3203.cal` di 244 byte.
          - L'anteprima di un foglio A4 è corretta su **tutta la larghezza**: problema risolto.
          - Pellicola (Color Negative Film, 3200 dpi, 4 fotogrammi): `DoCalibration(source=1, …)`, che il proxy lascia passare senza modifiche. Esito 1 e immagini corrette: l'illuminatore della pellicola non ha il difetto.
  - **[O] Video `20261101_144410.mp4`** (4K, 59,94 fps, 74 s): allineamento **video = probe + ~16,7 s** (lampada spenta da v31,6 a v42,2, riaccensione debole a v42,3). Durante la lettura del bianco (v42,8–46,9) la striscia di luce della lampada traspare dal foglio **per tutta la larghezza del foglio**. La lampada quindi emette lungo tutto il tubo, ma quella luce non arriva alla linea letta nel 63 % destro.
  - **[O] Geometria di `read01`** (lettura di controllo, `f0`=`80640000`): `cmd[12..13]`=692 e `cmd[16..17]`=14400, in unità di 1/3200": copre da 0,55 a 11,4 cm. Nello shading `cmd[16..17]`=28100 (22,3 cm) e il buio inizia a ~8,25 cm (pixel 2600/7025). In `read01` invece la luce continua oltre 8,25 cm (blocco 8,1–9,2 cm a 153/255), senza salti. **A parità di lampada e carrello, con `f0`=`80640000` la luce supera il confine, con `00000800` no**: un indizio a favore del pilotaggio della lampada rispetto a un disallineamento meccanico. In alternativa, lampada o riflettore allentati che vibrano con il motore: spiegherebbero le righe periodiche ma non questa differenza.
  - **[O] 8ª prova** (`captures/lld_run.txt`, `captures/20261101-134922-lld/`, `…-134954-lld-darklamp/`; lampada accesa 5 s prima, letture intere):
    - nero (60 righe) tutto a 8/256 in entrambe le corse, **anche con byte 7 = `0x45`**: il byte 7 non accende la lampada;
    - bianco (800 righe): il 63 % destro (dal pixel ~2600 di 7025, transizione in ~25 px) resta a 8 per tutte le righe; il 37 % sinistro (~120) è acceso solo in alcune righe, con uno schema periodico (~36 righe);
    - **anche la lettura di controllo prima dello shading** (`read01`, grigio 8 bit, 960 righe × 1800 px, 1,29 s; registri `f0`/`f3` normali, `80640000`/`001900`) ha la riga intera che si spegne: righe 0–320 accese, poi spegnimento con battimento di ~4,4 righe (~6 ms), buio ~250 righe (~0,3 s), riaccensione. Nella seconda corsa (lampada già calda) succede lo stesso alle righe 590–830;
    - quindi la luce che arriva al CCD **cala e si spegne a intermittenza indipendentemente dalla modalità di lettura** e dai comandi dello shading. Ipotesi principale: guasto hardware della sorgente luminosa (lampada, inverter o alimentazione). Lo sfarfallio a ~170 Hz e i buchi di 0,3 s possono sfuggire all'occhio.
  - **[O] 9ª prova** (`captures/20261101-141105-lld/`, `…-141137-lld-darklamp/`, coperchio aperto, l'utente filma alimentatore e lampada): risultato uguale. In `read01` il buio inizia alla riga ~590 in 3 corse su 4, con lo stesso battimento di ~4 righe. Nel bianco, il 63 % destro è sempre a 8 e il sinistro è acceso a tratti con periodo ~36 righe.
  - **[?] Ipotesi alternativa:** la ripetibilità fra le corse (stessa riga, stesso schema) non quadra con uno sfarfallio elettrico, che sarebbe casuale rispetto all'inizio della lettura. Quadra invece con **il carrello che legge vicino al bordo della striscia di riferimento bianca**:
    - il carrello si muove durante la lettura e oscilla a ogni passo del motore, da cui il battimento di ~4 righe;
    - se il bordo della zona bianca è obliquo (o il carrello è storto), il confine lungo la riga dipende dalla posizione: ~60 % nella 3ª prova, ~37 % nella 6ª–9ª;
    - è coerente con i popup "Not at home position! Miss 107/109 half step";
    - spiega anche perché a occhio la lampada sembra sempre accesa tutta.
    Da verificare: posizione di riposo del carrello, sensore di home, stato della striscia bianca (sporca, coperta o danneggiata).
  - **[O] Video dell'utente** (`20261101_141201.mp4`, 17,9 s a 30 fps; fotogrammi estratti con l'ffmpeg di Blender 5.2):
    - la lampada si accende a ~0,4 s ed è accesa per tutta la lunghezza fino alla fine; la luminosità sale piano (riscaldamento), senza cali visibili;
    - il display dell'alimentatore segna sempre 12,0 V (le cifre mancanti in alcuni fotogrammi sono dovute al multiplexing del display);
    - il carrello resta fermo fino a ~17 s, poi si muove.
    - **[?]** Il video non si allinea con il registro della calibrazione: non si vede lo spegnimento comandato di ~3 s (`0xFFB1` = `00` da 11,3 a 14,2 s), né i movimenti del carrello. Probabilmente riprende un altro momento: secondo l'orologio del telefono inizia a 14:12:01, circa 24 s dopo l'avvio della seconda corsa. Serve una ripresa che parta prima del "Sì" UAC (`lld_run.ps1 -Single`).
  - **[O] Video `20261101_141114.mp4`** (4K, 59,94 fps, 33 s; ha ripreso la prima corsa della 9ª prova):
    - la lampada è spenta da 2,34 a 5,27 s di video, cioè 2,93 s, come lo spegnimento registrato (`0xFFB1` da 11,274 a 14,193 s). Ne risulta l'allineamento **video = probe − 8,94 s**;
    - durante la lettura del bianco (probe 14,2–18,3 s) il carrello è a casa, con la lampada nascosta sotto il bordo della cornice. Il bagliore lungo il bordo del vetro c'è per tutta la lunghezza ed è stabile; a 24,9 s il carrello esce e la lampada si vede accesa per intero;
    - **conclusione:** la lampada si accende e si spegne come comandato ed è accesa per tutta la lunghezza mentre il sensore vede luce solo nel 37 %. Il guasto è a valle della lampada: striscia di riferimento o posizione del carrello, ottica (specchi, lente) oppure CCD/AFE;
    - l'anteprima arriva già corretta dallo shading hardware (~240), quindi da `10-whitelines.pcap` non si vede il segnale grezzo della parte destra su un documento.
- **[?]** Altre possibili cause: modalità di lettura `0x30` configurata male (lampada o tempi del CCD), oppure carrello fuori posizione (popup di debug "Not at home position! Miss 1 half step!" da `DumpMotorStepLogFile=1`). Non esiste un file `.cal` persistente: alla riapertura di ScanGear la calibrazione viene rifatta.
- **[I]** Comandi nuovi: `0x29`/`0x2A` scrittura/lettura (registro a 4 byte?), `0x30` avvio lettura a 16 bit (37 byte di parametri), `0x31` avvio lettura della carta di riferimento a 8 bit, `0x70` fine lettura. `0xFF40–0xFF58` sono probabilmente parametri dello shading.
  - **Aggiornamento (2/11/2026):** il blocco di `0x30` è di 36 byte. Il 37° è un byte non inizializzato che il driver aggiunge a ogni scrittura vendor. Campi, formato dei dati e sfasamento delle linee sono descritti in [protocollo-scansione.md](protocollo-scansione.md).

## Apertura e inizializzazione — `FUN_0041d180` (`ev_4c5ef57b…`)

1. Legge `CNQL3203.ini`: `[VendorCommand] BulkOnly`, `[Debug] DumpMessage / DumpLogFile / DumpMotorStepLogFile`, `[DoubleY_Mode] SoftwareDoubleStagger`.
2. Apre `\\.\usbscanN`.
3. ASIC `0xFFE3`: lettura, poi `(v & ~0x02) | 0x01`, poi scrittura.
4. ASIC `0xFFE2`, bit 7:
   - **0**: caricamento del firmware (`FUN_0041b1d0`);
   - **1**: legge la versione (`req 0x80`). Se è diversa da `"0025"`, `FUN_00425d00` e poi di nuovo il firmware.
5. AFE: offset `0x20/0x21/0x22 = 0x60`, guadagno `0x28/0x29/0x2A = 0x4B`. **[I]** Corrisponde alla mappa Wolfson WM8196/WM8199.
6. ASIC `0xFFB0`, `0xFFB1`, `0xFFBF`: sequenza di bit (bit 1, 2, 3).

## Firmware — `FUN_0041b1d0`, `FUN_00425850`, `FUN_00425b00`

- **[O]** Il firmware esterno `CNQF3203.bin` (accanto alla DLL) ha la priorità. In alternativa si usa la risorsa PE `BINARY_FILES/IDR_FIRMWARE` (lingua 1028 = zh-TW).
- **[O]** Coda di 8 byte: `u32 LE 0x55AA2356` + versione ASCII `"0025"`. Viene riempito a multipli di 512 byte e inviato da `FUN_00425780`.
- **[O]** Dopo il caricamento: lettura ASIC `0xFDF6` = tempo di riscaldamento della boot ROM.
- Estratto in `vendor/extracted/firmware/CNQF3203_0025.bin`: 41915 byte, sha256 `efac3239…d783`.
- **[O]** Vettori 8051 validi (`LJMP`): reset `0x9A1D`, INT0 `0xA264`, T0 `0x8B45`, INT1 `0x2C9D`.
- **[I]** Il controller è un ASIC USB 2.0 con **core 8051**, boot ROM, registri in XDATA a `0xFDxx–0xFFxx` e firmware in RAM.

## Debug integrato

**[O]** Il driver scrive log dettagliati ("`** LLD: …`") se `CNQL3203.ini` contiene `[Debug] DumpLogFile=1`. Utile quando faremo girare il driver originale.

## Domande aperte

- [ ] Mappatura sul bus di `IOCTL_READ/WRITE_REGISTERS` (`bRequest`, `wValue`, `wIndex`) → cattura USBPcap.
- [ ] Protocollo di `FUN_00425780` (caricamento firmware) e di `bulk_out`/`bulk_in` (`FUN_0040d150`/`FUN_0040d3f0`).
- [ ] Sequenze di registri: `exInitializeScanner`, `SetScanParameter`, `StartScan`, `ReadScan`, motore (`MotorForward`, `ReturnCarriageHome`), lampada e unità trasparenti (`SetTPUMode`, `exOpenLamp`).
- [ ] Calibrazione: `DoCalibration`, `exDoShading`, `exReadOneLineForCCDCal`.
- [ ] Identità dell'ASIC (foto della scheda).
- [ ] Ruolo dei file `.DAT`.
