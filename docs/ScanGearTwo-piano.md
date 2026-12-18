# ScanGearTwo — piano

Nuovo software per il CanoScan 4200F (USB `04a9:221b`) che sostituisce ScanGear CS e il driver Canon.

## Requisiti

- App moderna, sia nell'aspetto che nel modo di lavorare.
- Modalità:
  - scansione classica e fotocopia;
  - diapositive;
  - negativi.
- AI per compensare i limiti dello scanner, soprattutto la risoluzione.
- Compatibile con Windows 7, 10 e 11.
- Un unico driver che parla con lo scanner. Il programma imposta la calibrazione e l'AI la migliora.

## Vincoli da tenere presenti

### Windows 7

Windows 7 esclude buona parte degli strumenti moderni:
- **.NET 8/9/10:** non supportano Windows 7.
- **WinUI 3 e WebView2:** non funzionano su Windows 7, quindi niente app con interfaccia web.
- **DirectML:** non funziona su Windows 7.

**Scelta proposta: C# su .NET Framework 4.8 con WPF.**
- Gira su Windows 7 SP1, 10 e 11 senza installare altro: su 10 e 11 il .NET Framework 4.8 è già incluso.
- L'aspetto moderno (stile Fluent, tema chiaro e scuro) si ottiene con una libreria di stili WPF.
- Si compila con il Visual Studio già installato.

**Per l'AI su Windows 7** serve un motore che giri anche lì:
- ONNX Runtime in versione CPU (quale versione supporta ancora Windows 7 è **da verificare**);
- oppure ncnn con Vulkan, come Real-ESRGAN-ncnn-vulkan.

Su 10 e 11 si può usare la GPU.

### Lo scanner

- **Sensore:** CCD a 6 linee, 3200 dpi ottici in orizzontale e 6400 in verticale (passi del motore), 48 bit.
- **Pellicola:** illuminatore nel coperchio, guida per strisce 35 mm e per diapositive.
- **Polvere:** non c'è un canale infrarosso, quindi la rimozione della polvere tipo "FARE/ICE" non è possibile in hardware. L'AI può solo riconoscere polvere e graffi dall'immagine.
- **Firmware:** il controller è un ASIC USB 2.0 con core 8051. **A ogni accensione** bisogna caricargli in RAM il firmware Canon (`CNQF3203.bin`, 41 915 byte).

### Cosa può fare davvero l'AI sulla risoluzione

La super-risoluzione rende l'immagine più nitida e pulita, ma **inventa** dettagli plausibili: non recupera quelli che l'ottica non ha visto. Per un archivio fotografico conviene salvare sempre anche l'originale.

Tecniche *non* AI che migliorano davvero la qualità, e che il driver proprio rende possibili:
- **Multi-campionamento:** più letture della stessa riga, mediate. Meno rumore.
- **Multi-esposizione per la pellicola:** due passate con tempi diversi. Più gamma dinamica nelle ombre dei negativi e delle diapositive.
- **6400 dpi verticali reali:** si sfruttano i mezzi passi del motore.
- **Calibrazione accurata:** shading con molte righe e scarto degli errori, profilo colore ICC da un target IT8.

### Firmware e file Canon

- Il firmware e le tabelle Canon non si possono ridistribuire.
- ScanGearTwo li estrae, al primo avvio, dal pacchetto driver ufficiale che l'utente scarica dal sito Canon (`4200fvst648620a_64*.exe`). È lo stesso procedimento con cui li abbiamo estratti noi in `vendor/extracted`.
- Il codice di ScanGearTwo deve essere tutto nostro: dal driver Canon si ricavano solo informazioni sul protocollo, mai codice copiato.

### Driver USB e firma

Per non scrivere un driver kernel, lo scanner viene associato a **WinUSB**, il driver USB generico di Microsoft.
- Su Windows 7 si usa il suo co-installer.
- Tutto il protocollo (registri, motore, lampade, letture) sta in una libreria nostra in modalità utente. È il "driver unico".

L'associazione a WinUSB richiede un INF con un catalogo firmato. Ci sono due strade:
- **Certificato creato sul PC al momento dell'installazione,** come fa Zadig (libwdi). Funziona da 7 a 11, ma non con Smart App Control attivo.
- **Firma con un certificato a pagamento.** Serve comunque per installer, app e libreria se si vuole Smart App Control attivo. In più, secondo la documentazione Microsoft, gli INF che usano WinUSB vanno firmati tramite il programma hardware Microsoft (**da verificare**).

## Architettura

| Modulo | Compito |
|---|---|
| `ScanGearTwo.Usb` | Trasporto WinUSB: controlli vendor, bulk IN `0x81` e OUT `0x02`, interrupt `0x83`. |
| `ScanGearTwo.Device` | Protocollo: firmware, registri ASIC (`0xFDxx–0xFFxx`), AFE (Wolfson WM8196/8199), motore, lampade del piano e della pellicola, comandi di lettura, ricomposizione delle 6 linee del CCD. |
| `ScanGearTwo.Calibration` | Riscaldamento lampada, guadagno e offset AFE, letture del nero e del bianco **con la lampada sempre accesa** (il difetto trovato), shading **in software** sui dati a 16 bit (decisione 4), profili salvati per modalità e risoluzione, profili ICC. |
| `ScanGearTwo.Imaging` | Pipeline a 16 bit lineari: colore, livelli automatici, inversione dei negativi con rimozione della maschera arancione, raddrizzamento, ritaglio. |
| `ScanGearTwo.AI` | Modelli ONNX o ncnn: super-risoluzione, riduzione di rumore e grana, polvere e graffi, ripristino del colore sbiadito, riconoscimento dei fotogrammi, OCR per i documenti. |
| `ScanGearTwo.App` | Interfaccia WPF. Modalità Documento, Foto, Fotocopia, Diapositive e Negativi. Anteprima, selezione di più fotogrammi, scansione in serie. Salvataggio in TIFF 16 bit, PNG, JPEG e PDF. Stampa per la fotocopia. |
| *(dopo)* sorgente TWAIN/WIA | Per usare lo scanner anche da altri programmi. |

### Libreria del driver (fase 2)

Sorgenti in `src/`, progetti SDK con destinazione `net48` e piattaforma x64.

- **`ScanGearTwo.Usb`** trasporta i byte così come vanno sul filo, senza conoscere il protocollo.
  - Interfaccia `IScannerTransport` con quattro operazioni: controllo in scrittura, controllo in lettura, bulk OUT `0x02`, bulk IN `0x81`.
  - `UsbscanTransport` usa `\\.\usbscanN` con gli stessi IOCTL del driver Canon (`IOCTL_WRITE_REGISTERS` / `IOCTL_READ_REGISTERS`, struttura `IO_BLOCK` da 24 byte). `usbscan.sys` sceglie da solo `bRequest`: `0x0C` per 1 byte, `0x04` altrimenti.
  - `WinUsbTransport` riproduce lo stesso filo con WinUSB: `bmRequestType` `0x40`/`0xC0`, `wValue` = comando, `wIndex` = indice, la stessa regola per `bRequest`, pipe `0x02` e `0x81`. Trova lo scanner con l'interfaccia `GUID_DEVINTERFACE_USB_DEVICE`, che il hub registra per ogni dispositivo qualunque sia il driver, filtrando per VID/PID. Con il driver Canon `WinUsb_Initialize` fallisce.
  - `OverlappedTransport` raccoglie la parte comune: richieste overlapped con timeout, annullamento e attesa prima di liberare i buffer, coda di letture bulk (`BulkReadStream`).
  - `Scanner.Open()` usa WinUSB se è il driver dello scanner, altrimenti usbscan; `sg2 --winusb` / `--usbscan` forzano la scelta.
- **`ScanGearTwo.Device`** conosce il protocollo: comandi vendor, registri, AFE, DRAM, firmware, inizializzazione e lampade. Poi il motore, il blocco `0x30`, la lettura e la ricomposizione delle righe.
  - Ogni scrittura vendor porta un byte `00` in più in coda, come fa il driver Canon. Lo aggiunge questo livello, non il trasporto.
  - L'attesa sullo stato `0x40` precede solo i comandi che la richiedono (`0x23`, `0x24`, `0x2B`/`0x2C` indice 0 e 8, `0x71`, `0xB0`, `0xD0`, `0xF0`, `0xF3`, `0xF4`). Le letture e scritture dei registri (`0xE0`/`0xE1`) e `0x2B`/`0x2C` indice 1 e 6 non aspettano.
  - Il firmware e le tabelle Canon si leggono a ogni avvio dalla DLL o dal pacchetto Canon, mai copiati nei nostri file.
- **`ScanGearTwo.Cli`** è il programma a riga di comando per le prove: `info` (sola lettura), poi `init` e `scan`.

**Prime prove (2/11/2026), via usbscan con l'INF Canon installato:**
- `\\.\usbscan0` si apre anche con il servizio stisvc attivo, purché nessun programma stia usando lo scanner. Non serve UAC.
- `sg2 fw`: il firmware letto dalla risorsa della DLL è identico al file `CNQF3203.bin` (versione `0025`, 41 915 byte, 41 984 dopo il riempimento, pari al `0xF3` = `0x5200` parole della cattura).
- `sg2 info` e `sg2 init` funzionano. Con il firmware già attivo, `init` produce la stessa sequenza del driver Canon: per esempio `0xFFED` letto `7D` e scritto `01`.
- Il byte che Canon aggiunge in coda alle scritture non è sempre `00`: è quello che c'è nel suo buffer (a volte `01`). Lo scanner lo ignora.
- **Caricamento del firmware** (`sg2 init --force`, come fa Canon quando la versione non coincide: `0xB0` a firmware attivo, poi caricamento): scrittura in DRAM, rilettura identica, avvio con `0xB0`, correzione della variabile 1 e versione `0025`. Funziona.
- **Lettura della DRAM:** si fa a blocchi da 512 byte. Con 32 byte lo scanner non risponde e usbscan annulla la richiesta dopo circa 2 minuti.
- **`0xB0` a firmware attivo** non torna alla boot ROM: riavvia il firmware già in DRAM (`0xFFE2` scende a `00` e torna `BF` in pochi millisecondi). Quindi `--force` carica il firmware attraverso il firmware stesso.
- **stisvc riparte da solo** quando lo scanner si ricollega, anche se è stato fermato: ha un trigger sull'arrivo dell'interfaccia dei dispositivi di acquisizione immagini. Il driver Canon allora inizializza subito lo scanner: carica il firmware e accende la lampada. Per una prova a freddo il servizio va disattivato (`start= disabled`) e poi rimesso automatico.
- **Caricamento a freddo, attraverso la boot ROM** (stisvc disattivato, alimentatore staccato per 10 s): funziona. `0xFFEF` e `0xFFB4` all'accensione valgono `00` e `0B`, come nella cattura Canon. `0xFDF6` = 4, quindi la variabile 1 passa da `FF` a `FB` (4/0,96 = 4,17, troncato a 4). I registri a freddo sono in `captures/regs-cold.txt`, la traccia in `captures/sg2-init-cold.txt`.
- **Stato difettoso** (al primo spegnimento, che era comunque completo): boot ROM con `0xFFEF`/`0xFFB4` già a `20`/`2B`. Ogni caricamento falliva la verifica, perché in DRAM ogni parola dispari tornava uguale alla pari precedente (`029a 029a a264 a264…`). Rimettere `0xFFEF` e `0xFFB4` ai valori di accensione non è servito.
  - **Causa probabile:** il driver Canon, avviato da stisvc, stava inizializzando lo scanner mentre i controlli `sg2 info` lo leggevano ogni secondo. La sua sequenza si è interrotta a metà.
  - **Registri diversi dallo stato a freddo** (`captures/regs-usbreset.txt`):
    - `0xFFE8–EA` e `0xFF9F`: contatore e lunghezza delle mie letture DRAM, effetti collaterali;
    - `0xFFB4`/`0xFFEF`: scritti dal nostro `init`;
    - **candidati:** `0xFFB5` = `0C`, `0xFFC3` = `02`, `0xFFE1` = `40`.
  - **Conseguenze:** con WinUSB il driver Canon non c'è più, quindi lo stato non dovrebbe ripetersi. Con il trasporto usbscan non bisogna usare lo scanner mentre stisvc lo sta inizializzando.
  - **Per renderlo robusto:** a freddo, scrivere un candidato alla volta e rifare caricamento e verifica. Se la verifica fallisce, il registro è trovato e `Initialize` può rimetterlo a 0.

**Prima lettura dal piano** (`sg2 scan`, 67 dpi, RGB 16 bit, byte 6 = 0, stessa sequenza dell'anteprima Canon):
- **Tabelle del motore:** il generatore in C# (`MotorTable`) dà tabelle identiche byte per byte a `tools/motor_curve.py` in 10 casi, compresi il movimento e l'anteprima.
- **Ritorno a casa:** il carrello non torna da solo dopo `0x70`. Come Canon, si manda una tabella di ritorno (lettura a 1600 dpi, passo 1, 3,0 ms, `int` 16, `d8` 24, identica alla cattura 04) e poi `0x24 00 <posizione u32 BE> 01`, cioè indietro della posizione corrente.
- **Dati:** arrivano tutti, 785 righe da 3420 byte, a 1,23 MB/s costanti (un blocco da 64 KB ogni 53 ms). Il bus USB è Hi-Speed: le letture della DRAM vanno a circa 11 MB/s.
- **Righe sbagliate:** ogni tanto lo scanner perde **esattamente 512 byte** (un pacchetto), sempre all'inizio di una riga. Da lì in poi i piani sono sfasati.
  - Succede con 8 e 16 bit, con modo `F3` ed `E3`, con richieste da 64 KB o da 1 MB, con 1 o 4 richieste in coda.
  - Il periodo è di **0,51 s** in tempo, non in righe: circa 182 righe a 2,81 ms per riga, circa 91 righe con `a` = 1. È il periodo con cui il driver Canon di stisvc interroga lo scanner (`0x40`, `0xFFE2`, `0x2D`) per i tasti.
  - **Causa:** le richieste di controllo di stisvc arrivano mentre lo scanner trasmette, e ogni tanto lo scanner perde un pacchetto.
  - **Rimedio:** con il trasporto usbscan bisogna fermare stisvc durante la lettura. Con WinUSB il driver Canon non c'è più.
  - **Conferma (2/11/2026):** con stisvc fermato, tre letture a piena pagina (due `E3`, una `F3`) hanno **zero pacchetti persi** (`sg2-nosti-*.raw`).
- **Con byte 7 = `E3`** la pagina viene giusta per intero (`captures/sg2-nosti-e3a.png`): quaderno a quadretti, foglio di istruzioni e portapellicole. I colori sono giallastri perché manca ancora lo shading.
- **Striscia bianca (prime prove dello shading, 2/11/2026):** lettura con byte 7 = `45` dopo `0x23` di 100 mezzi passi, come Canon.
  - Con `C5` (bit `0x80`) il carrello va alla posizione di partenza (1684) e legge il vetro: il bit `0x80` porta all'area di scansione.
  - Con `45`: 20 righe stabilissime (G 17 800 ± 20), colonne identiche a quelle della scansione a 67 dpi (correlazione massima a scarto 0). Anche con i bit del motore a 0 il carrello avanza durante la lettura (da 100 a 772).
  - Le colonne 543–567 sono riempimento oltre il sensore, a valore costante (R/G/B ≈ 1610/1760/1645). I pixel più scuri della scansione scendono sotto, quindi non sono il nero vero.
  - **Corsa del carrello:** con 1,4 ms a 67 dpi nessuna voce della curva A raggiunge la velocità di lettura. La tabella ricade sui valori di default (`02FF … 05FF`), il motore si blocca mentre il contatore arriva a 33 434, e il ritorno a casa spinge il carrello contro il fermo (rumori). Sotto circa 2,5 ms la velocità non è raggiungibile. Ora `MotorTable.ScanSpeedReachable` blocca la lettura prima di mandare qualunque comando.
  - Dopo l'incidente le letture "ferme" davano R scuro e irregolare e G/B al 70 %. **Non è la lampada:** in quelle letture tutte le righe sono identiche e la posizione finale varia (512–956). La riga rossa del CCD, la più avanti, finisce oltre il bordo della striscia, che non è dritto.
- **Mappa da casa al vetro** (`sg2 scan --startpos 100 --height 2400 --exposure 5.6`, posizione di partenza `0x29` temporanea e poi ripristinata; quella salvata era Y 349, X 2661):
  - righe 0–11 (da circa 100 a circa 650 mezzi passi): la striscia bianca, uniforme in larghezza, con un calo del 7 % lungo Y;
  - righe 12–14: il bordo della striscia, con i colori che si spengono uno dopo l'altro (B, G, R);
  - righe 14–19: una fascia nera (cornice), circa 2000 con la lampada accesa;
  - poi il vetro. La carta è più scura della striscia a parità di lettura, ma dopo lo shading risulta circa l'8 % più chiara.
- **Nero a lampada accesa:**
  - estrapolare a esposizione zero da due esposizioni non funziona: da 2,8 a 5,6 ms il segnale cresce di 2,5–2,9 volte, non di 2;
  - con X = 0 le prime colonne sono scure quanto quelle di riempimento oltre il sensore;
  - i pixel dell'immagine non scendono sotto quel livello se non per rumore, quindi il riempimento è il nero. Va misurato in ogni lettura, perché nel corso della giornata è salito di circa 150.
- **Shading software, prima versione** (`ShadingReference`, `Scanner.ReadWhiteStrip`):
  - prima di ogni scansione legge 12 righe di striscia con le stesse impostazioni (posizione di partenza Y = 100);
  - bianco = media per pixel delle righe dalla 2 in poi, scartando il quinto più alto e il più basso;
  - nero = mediana delle colonne di riempimento (543–567 a 67 dpi), per canale, misurato sia nella striscia sia nella scansione;
  - le colonne senza bianco utile (oltre la fine della striscia, 518–542) restano a 0;
  - obiettivo per la striscia: metà della scala (32 768). Il coperchio esce allo stesso livello; la carta bianca va da 1,6 a 1,9 volte la striscia (99,9° percentile), fino a 2,2 nel blu, probabilmente per gli sbiancanti ottici. Con questo obiettivo i campioni saturi sono lo 0,1 %;
  - `sg2 shade` rifà la correzione su file salvati.
- **Risultato** (`captures/sg2-shading-e3a.png`, scansione del mattino senza stisvc più bianco nuovo): bianco neutro (coperchio R/G/B entro l'1 %) e uniforme fra centro e bordo destro, nessuna dominante gialla.
  - **Scansione completa con shading, stisvc fermato** (`captures/sg2-shading-full.*`): nessuna perdita, né nella striscia né nella scansione. Coperchio neutro e uniforme: R/G/B 53 088/52 729/51 899 al centro, 52 767/52 710/52 235 al bordo destro (con obiettivo 52 000). Il nero della scansione (1763/1959/1802) è più alto di 60–90 rispetto a quello della striscia letta pochi secondi prima: per questo si misura in ogni lettura.
  - Le scansioni fatte con stisvc attivo perdono pacchetti già nelle prime 100 righe, più di quante ne trovi `losses.py`: per le prove serve fermare stisvc, o WinUSB.
- **Altre risoluzioni, fino a 800 dpi** (`FlatbedMode`, `sg2 scan --dpi 200|400|800`):
  - parametri per dpi: riga dell'esposizione 9 / 11 / 12 / 13, sfasamento dei colori d = 1 / 3 / 6 / 12 con 2·d righe in più, corrente del motore 3 a 67 dpi e 2 sopra, esposizione di default 2,8 / 2,5 ms, byte 7 = `E3` (il bit `0x80` fa andare lo scanner da solo alla posizione di partenza), bit del motore dal passo della riga;
  - la tabella del motore della pellicola a 400 dpi (cattura 12) esce identica: `000F 009F 009F 009F 05FF`;
  - prove su 1 pollice a larghezza intera, con stisvc attivo: 200 dpi (206 righe, 0,8 s) e 400 dpi (412 righe, 1,3 s) senza perdite, nitide, colori allineati; 800 dpi (824 righe, 33,6 MB in 2,4 s, 14 MB/s) con una perdita alla riga 121;
  - **pagine intere con stisvc fermato:**
    - 400 dpi: 4692 righe, 95,8 MB in 12,0 s;
    - 800 dpi: 9384 righe, 383 MB in 23,8 s (16 MB/s, al massimo 6,7 ms fra un blocco e l'altro), 42 s in tutto;
    - nessuna perdita in entrambe, sempre al ritmo dello scanner (2,5 ms per riga), senza tornare indietro;
    - immagini nitide, senza frange di colore, coperchio grigio neutro uniforme (`captures/sg2-800-crop-a.png`, `-b.png`);
  - ~~[?] A 67 dpi la carta arrivava a 1,6–1,9 volte la striscia, contro 1,28 a 400 e 800.~~ Risolto: a 67 dpi la striscia non veniva letta affatto. Vedi sotto, "Bianco a 67 dpi".
  - colonne di riempimento oltre il sensore: 543–567 a 67 dpi, 1617–1679 a 200, 3235–3351 a 400, 6469–6703 a 800. Dopo ci sono campioni spuri (2 a 67 dpi, circa 100 a 800), scuri o chiari. Il nero è quindi la serie più lunga di colonne piatte, e tutte le colonne dal riempimento in poi sono a 0;
  - a 200 dpi e oltre l'immagine comincia prima che a 67: si vedono la fine della striscia e la fascia nera. Era la posizione di partenza di accensione (Y 349, X 2661): vedi sotto, "Posizione di partenza".
- **1600 e 3200 dpi** (`sg2 scan --dpi 1600|3200`), come Canon nella cattura 12 (t = 787,8 s):
  - prima della lettura: legge `0x2A`, corrente del motore 3, tabella di movimento, `0x23 01 <partenza Y + Y u32 BE> 01 012C` (assoluto, velocità ×1, accelerazione 300), corrente 2; poi la tabella di lettura e `0x30` con byte 7 = `0x63` (senza `0x80`, il carrello legge dove si trova) e Y = 0 nel blocco;
  - passo del motore 2 (bit del motore 6): in `FUN_0040b5f0` Canon sovrascrive la tabella delle esposizioni con `MotorSpeedMode1600dpi` / `3200dpi`, entrambi 2 di default;
  - righe dell'esposizione 14 / 15, esposizione 5,0 / 8,9 ms, registro AFE 3 = `0x18` / `0x1C`;
  - a 3200 dpi la tabella del motore (`000F 009F 009F 009F 05FF`, timer 928) e il blocco `0x30` coincidono con quelli di Canon, a parte byte 6 (0, niente shading hardware) e 16 bit;
  - righe in più: 48 a 1600 dpi, 96 + 6 a 3200;
  - **prove con stisvc fermato, larghezza intera:** 1600 dpi su 1 pollice (1648 righe, 134 MB in 8,5 s) e 3200 dpi su mezzo pollice (1702 righe, 278 MB in 15,5 s, 18 MB/s), nessuna perdita. Colori misurati sui dati: G a +24 / +48 righe dal B, R a +48 / +94–96, come previsto. Nessuno sfasamento pari/dispari a 1600;
  - **pari/dispari a 3200:** sono i pixel nelle colonne pari *del piano* (partenza X + X + x) a venire 6 righe dopo. Con la partenza X = 2661 (dispari) nella nostra lettura sono quindi i pixel dispari; nella cattura Canon, con X = 318, erano i pari. Con la parità giusta l'immagine è nitida, con quella sbagliata compare una pettinatura evidente (`captures/sg2-3200-half.png`). `RawScan.StaggerPhase` porta questa parità, `sg2 shade --fase`;
  - **nero a 3200:** le due file del CCD hanno neri diversi (R 856 / 1295, G 631 / 1301, B 866 / 1366, pari / dispari), quindi lo shading misura il nero per canale e per parità. Nero della scansione entro 15 da quello della striscia;
  - colonne di riempimento: 12 940–13 439 a 1600, 25 879–26 895 a 3200; dopo, circa 1100 campioni spuri a 3200; colonne valide 12 832 / 25 659 (8,02″);
  - con stisvc attivo la prova a 3200 dpi ha perso 7 pacchetti su 902 righe: il nero della scansione esce sbagliato (circa 2200–2700).
- **Posizione di partenza** (`Scanner.DefaultStartY/X`, `sg2 startpos --misura`):
  - all'accensione lo scanner tiene Y 349, X 2661. Canon la riscrive a ogni sessione con `0x29`; noi non lo facevamo. Così le letture partivano dalla striscia bianca e circa 0,7″ a destra del bordo del vetro;
  - **coordinate, misurate a 800 dpi:**
    - Y: con il bit `0x80` la lettura parte da partenza + Y, la stessa posizione assoluta di `0x23`. Fanno eccezione i bersagli sotto ~280, dove la lettura parte comunque da ~280;
    - X: la finestra si sposta di partenza X + X, in modo lineare fra 400 e 2661. X = 0 vale come ~1024, probabilmente "non impostata";
    - il bit `0x20` (SSBackTrace) non cambia la Y;
  - **geometria del piano:** la striscia bianca finisce a Y 1312 (mediana su 4000 colonne). Poi vengono la fascia nera, il bordo del vetro a ~1580–1680 e il vetro da ~1680. Il sensore finisce a X assoluto ≈ 28 500, e dopo ci sono ~1000 colonne di riempimento;
  - ScanGearTwo scrive **Y 1682, X 318** (i valori trovati da Canon su questo scanner, `FB_Stagger_StartPos` del `.cal`) a ogni avvio. La scansione parte all'angolo del vetro, con circa 3 mm di cornice a sinistra e meno di 1 mm in alto (`captures/sg2-corner-400.png`). `sg2 startpos --misura` verifica la Y: fine della striscia + 370 = 1682;
  - **[?] la ricerca del bordo di Canon (`FUN_00408bb0`) non torna con le nostre letture:** nella sua immagine (cattura 12, prime 72 righe) le colonne 0–41 sono scure e lì trova X 168; nelle nostre, con partenza 0, non c'è nessuna zona scura. Trova anche Y 1052, dove noi vediamo ancora la striscia. Il risultato finale (1682 / 318) è comunque giusto anche per noi; la differenza viene forse dalla lettura in grigio 8 bit;
  - **nero:** da X 318 le colonne di riempimento cadono oltre gli 8,5″. La lettura va quindi oltre l'area chiesta, fino a ~600 unità dopo la fine del sensore (lo scanner accetta finestre fino a 9″), e l'immagine viene ritagliata. A 3200 dpi però lo scanner manda al massimo ~27 216 pixel per riga a 16 bit (con 28 672 i piani escono sfalsati). Lì il nero viene da una lettura a parte delle sole colonne di riempimento (`Scanner.ReadPaddingBlack`), per la striscia e dopo la scansione, con la stessa parità di colonna;
  - prove: 400 dpi, 1 pollice, nessuna perdita, nero della scansione uguale a quello della striscia. con stisvc fermato, 3200 dpi su mezzo pollice (1702 righe, 278 MB in 15,8 s) e 1600 dpi su 1 pollice (1648 righe in 8,8 s, lettura allargata a 14 392 px), nessuna perdita. Nero della scansione entro 5 da quello della striscia, sia con il nero a parte a 3200 sia con le colonne di riempimento a 1600. Angolo del vetro nitido e uniforme (`captures/sg2-corner-3200.png`, `sg2-corner-1600.png`).
- **Pagina intera a 1600 e 3200 dpi, lettura su disco** (2/11/2026):
  - a 3200 dpi la pagina intera è 37 542 righe × 163 296 byte = 6,1 GB: non sta in un array .NET (massimo 2 GB). Ora:
    - `IScannerTransport.BulkReadStream` tiene 4 richieste da 64 KB in coda e passa ogni blocco al chiamante, che lo copia in memoria (letture piccole) o lo accoda per il disco (`ReadFlatbed(…, rawPath)`, `QueuedFileWriter`);
    - `RawScan.ForEachLine` rilegge il file a gruppi di righe; nero e controllo dello sfasamento si misurano in un passaggio, poi shading (`ShadingReference.LineCorrector`) e ricomposizione dei colori (`LineAssembler.AssembleRows`, con in memoria solo le ultime 2·d + s + 1 righe) vanno riga per riga;
    - TIFF a strisce di 16 righe, BigTIFF oltre i 4 GB (`TiffWriter`); anteprima PNG ridotta a ~400 dpi (`PreviewImage`);
    - con i dati salvati a 67 e 400 dpi i pixel sono identici a quelli del vecchio codice in memoria;
  - **1600 dpi, stisvc fermato** (`captures/sg2-full-1600`): 18 768 righe, 1,62 GB in 94 s, nessuna perdita, TIFF 13 608 × 18 720 (1,5 GB) in 18 s. Pagina nitida, colori giusti;
  - **3200 dpi, prima prova** (`sg2-full-3200`): 6,1 GB in 373 s, nessuna perdita, ma 6 pause di ~6 s. Ognuna segue di poco un blocco della scrittura su disco (50–1350 ms, Windows che svuota la cache): il buffer dello scanner (~1,5 MB a 3200 dpi, meno di 0,1 s) si riempie, lo scanner si ferma, torna indietro e riparte. Ogni ripartenza lascia una cucitura lieve 53 righe prima (differenza fra righe 1,2–2,8 volte la normale);
  - **rimedio:** la lettura non scrive più direttamente su disco. Un thread scrive da una coda che tiene fino a 256 MB (14 s a 3200 dpi). `sg2 scan` segnala le pause oltre 1 s fra due blocchi;
  - **3200 dpi, seconda prova** (`sg2-full-3200b`): 6,1 GB in 335 s, al ritmo dello scanner (8,9 ms per riga), al massimo 23 ms fra due blocchi, nessuna pausa e nessuna cucitura. BigTIFF 27 216 × 37 440 (6,1 GB) in 60 s. Si vedono i retini di stampa; nessuna pettinatura pari/dispari;
  - a 3200 dpi lo sfasamento dei pacchetti non è controllato: la lettura non arriva alle colonne di riempimento.
- **WinUSB** (2/11/2026):
  - **associazione:** da Gestione dispositivi non si riesce. "Disco driver" con `C:\Windows\INF\winusb.inf` mostra solo i driver della classe del dispositivo (Imaging), mentre WinUSB è della classe USBDevice. Usato **Zadig 2.9** (Options → List All Devices → "CanoScan", 04A9 221B → WinUSB v6.1.7600.16385 → Replace Driver). Ora lo scanner è "CanoScan", classe USBDevice, servizio WinUSB;
  - **ritorno al driver Canon** (serve per le catture con il driver Canon come oracolo, e per NAPS2 con il proxy della lampada): Gestione dispositivi → "Dispositivi bus seriale universale" → CanoScan → Proprietà → Driver → Ripristina driver. Oppure Aggiorna driver → Scegli da un elenco → CanoScan 4200F (`oem213.inf` resta nell'archivio dei driver);
  - **prove con stisvc attivo:** stato e registri; ricarica del firmware (`init --force`); anteprima a 67 dpi (785 righe, nessuno sfasamento); pagina intera a 800 dpi (9384 righe, 405 MB in 24,6 s, **nessuna perdita**). Con usbscan, nelle stesse condizioni, si perdevano pacchetti già nelle prime 100 righe;
  - **3200 dpi pagina intera via WinUSB, prima prova:** 5 ripartenze dello scanner, anche con la coda verso il disco. Le pause del PC (40–150 ms) erano nel thread di lettura: la coda allocava blocchi da 64 KB, e il GC di .NET li spostava e copiava a centinaia di MB per volta. Con usbscan la stessa prova era andata bene, ma solo per caso;
  - **rimedio:** la coda raccoglie i dati in blocchi da 1 MB (nel large object heap, che il GC non sposta); durante la lettura il GC è in modalità `SustainedLowLatency` e il thread ha priorità alta; le richieste USB in coda passano da 4 a 16 (`ScanSettings.ReadDepth`, 1 MB, circa 57 ms a 3200 dpi). `sg2 scan` stampa la pausa più lunga fra due blocchi e le raccolte del GC;
  - **3200 dpi pagina intera via WinUSB, seconda prova, stisvc attivo** (`sg2-winusb-3200b`): 6,1 GB in 335 s, al ritmo dello scanner; pausa più lunga fra due blocchi 6,5 ms, nessuna ripartenza (raccolte del GC 32/32/4, ora senza effetto). BigTIFF in 64 s;
- **Bianco a 67 dpi** (`Scanner.ReadWhiteStrip`, `BinTo67`):
  - **rincorsa delle letture con il bit `0x80`:** la lettura parte da max(partenza Y + Y, minimo), con un minimo di circa 1784 a 67 dpi, 608 a 200, 288 a 400 e 280 a 800. È lo spazio che serve al motore per arrivare alla velocità di lettura;
  - a 67 dpi quindi la striscia (fino a 1312) non si raggiunge: la "striscia" letta finora era il coperchio, da qui il rapporto carta/striscia sbagliato. Per lo stesso motivo a 67 dpi si perdono ~0,8 mm in alto (1682 < 1784);
  - Canon legge il bianco dell'anteprima a 800 dpi in X, 16 bit, larghezza intera, con il timer 86 dei 67 dpi (cattura 04, t = 149,6 / 151,6 s);
  - ScanGearTwo fa lo stesso: legge la striscia a 800 dpi con l'esposizione dei 67 dpi (2,8 ms) e ogni pixel a 67 dpi è la media dei pixel a 800 dpi in [round(x·11,94 − 10,5), round((x+1)·11,94 − 10,5)). I livelli coincidono con quelli di una lettura nativa a 67 dpi entro l'1 %;
  - **verifica** (`captures/sg2-wr-67`, `sg2-wr-400`, stessa zona del coperchio): rapporto coperchio/striscia R/G/B 0,970/0,979/0,977 a 67 dpi e 0,981/0,991/0,988 a 400 a sinistra, 0,982/0,979/0,962 contro 0,979/0,981/0,963 a destra;
  - **prova pulita, stisvc fermato** (`captures/sg2-wc-67`, `sg2-wc-400`, stessa area, nessuna perdita): media dell'immagine R/G/B 23 694/20 170/18 565 a 67 dpi e 23 778/20 296/18 675 a 400. Rapporto coperchio/striscia 0,978/0,975/0,957 contro 0,977/0,978/0,959 a destra, 0,478/0,299/0,226 contro 0,484/0,304/0,229 a sinistra (zona più scura). Nero della scansione entro 20–40 da quello della striscia;
  - in quella prova (stisvc attivo) la scansione a 67 dpi aveva perso il **primo** pacchetto: tutta la lettura era spostata di 256 campioni e il nero misurato usciva 3185/2968/3163 invece di ~1900/2125/1930. Una perdita prima della prima riga non lascia tracce nella continuità fra le righe. Ora `ShadingReference.FirstShiftedLine` controlla in ogni riga che le colonne di riempimento siano nere (entro il nero della striscia più il 20 % di esso o il 3 % del bianco, il maggiore dei due); se non lo sono, `sg2 scan` lo segnala e usa il nero della striscia;
  - **pericolo:** una lettura senza bit `0x80` dopo uno spostamento con `0x23` (`--muovi`) a 67 dpi blocca il motore: il contatore continua, e il ritorno a casa spinge il carrello oltre la posizione di casa (rumori, 2/11/2026). `Scanner.Read` lo rifiuta sotto i 1600 dpi.
- **Calibrazione AFE** (fase 3, `AfeCalibration`, `sg2 afe`, 2/11/2026):
  - **risposta misurata** a 800 dpi (`sg2 afe --prove`):
    - il guadagno `g` moltiplica per `208 / (283 − g)`, come nella formula Canon di §4 del protocollo: ×1,34/1,68/2,28/3,49 a `0x80`/`A0`/`C0`/`E0`, contro 1,34/1,69/2,29/3,53 previsti. `0x4B`, il valore di partenza, vale ×1;
    - l'offset abbassa il nero di circa 44 per passo a ×1, prima del guadagno: nero ≈ G · u(offset) − 435. A 0x60 e ×1 il nero è ~1700 (800 dpi) o ~850 (1600 e 3200);
  - **obiettivi** (nostri):
    - bianco − nero al 99° percentile delle colonne della striscia = **45 000**: la carta bianca arriva a ~1,28 volte la striscia, quindi a ~58 000, con margine per gli sbiancanti;
    - nero della parità più scura = **1000**;
    - tolleranze 3 % e 300;
  - **metodo:** si parte da `0x4B`/`0x60`, si legge la striscia con le impostazioni della scansione, si ricalcolano guadagno (dalla formula) e offset (dal modello), e si rilegge; al massimo 4 letture. L'ultima lettura, con i valori finali, è il bianco dello shading, quindi la calibrazione costa 1–2 letture in più. `sg2 scan` la fa sempre (`--no-afe` per saltarla; `--gain` / `--offset` per i valori di partenza);
  - **risultati** (valori diversi per risoluzione, per l'esposizione e il registro 3):

    | dpi | guadagno R/G/B | fattore | offset | letture |
    |---|---|---|---|---|
    | 67 | B5/C7/C7 | ×2,04/2,48/2,48 | 81/88/85 | 2 |
    | 400 | C1/D0/D0 | ×2,31/2,77/2,77 | 83/89/86 | 2–3 |
    | 800 | C0/D0/D1 | ×2,29/2,77/2,81 | 83/89/84 | 3 |
    | 1600 | C3/D3/D2 | ×2,36/2,89/2,85 | 6F/72/73 | 3 |
    | 3200 | 76–77/95/95 | ×1,26/1,55/1,55 | 62/63/69 | 2 |

    Canon a 3200 (`.cal`) usa 8C/A6/A3 e offset 53/54/59: guadagni più alti del 15 % circa, quindi un bianco della striscia attorno a 51 000. Noi teniamo più margine per la carta;
  - **prove:**
    - pagina intera a 400 dpi (`captures/sg2-afe-400`) e un pollice a 3200 (`sg2-afe-3200-1in`): nessun campione grezzo saturo, punto più chiaro 1,27 volte la striscia, immagine corretta. `sg2 scan` ora conta i campioni saturi;
  - **due correzioni** dovute al nero più basso:
    - colonne del nero nella striscia: con il nero a ~830 variano di ±4 % e la soglia del 5 % spezzava la serie. Ora il margine è il 5 % del nero o l'1 % del bianco della striscia, il maggiore; il vetro prima del riempimento resta più chiaro di almeno il 4 % del bianco;
    - righe sfasate: nella scansione il nero sale di 100–150 dove l'immagine è chiara, e superava 1,2 volte il nero della striscia (falso allarme alla riga 2287). Ora la soglia è anche assoluta (sopra);
  - **effetto sul rumore:** il rumore del nero cresce con il guadagno (deviazione 41 a ×1, 97 a ×2,3), quindi nasce prima dell'AFE. Il guadagno usa più livelli dell'ADC, ma il rapporto segnale/rumore resta quasi uguale.
- **Salvataggio delle calibrazioni** (fase 3, `CalibrationStore`, `ScanCalibration`, 2/11/2026):
  - un file per risoluzione, `%LOCALAPPDATA%\ScanGearTwo\Calibrazione\piano-<dpi>.cal`, in formato nostro, sul modello dei `.cal` e `.shd` di Canon (§8 del protocollo):
    - guadagni e offset AFE;
    - il bianco già elaborato (`ShadingReference.Write`: nero, bianco − nero per pixel, colonne del nero e valide), 47 KB a 400 dpi e circa 330 KB a 3200;
    - risoluzione, esposizione, X, larghezza, X di partenza e ora;
  - **AFE salvato come partenza:** se risoluzione ed esposizione coincidono, `AfeCalibration` parte da lì e di solito basta 1 lettura, che lo verifica comunque. `sg2 scan` e `sg2 afe` salvano dopo ogni calibrazione;
  - **bianco salvato** (`sg2 scan --riusa-bianco MINUTI`): sostituisce la lettura della striscia solo se:
    - ha meno dei minuti indicati;
    - è stato letto con le stesse impostazioni;
    - la lampada era già accesa (dopo un riscaldamento non è più dov'era).

    Il nero si misura comunque in ogni scansione;
  - **prove**, tre scansioni di fila (calibrazione da zero, valori salvati, bianco riusato):

    | dpi, altezza | letture della striscia | tempo totale |
    |---|---|---|
    | 400, 1″ | 3 / 1 / 0 | 10,2 / 8,4 / 7,6 s |
    | 3200, ½″ | 2 / 1 / 0 | 44,2 / 35,0 / 25,7 s |

    Le medie delle immagini differiscono al massimo dello 0,5 %, nessun campione saturo. Nel frattempo il nero è salito di circa 70 (lampada e AFE che si assestano): per questo il nero resta misurato in ogni scansione.
- **Riscaldamento controllato della lampada** (fase 3, `LampWarmUp`, `sg2 lampada`, 2/11/2026):
  - prima: attesa fissa di 30 s quando la lampada era spenta. Canon invece controlla la lampada con letture `0x31` di una riga ogni 0,23 s, fino a 60–110 s (§6.2 e §6.4 del protocollo). Noi non usiamo `0x31`: muove il motore e non è ancora provato;
  - **metodo:**
    - una lettura della striscia ogni 3 s, a 800 dpi con AFE fisso a ×1 (`0x4B`/`0x60`); una lettura costa circa 1,2 s;
    - il verde bianco − nero si misura in 8 zone lungo la riga, perché la vecchia CCFL si accende partendo da un'estremità;
    - lampada stabile quando nessuna zona è cambiata più dello 0,5 % rispetto alla lettura di 15 s prima, cioè meno del 2 % al minuto;
    - al massimo 300 s (`--warmup`; erano 180 prima della prova a lampada fredda), poi un avviso;
    - avviso anche se una zona resta sotto il 50 % della più chiara;
  - **rumore** con la lampada calda: 0,07–0,23 % fra due letture vicine. Per questo il confronto è su 15 s e non fra letture consecutive;
  - **prova a lampada calda:** stabile dopo 16 s, 6 letture, variazione 0,12 % in 15 s. Le zone vanno da 8300 (destra) a 15 900 (centro), l'andamento della vignettatura;
  - `sg2 scan`, `afe` e `startpos` lo usano quando trovano la lampada spenta. `sg2 lampada` lo fa girare in ogni caso;
  - **prova a lampada tiepida** (riaccesa dopo circa 30 minuti di pellicola): dal 15 % della luce finale a stabile in **139 s**, 47 letture. Con l'attesa fissa di 30 s la calibrazione sarebbe partita con la lampada a circa metà;
  - **prova a lampada fredda** (`sg2 lampada --secondi 420`, 2/11/2026): lampada del piano spenta da circa 1 h 30 min, ma scanner tiepido per la lampada del coperchio rimasta accesa:
    - alla prima lettura la luce è al 20–26 % di quella finale (le estremità più indietro del centro); 88 % a 40 s, 95 % a 55 s, 98 % a 90 s;
    - stabile dopo **173 s**, 58 letture: per questo il limite è passato da 180 a 300 s. Da scanner freddo la salita sarà più lenta;
    - l'estremità destra (zona 8) arriva al massimo a circa 110 s e poi cala dell'1 % mentre il centro sale ancora: la forma della luce lungo la riga cambia durante il riscaldamento, ed è il motivo per cui il controllo è per zone;
    - **[ ]** resta la prova a scanner freddo, alla prossima accensione: `sg2 lampada --secondi 420`.
- **[!] Guasto dello scanner (3/11/2026, dopo le 12:36):** il sensore non vede più luce.
  - **Sintomo:** ogni lettura resta al livello del nero, sulla striscia, sul vetro e con la lampada del coperchio, anche con esposizione ×21 e dopo aver spento e riacceso lo scanner. Le due lampade fanno luce, il carrello si muove bene e l'AFE risponde (l'offset sposta il nero, il guadagno FF lo satura). I registri sono quelli di sempre.
  - **Prova con il driver Canon:** anche ScanGear CS si ferma a «Adjusting lamp». Il guasto è quindi nello scanner (sensore, il suo cavo o la sua alimentazione), non in ScanGearTwo. Lo scanner è rimasto sul driver Canon (`oem213.inf`, messo con `UpdateDriverForPlugAndPlayDevices` e `INSTALLFLAG_FORCE`) con la correzione della lampada; il nostro `oem215.inf` è ancora nel driver store.
  - **Cosa è cambiato nell'app:** il messaggio ora è `LampWarmUp.NoLight` («Il sensore non riceve luce…»), al posto di «Nessuna colonna illuminata… la lampada è spenta?». Il riscaldamento si ferma dopo `DarkSeconds` = 120 s di sole letture buie, invece di aspettare 5 minuti. `sg2 ferma` chiude una lettura rimasta a metà (`Scanner.StopRead`: `0x70` e svuotamento di bulk IN).
- **Pellicola** (fase 3, `Film`, `sg2 pellicola`, 2/11/2026):
  - **lettura:** è una lettura del piano con la posizione di partenza spostata sulla finestra della pellicola, Y 9534, X 11 320 (la `TA_Stagger_StartPos` di Canon su questo scanner), e le esposizioni Canon: 5 ms fino a 800 dpi, 10 ms sopra. Coordinate relative alla finestra. Le dimensioni coincidono con Canon: 2689 righe per l'anteprima a 400 dpi, 2296 righe × 1596 px per un fotogramma a 1600. La lettura arriva alle colonne oltre il sensore, quindi il nero si misura in ogni lettura anche a 3200, senza spegnere la lampada del coperchio;
  - **lampade:**
    - con la lampada del piano accesa, la luce riflessa dalla pellicola vale 1680/450/430 (R/G/B, ×1), cioè l'11 % / 1,6 % / 1,8 % della luce trasmessa dal vetro nudo (16 300/28 700/22 500). Nel rosso pesa la maschera arancione;
    - quindi, come Canon e con il consenso dell'utente, `--lampada` spegne la lampada del piano (`Scanner.FlatbedLampOff`) e accende quella del coperchio (`FilmLampOn`). La lampada del piano si riaccende al prossimo comando del piano, con il riscaldamento controllato: un ciclo per sessione di pellicola, non uno per scansione;
    - il bit 6 di `0xFFB1` («lampada pellicola accesa») è risultato già a 1 prima che la lampada facesse luce. Non basta come conferma: conta la lettura del bianco (`LampWarmUp` tratta una lettura buia come «non ancora accesa»);
  - **riscaldamento** del coperchio con `LampWarmUp` sul bianco della pellicola: stabile in 25–27 s quando è già calda, 54 s dopo aver aperto il coperchio per cambiare guida;
  - **bianco:** sul vetro nudo sopra la guida, Y 7700–8200 (`Film.ReadWhite`):
    - lungo Y la luce comincia a ~7380 ed è piatta entro lo 0,5 % da 7550 a oltre 8500;
    - Canon legge a 7400, sul fronte di salita. All'inizio facevamo lo stesso: le prime righe buie abbassavano il bianco, il guadagno usciva troppo alto e il rosso saturava;
  - **AFE:** obiettivo 50 000 (99° percentile del vetro nudo) e nero 1000, 2–3 letture. Guadagni a 400 dpi circa `E4`/`B7`/`CD` (×3,9/2,0/2,6), a 1600 `E6`/`BA`/`D0`;
  - **luce non uniforme lungo Y:** dentro la guida la luce che passa libera sale verso il fondo: rispetto al bianco a Y 7700 va da −3 % in alto a +2 % in fondo, di più nel rosso (5,8 %) che nel blu (2,9–3,5 %). La stima di prima (+4–13 %) veniva dal bianco letto sul fronte di salita. L'obiettivo è 50 000 e non 58 000: con 58 000 saturava la luce libera. Dopo lo shading il vetro sopra la guida vale 52 000;
  - **mappa della luce** (`FilmMap`, 2/11/2026): presa con la guida vuota (`sg2 pellicola F.tif --lampada --mappa`) e applicata a ogni lettura con la lampada (all'inizio una per «guida», vedi sotto: la guida è una sola):
    - per canale e cella di 1/100" nelle coordinate della finestra, la luce dopo lo shading con il bianco della stessa sessione (1 = il bianco); si salva in `Calibrazione\pellicola-<guida>.map` (1,4 MB) con un `.mappa.png` da guardare;
    - ogni riga sviluppata si divide per la mappa (bilineare fra i centri delle celle; accanto alla plastica la cella più vicina); dove la mappa è sotto 0,5 (plastica) non si corregge;
    - le due guide hanno la stessa apertura continua, 24 mm × 6" (Y 1900–21300): le barre scure fra le diapositive erano i telaietti;
    - guida vuota riletta con la mappa: variazione delle righe da 4,5/4,4 % (G, diapositive/strisce) a 1,2/1,0 %, i tre canali insieme. Il livello medio varia di 1–2 % fra sessioni (la forma della luce della lampada cambia un poco: le due mappe differiscono di un 3 % quasi costante), non la forma;
  - **correzioni emerse** (valgono anche per il piano):
    - colonne valide e margine delle colonne del nero misurati rispetto al 99° percentile del bianco, non alla mediana: nel bianco della pellicola solo un quarto delle colonne è illuminato;
    - offset AFE: alla prima stima si mira al nero + 300, poi si usa la pendenza misurata fra due letture con lo stesso guadagno. A ×4 un passo d'offset vale più del modello; al massimo 5 letture;
    - bianco saturo (99° percentile + nero ≥ 65 000): quel canale riparte da ×1, perché lo span tagliato sottostima l'eccesso. Partendo dai guadagni FF presi col tappetino, l'AFE non arrivava in 5 letture e la scansione usciva col 39 % di verde saturo. Non ancora provato sullo scanner (nella prova finale si partiva da ×1);
    - una calibrazione non si salva se l'AFE non raggiunge gli obiettivi o un guadagno è a FF (vale anche per il piano);
  - **prove:**
    - negativi a colori, guida delle strisce: anteprima a 400 dpi e fotogramma 2 a 1600 (`captures/sg2-film-neg-400`, `sg2-film-neg-1600-f2`): maschera arancione uniforme, nessuna banda, nessun campione grezzo saturo, 77 s per il fotogramma con il controllo della lampada;
    - diapositive, guida delle diapositive: anteprima a 400 dpi (`sg2-film-dia-400`), colori giusti, alloggiamenti vuoti neutri;
  - **aperto:**
    - **[x]** correzione della luce lungo Y: la mappa della guida vuota (sopra);
    - **[x]** riconoscimento: **la 4200F ha una guida sola**, per una striscia o per due diapositive nei telaietti (`CNQS4200.DAT`: `FilmGuideNumber = 1`). Le «due mappe» erano la stessa guida misurata due volte (differivano solo per celle di bordo). Quindi:
      - una mappa sola, `Calibrazione\pellicola-guida.map` (tenuta quella presa come «strisce», sull'obiettivo), applicata a ogni lettura con la lampada; `--mappa` la rifà con la guida vuota, `--senza-mappa` la salta;
      - `Film.RecogniseContent` dice se la guida porta diapositive o una striscia: diapositive se sopra e sotto un'apertura c'è un telaietto opaco su tutta la larghezza per almeno 5 mm (al massimo 1,5 % del bianco nel canale più chiaro). Guida vuota = striscia. Misurato: telaietti ≤ 0,3 %, negativi ≥ 15,6 % (nel solo verde, per la maschera arancione, scendevano al 3 %: per questo il canale più chiaro). Provato sullo scanner con le diapositive e con la guida vuota; sui negativi con l'anteprima salvata; **telaietti di plastica bianca** (3/11/2026, segnalati dall'utente: venivano presi per una striscia): la plastica lascia passare la luce e vicino all'apertura è scura ma non opaca (1,3–4 %). Una riga conta come telaietto anche se è sotto il 6 % e uniforme su tutta la larghezza (l'80 % centrale delle colonne entro 0,03; telaietto 0,005–0,009, pellicola 0,1–0,7). Prova sull'anteprima dell'utente: righe coperte al 100 % sopra e sotto le due aperture; su due strisce di negativi (`sg2-film-neg-400`, `sg2-multi-400`) 0 %; **riquadri adattati all'apertura** (`Film.FitOpenings`, 3/11/2026, segnalato due volte dall'utente: nei riquadri entrava il nero del telaietto, poi un primo rimedio tagliava l'immagine scura). Dopo l'anteprima ogni riquadro di diapositiva si stringe sull'apertura vera del telaietto. La sola luce non basta: attraverso un telaietto bianco passa l'1,3–4 %, quanto nelle ombre di una diapositiva. Su ogni lato il bordo è il **salto di luce che corre lungo tutto il lato**: 3 px dentro più chiari dei 3 fuori del 30 % (almeno 0,003 del vetro) nel 60 % dei punti almeno; misurato 0,8–1 sui bordi veri, 0–0,34 dentro le immagini, anche scure. Si scartano i salti che partono dal nero della parete della guida (sotto 0,005); fra due salti vale quello presente in più punti, a pari merito il più netto; poi 2 px dentro per la sfumatura. Al massimo 3 mm per lato, mai più largo. Un lato senza salto prende il bordo dall'altro: in Y per simmetria rispetto al centro del telaietto (i suoi bordi contro il vetro nudo si vedono netti, telaietto di 50 mm; centro dell'apertura entro 1–2 px dal centro del telaietto), in X con la larghezza dell'altra diapositiva più 0,5 mm (due telaietti dello stesso tipo differivano di 0,6 mm). Prove: due coppie di diapositive in telaietti bianchi (aperture 22,8 × 34,7 e 23,3 × 34,7 mm, spostate fino a 1,8 mm rispetto a Canon) e una coppia in telaietti neri (`sg2-film-dia-400`): ogni lato 2–3 px dentro l'immagine, controllato a occhio sui ritagli ingranditi. **Solo i posti occupati** (`Film.HeldSlides`, 3/11/2026, dall'utente: con una sola diapositiva compariva anche il riquadro 2 sul vetro vuoto): un posto conta se sopra e sotto l'apertura c'è un telaietto, con la stessa regola del riconoscimento; se nessuno risulta occupato restano tutti e due. Prova: 1 sull'anteprima con una diapositiva, 2 su quella con due.
      - la ricerca del bordo, sulla stessa guida rimessa a posto, ha dato Y 8668–8692 e X 12 144–12 156: il gioco nelle tacche, circa 0,2 mm;
    - **[x]** salvataggio della calibrazione della pellicola, `Calibrazione\pellicola-<dpi>.cal`, come per il piano. Guida strisce vuota a 400 dpi: senza valori salvati 3 letture AFE, 75 s; con i valori salvati 1 lettura, 61 s (27 s di riscaldamento di controllo); con `--riusa-bianco 30` e la lampada del coperchio già accesa niente riscaldamento né bianco, 27 s. Le tre immagini hanno righe uniformi entro l'1,1–1,9 % e la stessa media;
    - col **tappetino bianco** nel coperchio la luce della pellicola è così debole che i guadagni vanno a FF/FF/FF (normalmente circa DC/A7/C1) e la guida esce a chiazze: `sg2 pellicola` lo segnala e non salva;
    - **[x]** posizioni delle diapositive (`Film.Slide`, `--diapositiva 1|2`; per le strisce `Film.Frame`, `--fotogramma 1–4`):
      - la guida porta **2 telaietti**. Aperture misurate su un'anteprima a 400 dpi: Y 3864–8264 e 14 024–18 416, X 1200–4224 (24 × 35 mm); si leggono con mezzo millimetro di telaietto intorno (X 1136, Y 3800 + k · 10 160, 3152 × 4528);
      - Canon (`CNQS4200.DAT`): `Mount.y` 753 e 2021, pixel a 400 dpi: passo 10 144 (noi 10 160), centri a 40 unità dai nostri. `Mount.x` (219) e `MountLengthX/Y` (282 × 186) non tornano con una lettura semplice;
      - con le diapositive la ricerca del bordo ha trovato Y 8668, X 12 144: la stessa guida rimessa a posto (vedi sotto);
      - diapositiva 1 a 1600 dpi (`captures/sg2-dia1-1600.png`, 1576 × 2264): inquadrata con il bordino del telaietto, nitida, nessun campione grezzo saturo, 90 s con il controllo della lampada e l'AFE a 1600 (2 letture). Le righe chiare verticali sono graffi della diapositiva: ondulate, non colonne dritte;
    - **[x]** la ricerca del bordo della guida (`Film.FindHolder`, §6.6 del protocollo):
      - legge l'area di Canon (X 11 600, Y 7500, 2000 × 1600) a 800 dpi, verde, AFE ×1, con la soglia a metà fra nero e luce; come Canon parte a 3/4 della larghezza e 1/4 dell'altezza, va a sinistra fino alla fine della luce e poi in giù fino alla guida, ma con mediane su fasce di righe o colonne; aggiunge gli scarti di Canon (X −880, Y +1150);
      - guida con i negativi: bordo X 12 156, Y 8692, partenza Y 9842, X 11 276, uguale a ogni lettura. Canon trova Y 8384 per lo stesso bordo: **le nostre letture partono circa 300 unità prima delle sue** dalla stessa posizione di partenza. Con la partenza trovata l'inizio della striscia cade a 1344 (FrameY di Canon: 1352); con quella di Canon cadeva 290 più in basso;
      - quindi la posizione fissa (`--posizione-fissa`, o se i bordi distano più di 400 da lì) è ora Y 9842, X 11 276; quella di Canon resta come `Film.CanonStartY/X`;
      - le mappe della luce ricordano la partenza con cui sono state prese (formato 2; quelle di formato 1 erano alla partenza di Canon) e si spostano con la finestra. Allineate, le celle a cavallo del bordo dell'apertura (≈ 0,6) saturavano i pixel illuminati: la mappa ora corregge solo dove vale almeno 0,85;
    - inversione dei negativi (`NegativeInverter`) e multi-esposizione (`ExposureMerge`): fatte nella fase 5.
- **App, prima versione** (fase 4, `ScanGearTwo.App`, 2/11/2026): WPF su .NET Framework 4.8, `ScanGearTwo.exe`. Provata sullo scanner dall'utente: funziona.
  - **libreria:** `FlatbedJob` fa una scansione del piano intera per l'app (scanner, firmware, lampada del piano accesa e scaldata se era spenta, mai spenta; calibrazione salvata, con il bianco riusato fino a 15 minuti se la lampada era già accesa; lettura, su file temporaneo oltre 512 MB; nero; righe con lo shading). `CanonDll.Find` cerca la DLL accanto al programma o in `vendor\`. `TiffWriter`, `PreviewImage` e `ImageFiles` sono passati dalla riga di comando alla libreria;
  - **finestra:** anteprima di tutto il piano a 67 dpi, selezione trascinando sull'anteprima (un clic la toglie), risoluzione 200–3200 dpi, formato, misura in mm, pixel e peso, avanzamento con la percentuale;
  - **formati:** TIFF 16 bit scritto riga per riga (nessun limite), PNG, JPEG (qualità 92) e PDF a 8 bit costruiti in memoria (fino a 2 GB, oltre l'app chiede il TIFF). Il PDF è scritto da noi: una pagina della misura della scansione con il JPEG dentro. Tutti con la curva sRGB; il TIFF di `sg2` resta lineare;
  - **tema:** chiaro, scuro o come Windows (`AppsUseLightTheme`), con la barra del titolo scura su 10 e 11. Stili scritti da noi (bottoni, scelte a pastiglia), nessuna libreria scaricata;
  - **impostazioni** ricordate in `%LOCALAPPDATA%\ScanGearTwo\app.ini`: tema, risoluzione, formato, cartella;
  - **fotocopia** (`PhotoCopy`, provata dall'utente su Microsoft Print to PDF e sulla HP ENVY 4520: bianco pulito):
    - sezione FOTOCOPIA del pannello: colori o grigi, 100 % o adatta al foglio, poi la finestra di stampa di Windows (stampante, carta, copie). L'app ricorda le scelte e la stampante (`copia-colore`, `copia-scala`, `stampante` in `app.ini`);
    - scansione a 400 dpi della selezione o di tutto il piano. A 100 % l'angolo del vetro cade sull'angolo del foglio, come in una fotocopiatrice, e i margini della stampante tagliano quel che c'è sotto; una selezione resta al suo posto. "Adatta al foglio" riempie la parte stampabile e centra. In grigi il biglietto di stampa chiede la scala di grigi;
    - **fondo bianco trovato in ogni copia:** il primo tentativo, con il bianco fisso a 1,6 volte la striscia, stampava tutto il foglio grigio. Misure sul PDF: la carta patinata di un volantino stava a 0,9 volte la striscia e il coperchio a 1,0. La nota di `Shading.cs` sulla carta a 1,6–1,9 volte vale quindi solo per la carta comune. Ora un istogramma della luminosità cerca il fondo: il picco più scuro sopra metà striscia con almeno il 5 % dei pixel (±8 classi da 64 livelli). Il bianco va a 0,97 volte quel livello, così carta e coperchio escono bianchi e il resto schiarisce del 3 %. Senza picco si usa il 99,5° percentile. L'app scrive il livello trovato nella riga di stato;
  - **pellicola** (`FilmJob`, `StripFrames`, provata dall'utente con una striscia di negativi: i riquadri stanno sui fotogrammi):
    - `FilmJob` fa la sequenza di `sg2 pellicola --lampada`. Spegne la lampada del piano e accende quella del coperchio. La scalda, a meno che fosse già accesa e il bianco salvato abbia meno di 15 minuti. Cerca il bordo della guida, calibra, legge, e corregge con la mappa della luce. Se un guadagno è a FF si ferma con l'avviso del tappetino. Lascia accesa la lampada del coperchio per la scansione successiva;
    - nella finestra c'è la scelta Piano / Pellicola, ricordata in `app.ini` (`modalita`, `dpi-pellicola`). L'anteprima della guida è a 400 dpi e mostra i riquadri numerati delle diapositive o dei fotogrammi, secondo il riconoscimento. Un clic sceglie uno o più riquadri, il trascinamento un'area libera. Le risoluzioni vanno da 400 a 3200 dpi; con più riquadri si salva un file per riquadro (`-1`, `-2`…). In modalità pellicola la fotocopia è nascosta;
    - **4 fotogrammi, non 6:** nella finestra della guida ne stanno 4, come nella cattura 13 di Canon. Il quinto comincerebbe a Y 20 424, oltre la lettura;
    - **fotogrammi adattati alla pellicola** (`StripFrames`, dall'anteprima). La finestra fissa di Canon (X 1246, 3192 × 4496) prendeva la plastica a destra e tagliava la foto sopra o sotto. Le misure su un'anteprima a 400 dpi:
      - l'apertura della guida è larga 3080 (24,4 mm) e la guida era storta di 0,3°: X 1232–4312 al fotogramma 1, 1160–4256 al 4;
      - i fotogrammi sono alti 4560–4576 (36,2 mm) e gli spazi tra loro si spostano fino a 50 dal passo fisso;
      - X e larghezza vengono dalle colonne illuminate fra la plastica (canale più luminoso sopra il 3 % del vetro nudo), con 24 di margine per lato;
      - Y e altezza vengono dagli spazi sopra e sotto: righe uniformi nell'80 % centrale della larghezza, con scarto sotto il 3 % del vetro (gli spazi 700, la foto da 2500 in su; ai lati la luce cala e uno spazio arrivava a 1700). Gli spazi devono essere alti almeno 32 e trovarsi entro 400 dal bordo fisso;
      - se un bordo non torna si usa la finestra fissa, con `FrameX` corretta a 1140 per stare al centro dell'apertura. Le diapositive restano con le loro finestre, già misurate;
    - i negativi a colori si invertono (fase 5, sotto);
  - **annullare** (pulsante Annulla per anteprima, scansione e fotocopia; provato dall'utente durante il riscaldamento della lampada, la calibrazione e la lettura). Funziona come la `StopScan` di Canon (`FUN_00423070`): ferma il thread di lettura, manda `0x70` e riporta il carrello a casa. Il dettaglio:
    - `Scanner.Cancellation`: una lettura controlla l'annullamento prima di partire e a ogni blocco. Se è a metà, le richieste bulk in sospeso vengono cancellate, poi parte `0x70` e i dati già in coda in bulk IN vengono letti e scartati, fino a 0,5 s di silenzio o al massimo 10 s, perché non finiscano in testa alla lettura dopo;
    - il riscaldamento interrompe l'attesa fra le misure, l'elaborazione si ferma entro 64 righe;
    - `FlatbedJob` ora riporta sempre il carrello a casa in un `finally`, anche dopo un errore (prima restava sul vetro). `FilmJob` lo faceva già;
    - un TIFF incompleto viene cancellato; con più fotogrammi restano quelli già salvati. La stampa della fotocopia non si può fermare;
  - **i quattro pulsanti dello scanner** (COPY, SCAN, PDF, E-MAIL; provati dall'utente, funzionano tutti). Canon li leggeva interrogando `0x40`, `0xFFE2` e `0x2D` ogni 0,51 s. La prova con `sg2 tasti` (2/11/2026) mostra che il tasto sta tutto in `0x2D`:
    - `0x2D` dà 1 COPY, 2 SCAN, 3 PDF, 4 E-MAIL; lo scanner tiene l'ultima pressione finché non viene letta, poi torna 0. Un tasto tenuto premuto 3 s dà una sola lettura. Lo stato `0x40` e `0xFFE2` non cambiano;
    - nella libreria: `Scanner.ReadButton()` e `ButtonWatcher`, che su un suo thread apre lo scanner, carica il firmware se manca (senza firmware i tasti non rispondono), scarta la pressione rimasta e legge `0x2D` ogni 0,5 s. Se lo scanner è spento o scollegato riprova ogni 3 s;
    - **ad app chiusa** (3/11/2026): **ScanGearTwo Tasti** (`ScanGearTwo.Tasti.exe`, accanto all'app, icona vicino all'orologio, WinForms senza WPF) tiene il `ButtonWatcher` mentre l'app è chiusa; un tasto apre `ScanGearTwo.exe --tasto copy|scan|pdf|email` e l'app, preso lo scanner, fa lo stesso lavoro che ad app aperta (con l'ultima anteprima, mai una nuova). Le pressioni nei 10 s dopo l'apertura non contano. Il passaggio (`ScannerHandover`): l'app tiene il mutex `Local\ScanGearTwo.App` finché è aperta (una seconda copia porta avanti la prima e si chiude); all'avvio segnala `ScannerWanted`, Tasti chiude lo scanner e risponde `ScannerReleased` (l'app aspetta fino a 15 s, poi avvisa), poi aspetta il mutex, cioè la chiusura dell'app, e riapre lo scanner. Si attiva con la casella «Tasti dello scanner anche ad app chiusa» nelle impostazioni: valore `ScanGearTwo Tasti` nella chiave Run dell'utente (niente amministratore) e avvio subito; togliendola si chiude (evento `Local\ScanGearTwo.TastiQuit`, lo stesso del menu «Chiudi i tasti dello scanner»). Non spegne mai la lampada. Prova: con `sg2 info` lo scanner risulta occupato con Tasti aperto, con l'app aperta e di nuovo dopo la sua chiusura, e libero dopo la chiusura di Tasti; nessun avviso nell'app. **Per i comandi `sg2` va chiuso anche Tasti.**
    - nell'app i tasti valgono solo a finestra aperta e ferma: durante un lavoro il controllo si ferma (lo scanner si apre una volta sola) e riparte dopo. COPY fa la fotocopia con le scelte della finestra sull'ultima stampante, senza la finestra di stampa (che si apre solo se non c'è ancora una stampante); SCAN salva con nome automatico nella solita cartella e nel formato scelto; PDF lo stesso in PDF; E-MAIL salva un JPEG in una cartella temporanea (tenuto un giorno) e lo allega a un nuovo messaggio del programma di posta con Simple MAPI (`MAPISendMailW` con `MAPI_DIALOG`), senza spedirlo;
    - **[ ]** più avanti, se serve: un piccolo programma nell'area di notifica perché i tasti funzionino anche ad app chiusa.
- **Con byte 7 = `F3`**, anche senza perdite, i tre piani sono sfasati in orizzonte. Il bit `0x10` dell'anteprima cambia quindi la disposizione dei dati, ancora da capire. Per ora ScanGearTwo usa `E3`.

## Fasi

0. **Banco di prova.**
   - Il driver Canon fa da **oracolo**: `lld_probe` lo pilota e USBPcap registra il traffico.
   - Ogni passo della nostra libreria si confronta con il traffico e con le immagini dell'originale.
1. **Reverse engineering completo con REA e catture USB.** Il risultato è una specifica del protocollo in `docs/`. Comprende:
   - inizializzazione e caricamento del firmware;
   - `SetScanParameter`, `StartScan` e `ReadScan` per tutte le risoluzioni;
   - formato dei dati e sfasamento delle 6 linee;
   - tabelle del motore;
   - gamma;
   - pellicola: `SetTPUMode`, illuminatore, posizioni dei fotogrammi;
   - ruolo dei file `.DAT`.
2. **Libreria del driver e programma a riga di comando.** Deve produrre una scansione dal piano identica a quella Canon, prima su WinUSB e poi su Windows 7.
3. **Calibrazione propria.** Lampada sempre accesa, shading e AFE, salvataggio. Poi la pellicola: negativi e diapositive.
4. **App, prima versione.**
   - Anteprima, selezione, scansione e salvataggio.
   - Fotocopia: scansione e stampa diretta.
   - Tema chiaro e scuro.
   - **[x]** finestra riordinata (3/11/2026, su richiesta dell'utente):
     - a sinistra una **barra di icone** con il nome nel suggerimento: **Piano**, **Negativo**, **Diapositiva** (`modalita` = `piano`, `negativo`, `diapositiva`; il vecchio `pellicola` vale come negativo), sotto una riga il pulsante **Migliora con l'AI** (`ai-attiva`). Le icone sono vettoriali e prendono il colore del tema.
     - accanto la colonna delle impostazioni, senza barra di scorrimento, che mostra solo quello che la modalità usa: il nome della modalità, la casella **Negativo in bianco e nero** (solo Negativo), **Anteprima**; poi **Impostazioni scansione** con l'area e le schede **Risoluzione**, **Esposizione** (Negativo e Diapositiva), **Formato**, **Migliora con l'AI** (se acceso), e **Scansiona e salva**; la fotocopia solo per Piano.
     - **tempo stimato** (`TimeEstimate`) sotto il nome dei pulsanti Anteprima e Scansiona e salva, in min:sec. Prima stima: per ogni lettura una parte fissa (8 s piano, 20 s pellicola) più le righe × la posa per riga, o il tempo del trasferimento USB (18 MB/s, 6 byte per pixel) se è più lungo; con la multi-esposizione la seconda lettura; l'AI per milione di pixel (polvere 0,8 s, rumore 0,4 s, ingrandimento 2,6 s). Dopo ogni anteprima e scansione riuscita la stima di quel tipo si corregge con il rapporto reale / stimato (media con il valore precedente), tenuto in `app.ini` come `tempo-anteprima-piano`, `tempo-anteprima-pellicola`, `tempo-piano`, `tempo-pellicola`, `tempo-ai`.
     - i testi d'aiuto stanno nei **«?»** accanto ai titoli (modalità, impostazioni, ingrandimento, polvere, fotocopia): compaiono passandoci sopra.
     - la modalità scelta resta dopo l'anteprima; solo le diapositive intelaiate passano da sole a Diapositiva, e una striscia di negativi senza maschera arancione segna da sola il bianco e nero.
     - con il pulsante AI spento la sezione sparisce e le correzioni non si applicano.
     - sopra l'anteprima, sotto il pannello **Regolazioni**, il pannello **Ritocco** (Ritocca polvere e graffi…, Migliora un file con l'AI…): si spostano insieme trascinandone il titolo, e ognuno si riduce al titolo.
     - in fondo alla barra l'ingranaggio apre la finestra **Impostazioni** (`SettingsWindow`, 3/11/2026; prima c'era il solo pulsante del tema):
       - **cartelle di salvataggio** per Piano, Negativi e Diapositive (`cartella-piano`, `cartella-negativi`, `cartella-diapositive`; la vecchia `cartella` vale per tutte e tre), con **Sfoglia…** (`FolderPicker`, la finestra di Windows per scegliere una cartella). Lì salvano anche i tasti dello scanner; la finestra Salva con nome si apre lì.
       - la casella «la cartella scelta salvando diventa quella della modalità» (`ricorda-cartella`, accesa all'inizio).
       - **file temporanei** (`cartella-temporanei`, vuota = `%TEMP%\ScanGearTwo`): lì passano i dati letti prima di diventare l'immagine e gli allegati delle e-mail; sotto, la cartella in uso e lo spazio libero del disco.
       - **tema**: Come Windows, Chiaro, Scuro; si prova subito e torna com'era con Annulla.
       - Salva crea le cartelle che mancano; se una non si può usare lo dice e non salva.
       - **scansione** (3/11/2026): all'apertura **Ultima anteprima / Nuova anteprima / Niente** (`avvio`; l'ultima anteprima di ogni modalità sta in `%LOCALAPPDATA%\ScanGearTwo\anteprima-piano.bin`, `anteprima-negativo.bin` e `anteprima-diapositiva.bin`, con i riquadri. Il vecchio `anteprima-pellicola.bin` vale per la modalità del suo contenuto. Negativo e Diapositiva hanno ciascuno la sua anteprima: passando a Negativo non si vedono più le diapositive invertite, e una guida di diapositive letta in Negativo passa da sola a Diapositiva. Il passaggio fra le modalità è provato con l'automazione dell'interfaccia il 3/11/2026; il cambio automatico dopo una lettura no, perché serve lo scanner); **lampada** Sempre accesa / spenta dopo 15, 30, 60 minuti senza scansioni (`lampada-minuti`, 0 di base: la lampada del piano non si spegne. Non provata sullo scanner); un **suono** a scansione salvata e un altro se non riesce (`suono`, acceso); **chiudi l'app** dopo «Scansiona e salva» (`chiudi-dopo`).
       - **colori dei file**: sRGB o Adobe RGB (1998) (`colori`, vedi sotto).
   - **[x]** funzioni portate da ScanGear (3/11/2026, «Facciamole tutte»; codice nostro, da ScanGear solo l'elenco delle funzioni). Provate con l'automazione dell'interfaccia sull'ultima anteprima e con prove fuori dall'app sui file; manca la prova con lo scanner:
     - **scorciatoie**: Ctrl+P anteprima, Ctrl+S scansiona (il pulsante principale).
     - **pulsante diviso** (3/11/2026, su richiesta dell'utente): **Scansiona** salva subito nella cartella della modalità con il nome automatico (`scansione-` o `pellicola-` con data e ora; più riquadri: `-1`, `-2`…), creandola se manca; la freccia accanto apre **Scansiona e salva…**, che chiede nome e cartella. Se la cartella non si può usare (un disco che non c'è) resta solo «Scansiona e salva…».
     - **ruota e rifletti**: tre pulsanti sotto l'anteprima (ruota a sinistra, a destra, rifletti), per ogni modalità. L'anteprima gira davvero, i numeri dei riquadri restano dritti, l'area e i pixel tengono conto della rotazione. Nel file: JPEG, PNG, PDF e TIFF fino a 150 milioni di pixel girati in memoria; i TIFF più grandi con l'etichetta Orientation.
     - **più foto sul vetro** (`trova-foto`, solo Piano): dopo l'anteprima `PhotoFinder` trova le foto appoggiate e ne fa riquadri scelti, un file ciascuna. Il colore del tappetino è il tono chiaro più frequente (o la mediana dei bordi); diverso di oltre 0,09 è foto; buchi di 1 mm chiusi; lato minimo 0,6"; riquadri sovrapposti uniti. Prova sintetica con tre foto (una con il cielo bianco al bordo): trovate esatte. Con fogli che toccano i bordi i riquadri possono essere strani: si tolgono con un clic.
     - **scheda Correzioni**: **Nitidezza** (maschera di contrasto sulla luminanza, raggio secondo i dpi), **Controluce** (schiarisce le ombre secondo la luminanza sfocata dell'anteprima, al massimo × 4), **Colori sbiaditi** (stiramento per canale fra lo 0,5 e il 99,5 %, misurato sull'anteprima in ogni riquadro o selezione), **Retino di stampa** (sfocatura del periodo del retino, solo Piano fino a 800 dpi): No / Poca / Media / Molta (`nitidezza`, `controluce`, `sbiaditi`, `retino`). Valgono per l'anteprima e per la scansione.
     - **pannello Toni** sopra l'anteprima: istogramma (RGB o un canale), **Livelli** (nero, grigio, bianco per RGB e per canale, con i contagocce che li prendono da un punto dell'anteprima) e **Curva** (punti da trascinare, fuori dal riquadro per toglierli; Lineare, Più chiara, Più scura, Più contrasto, Meno contrasto), **Ripristina**. Una tabella per canale applicata alla scansione dopo le correzioni.
     - **risoluzione libera**: chip **Altra** con una casella da 25 a 3200 dpi; si legge alla risoluzione dello scanner subito sopra (piano 200/400/800/1600/3200, pellicola da 400) e si riduce con la media delle aree.
     - **Preferiti**: le impostazioni di ora (modalità, risoluzione, correzioni, formato, AI, toni) con un nome (`preferito-NOME` in `app.ini`); un clic le riprende, il tasto destro le elimina.
     - **profilo colore nei file**: profili ICC v2 fatti da noi (sRGB e Adobe RGB 1998) dentro TIFF, PNG, JPEG e PDF; con Adobe RGB anche i pixel si convertono. Windows li legge e converte (grigio 128 → 128 con sRGB, → 129 con Adobe).
5. **Pellicola avanzata** (fatta, 2/11/2026). Rilevamento automatico dei fotogrammi, inversione dei negativi, multi-esposizione, scansione in serie.
   - **[x]** rilevamento dei fotogrammi: `StripFrames` (fase 4, sopra); scansione in serie: più riquadri scelti, un file ciascuno.
   - **[x]** **inversione dei negativi a colori** (`NegativeInverter`, 2/11/2026; provata dall'utente con la striscia: colori giusti). È nostra: Canon la fa nella sua applicazione, non nel protocollo.
     - La densità del negativo cresce con il logaritmo della luce della scena, quindi in scala logaritmica il negativo è la scena capovolta, con un contrasto diverso per ogni strato e la maschera arancione sopra.
     - Per ogni canale e ogni fotogramma si misurano, nel riquadro meno il 5 % per lato e lasciando fuori lo 0,2 % dei pixel a ciascun capo, il livello più denso (`Thick`, le luci della scena) e il più chiaro (`Thin`, le ombre).
     - Uscita lineare `(Thick / v)^k`: `Thick` diventa bianco, `Thin` diventa 1/256 (circa 13 su 255 in sRGB). Adattare ogni canale alla sua gamma toglie insieme maschera e contrasti degli strati. In pratica una tabella di 65 536 valori per canale.
     - Prova su `captures/sg2-film-neg-400.tif` (`sg2 inverti`): rapporti fra chiaro e denso 4,3 (rosso), 15 (verde), 5,8 (blu). Un nero a 1/64 schiariva poco i mezzi toni e rendeva le ombre grigiastre: resta 1/256.
     - Nell'app: scelta **Negativo colore / Positivo** in modalità pellicola (`pellicola-tipo` in `app.ini`), impostata dall'anteprima (diapositive → positivo, striscia → negativo) e cambiabile senza rileggere. L'anteprima tiene i dati lineari. I valori si misurano sull'anteprima a 400 dpi per ogni riquadro e servono anche alla scansione: ogni riga usa il riquadro in cui cade, o il più vicino, così un fotogramma esce uguale da solo, in una selezione o in tutta la guida. Per un negativo serve quindi prima l'anteprima.
   - **[x]** **multi-esposizione** (`ExposureMerge`, `FilmJob.LongExposure`, 2/11/2026; provata dall'utente a 1600 dpi: va bene). Canon non la fa: trasferisce solo il guadagno sulla posa (§4 del protocollo, fino a × 2).
     - Dopo la lettura normale, una seconda della stessa area con posa × F e lo stesso AFE, con lo stesso bianco: il vetro e la pellicola chiara saturano, le parti dense hanno F volte la luce. Ogni lettura misura il suo nero.
     - Unione: dove la lettura lunga è sotto il 75 % della scala vale da sola, divisa per il fattore misurato; sopra il 90 % resta la normale; in mezzo una media pesata. Fattore = mediana per canale di lunga / normale dove sono valide entrambe; spostamento cercato fino a ±8 righe e ±2 colonne.
     - Prove su tutta la guida a 400 dpi (`captures/sg2-multi-400*`, `sg2-multi4-400*`, `sg2 pellicola --posa-lunga F`, `sg2 unisci`): spostamento 0 righe e 0 colonne tutte e due le volte, fattori 2,03 e 4,12 (non 2 e 4: per questo si misurano). Con × 4 il 79 % dei campioni viene dalla lettura lunga (rosso saturo al 32 %), seconda lettura in 62 s. Nell'immagine invertita il rumore colorato delle luci (vestito bianco) cala molto già con × 2 e quasi sparisce con × 4; nessun alone né gradino dove la lettura lunga satura.
     - Il carrello non va mai più piano che con Canon: al massimo 20 ms per 1/3200" (`FilmJob.SlowestMsPer3200`, i negativi di Canon a 3200 dpi). Quindi × 4 fino a 1600 dpi (40 ms per riga), × 2 a 3200.
     - Nell'app: scelta **Posa singola / Multi-esposizione** in modalità pellicola (`multi-esposizione` in `app.ini`, attiva di base), × 4. L'anteprima resta a posa singola. Le due letture sviluppate stanno in memoria: oltre 512 MB per lettura si fa la posa singola e la riga di stato lo dice.
   - **[x]** **regolazioni manuali** (`ToneAdjust`, 2/11/2026; provate dall'utente: vanno bene). Sulla luce lineare, dopo l'inversione di un negativo o sul positivo come letto, ogni valore da −1 a +1 (nella finestra da −100 a +100):
     - temperatura (rosso contro blu) e tinta (verde): guadagni per canale fino a ½ stop, alla stessa luminanza Rec. 709, così la foto non si scurisce né si schiarisce;
     - luminosità: curva u^e con e = 2^∓0,7, nero e bianco fermi (a +1 il grigio medio 0,18 va a 0,34);
     - contrasto: curva a S sui toni percepiti (u^(1/2,2)), le due metà con esponente 2^±1, nero e bianco fermi;
     - saturazione: distanza di ogni pixel dal suo grigio della stessa luminanza, × (1 + s): −1 grigio, +1 doppia;
     - le prime quattro sono una tabella di 65 536 valori per canale, la saturazione si calcola per pixel. `sg2 inverti` le accetta (`--luce`, `--contrasto`, `--saturazione`, `--caldo`, `--magenta`).
     - Nell'app: **pannello flottante** sopra l'anteprima della pellicola (in alto a destra, si trascina per il titolo e resta dentro l'area, si riduce al titolo), con cursore e casella numerica per ognuna. Ogni foto ha le sue: il pannello agisce sulle foto scelte con un clic, mostra i valori della prima e il cursore mosso cambia solo quel valore su tutte le scelte. Senza foto scelte è spento. L'anteprima si ridisegna 80 ms dopo l'ultimo movimento; la scansione corregge ogni riga con le regolazioni del riquadro in cui cade, come l'inversione. Si azzerano a ogni anteprima.
   - **[x]** **negativi in bianco e nero** (`NegativeInverter` con `monochrome`, 2/11/2026; provati dall'utente: vanno bene). Stesso metodo dei negativi a colori, ma su un canale solo: la media dei tre (meno rumore di ognuno), misurata e invertita una volta e scritta uguale nei tre canali. Le regolazioni valgono anche qui (temperatura e tinta danno un viraggio).
     - Riconoscimento: dopo l'anteprima di una striscia ogni riquadro si misura a colori; se nella parte chiara il canale più alto supera il più basso di meno di 1,35 volte (`MonochromeRatio`; i negativi a colori fanno 3,3 fra rosso e blu, la maschera arancione) il riquadro sembra bianco e nero, e con la maggioranza dei riquadri la scelta va su **Negativo b/n**. Sui quattro fotogrammi a colori della prova la maschera è stata vista tutte e quattro le volte.
     - Nell'app la scelta è a tre: Negativo colore, Negativo b/n, Positivo (`pellicola-tipo` = `negativo`, `negativo-bn`, `positivo`). Negativo b/n su un negativo a colori ne dà una versione in bianco e nero. `sg2 inverti --bn` fa lo stesso da riga di comando.
     - Limite: una striscia di diapositive non intelaiata non ha maschera e verrebbe presa per bianco e nero: si sceglie Positivo.
6. **AI** (fatta, 3/11/2026; resta per la fase 7 ONNX Runtime su Windows 7).
   - Scelta dei modelli: licenze compatibili, peso, velocità su CPU.
     - **[x]** motore: **ONNX Runtime 1.14.1** con DirectML (`Microsoft.ML.OnnxRuntime.DirectML` + `.Managed`), progetto `ScanGearTwo.AI`. Ogni modello prova la GPU (DirectML) e, se non va, usa la CPU con tutti i core. Su questo PC (Core Ultra 7 256V, Arc 140V) GPU e CPU danno lo stesso risultato (al massimo 1 livello su 255).
     - **[!] Windows 7:** la `onnxruntime.dll` di 1.14.1 importa `api-ms-win-core-path-l1-1-0.dll` (Windows 8 e oltre), quindi su Windows 7 non si carica. Da risolvere nella fase 7: una build per Windows 7 (per esempio il progetto «onnxruntime-for-win7») o una versione più vecchia, solo CPU.
     - **[x]** conversione: `tools\ai\convert.py`, nell'ambiente `tools\ai-venv` (torch 2.15 CPU, onnx). Le reti sono riscritte lì, con i nomi dei livelli dei pesi pubblicati; i pesi si leggono con `weights_only=True`. Pesi originali in `tools\ai-weights`, ONNX in `src\ScanGearTwo.AI\Models` (copiati accanto al programma).
     - modelli: **Real-ESRGAN general v3** (BSD-3, 1,2 M parametri, ×4). Il modello normale e il «wdn» stanno in un solo grafo, mescolati da un ingresso `denoise` come fa Real-ESRGAN (0,5 di base). **FFDNet colore** (KAIR, MIT), con il livello di rumore come ingresso `sigma`.
     - lavorano sui toni dei file (curva sRGB, 0–1), a tasselli di 256 pixel con 16 di margine (`TileRunner`): nessuna giuntura visibile.
   - Super-risoluzione, rumore e grana, polvere e graffi, colore.
     - **[x]** **super-risoluzione** ×2 o ×4: la rete lavora sempre a ×4, e per ×2 si fa la media 2 × 2. Fotogramma a 1600 dpi (1520 × 2284) a ×2: 9 s sulla GPU, 32 s sulla CPU.
     - **[x]** **rumore e grana** con FFDNet: livelli Poco 8, Medio 15, Molto 25. Controllo con rumore gaussiano 25 aggiunto a una diapositiva: PSNR da 20,7 a 32,5 dB. Lo stesso fotogramma: 1,4 s sulla GPU.
     - nell'app: la sezione **Migliora con l'AI** (ingrandimento No/×2/×4, rumore e grana No/Poco/Medio/Molto; `ai-ingrandimento` e `ai-rumore` in `app.ini`). Dopo ogni scansione salva accanto all'originale la versione `NOME-ai` nello stesso formato, fino a 150 milioni di pixel. Il comando **Migliora un file…** fa lo stesso su un TIFF, PNG o JPEG già salvato. Annulla ferma anche le correzioni.
     - `sg2 migliora IN OUT [--ingrandisci 1|2|4] [--liscia A] [--rumore N] [--cpu] [--prova-rumore N] [--polvere P] [--difetti chiari|scuri|entrambi] [--maschera M.png]`.
     - **polvere e graffi** (3/11/2026). Il 4200F non ha il canale infrarosso, quindi i difetti si trovano solo dall'immagine.
       - Rilevatore classico (top-hat morfologico sulla luminanza, soglie per blocchi, prova del bianco e della mediana locale): **abbandonato**. Sul fotogramma di prova perdeva la fibra nel cielo, la macchia e la riga rosa, e segnava la grana nelle parti chiare.
       - **Riempimento** (`DustRemoval.FillRegion`): dal bordo verso l'interno (ogni pixel la media dei vicini noti), poi rilassato verso la superficie liscia che unisce il bordo (media dei quattro vicini, min(400, 4r + 20) passate: niente strisce a stella), poi la grana di una zona pulita vicina (pixel meno la sua media 5 × 5, presa a 2r + 4 pixel nella prima di 8 direzioni libera). Cambia solo i pixel segnati.
       - **[x]** **pennello di ritocco** (finestra **Ritocca polvere e graffi…**, provato dall'utente: va bene): il file salvato a piena risoluzione (fino a 100 milioni di pixel), zoom con la rotella attorno al cursore, spostamento col tasto destro o centrale; al rilascio il tratto si riempie (la macchia rosa: 17 ms). Ctrl+Z annulla; si salva come copia `NOME-ritoccata`, mai sopra l'originale.
       - **rilevatore nostro** (`DustDetector`, `dust-detect.onnx`): U-Net a 3 livelli (16-32-64 canali, 232 209 parametri), addestrato da `tools\ai\dust_train.py` sulla CPU. Non esistono scansioni con i difetti segnati, quindi gli esempi si fabbricano: ritagli 128 × 128 di scansioni vere (con la loro grana) su cui si dipingono puntini, peli e graffi chiari, verso il bianco e a volte tinti, sfumati come dallo scanner e con rumore. I pixel che sembrano già difetti veri restano fuori dal calcolo dell'errore. Errore BCE (peso 4 sui difetti) + Dice, AdamW con OneCycle (massimo 2e-3), lotti di 16. I difetti scuri (diapositive) si cercano sull'immagine invertita. Il risultato: componenti di almeno 3 pixel, allargate di 1.
       - nella finestra di ritocco: **Trova difetti** (chiari, scuri o entrambi) li segna in rosso, la **Gomma** toglie i segni sbagliati, **Ripara segnati** li riempie tutti; Ctrl+Z rimette pixel e segni.
       - nell'app: **Polvere e graffi No/Sì** nella sezione AI (`ai-polvere` in `app.ini`): chiari sui negativi, scuri sulle diapositive, entrambi sul piano; prima del rumore e dell'ingrandimento.
       - misure (`tools\ai\dust_eval.py`, sul fotogramma 234422 tenuto fuori dall'addestramento). v1, 6000 passi con difetti quasi bianchi: 85 % dei difetti finti trovati, 89 % dei segni giusti; sui difetti veri prende la fibra nel cielo ma solo il nucleo della macchia e della riga rosa. v2, 3000 passi in più con difetti tinti, tenui (fino al 25 %), macchie fino a 30 pixel e peli sfumati (i pixel troppo tenui per dirlo restano fuori dall'errore): su questi difetti 88 % trovati (v1: 51 %), 95 % dei segni giusti, 0,083 % dei pixel segnati dove non c'è niente. Sul vero ora prende anche la coda bianca della riga; restano l'alone della macchia rosa e qualche segno sbagliato su bordi chiari (polso, bottoni). Fotogramma intero: 2,8 s. Il v1 è in `tools\ai-data\dustnet-v1.pt`. **v3** (3/11/2026): 6000 passi in più da v2 su 57 scansioni (26 negativi e 24 diapositive dell'utente, queste invertite e senza 130 px di bordo con `tools\ai\prepare_scans.ps1` + `prepare_scans.py`), 27 min. Tenuti fuori il negativo 234422 e la diapositiva 123504-2 (`dust_train.HELD`; `dust_eval.py --nome`). Sulla diapositiva v2 sbagliava molto: 29 % dei segni giusti, 3,4 % dei pixel puliti segnati; v3: 89 % e 0,048 %, difetti trovati 63 % (v2: 66 %). Sul negativo v3 trova il 90 % (v2: 88 %) con il 93 % dei segni giusti (v2: 95 %) e 0,12 % dei pixel puliti segnati (v2: 0,083 %). La soglia (0,4–0,6) cambia poco. Pesi in `tools\ai-data\dustnet-v2.pt` / `dustnet-v3.pt`, il modello v2 in `tools\ai-data\dust-detect-v2.onnx`.
       - prossimo passo: scansioni più varie dell'utente, e coppie della stessa area prima e dopo aver soffiato via la polvere, per avere difetti veri segnati dalla differenza.
     - **[x]** **colore** (3/11/2026), prima delle altre correzioni (`ColorModels.cs`).
       - **colorare il bianco e nero** (`Colorizer`, `ddcolor-tiny.onnx`): **DDColor tiny** (Apache-2.0, 220 MB; codificatore ConvNeXt-T, decodificatore del colore a 100 interrogazioni), riscritto in `tools\ai\convert_ddcolor.py` con i nomi dei pesi pubblicati e la normalizzazione spettrale sciolta nei pesi. Lavora a 512 × 512 sul grigio e dà a, b del Lab; ogni pixel tiene la sua luminosità e prende a, b interpolati. Un'immagine conta come bianco e nero se su 96 × 96 punti a e b variano meno di 3. Una foto di bambino resa grigia torna con colori credibili (10,9 s); una foto a colori resta com'è.
       - **bilanciamento del bianco** (`CastRemover`, `wb-detect.onnx`). DDColor usato per stimare la luce (colori «attesi» contro colori veri) è **scartato**: sulle diapositive spingeva tutto verso l'arancio (blu × 0,28–0,49). Deep White Balance escluso per licenza (solo ricerca). Rete **nostra** nello stile FC4 (`tools\ai\wb_train.py`, 841 124 parametri): ogni zona stima il colore della luce con una fiducia, il risultato è la media pesata. Addestrata su 3999 foto di Unsplash Lite (`wb_fetch.py`, `wb_prepare.ps1`, 128 × 128 lineari) con dominanti finte exp(±0,4) per canale, errore angolare; le ultime 400 foto restano fuori. 6000 passi, 16 min sulla CPU. Sulle 400 foto: errore medio 3,94°, mediano 2,76°, 90 % entro 8,4° (mondo grigio 10,1° / 6,6° / 24,6°; sfumature di grigio p6 6,7° / 3,5° / 17,7°). Sulle diapositive dell'utente: i graffiti blu-viola si neutralizzano (blu × 0,67–0,68), le foto già giuste cambiano poco (al massimo ± 11 % per canale); 0,3 s a fotogramma. Pesi in `tools\ai-data\wb-onnx\castnet.pt`.
       - nell'app: **Bilanciamento del bianco No/Metà/Sì** (`ai-bianco` = 0, 50, 100: guadagni elevati a 0, 0,5 o 1; solo sulle immagini a colori) e **Colora il bianco e nero No/Sì** (`ai-colora`; un'immagine a colori la lascia stare, e lo dice). `sg2 migliora … --bianco F --colora`.
   - **[x]** **Calibrazione assistita** (`CalibrationCheck`, 3/11/2026), senza usare lo scanner: guarda le calibrazioni salvate.
     - **strisce:** per canale, lo span del bianco contro la mediana mobile dei vicini della stessa parità su circa 3 mm, solo nelle colonne illuminate (tutti i canali ≥ 50 % del p99). Conta un calo di almeno il 4 % largo almeno 0,06 mm; i picchi chiari di un pixel sono la differenza naturale fra i pixel del sensore e non contano. Il resoconto dà la posizione in mm dal bordo sinistro e consiglia cosa pulire (striscia di calibrazione, vetro, interno).
     - **lampada:** la luce è la media della metà più chiara dello span, diviso il guadagno dell'AFE (`208/(283−g)`). Ogni calibrazione salvata aggiunge una riga a `Calibrazione\storia.csv`; il confronto è con la prima della stessa esposizione: sotto il 70 % la lampada è stanca, e un rosso/blu cambiato di almeno il 3 % si segnala come luce più calda o più fredda.
     - prova: `sg2 calibrazione --prova` abbassa dell'8 % 0,3 mm dello span in ogni calibrazione: trovato in tutte e sei. Le calibrazioni vere: nessuna striscia.
     - nell'app: **Controlla la calibrazione…** nelle Impostazioni, sotto la Lampada. `sg2 calibrazione`.
7. **Installazione e test.**
   - Installer con il driver WinUSB, l'estrazione del firmware dal pacchetto Canon e il disinstallatore.
     - **[x]** **Windows 10 e 11** (3/11/2026): `dist\ScanGearTwo-Setup-1.0.0.exe` (222 MB), progetto `src\ScanGearTwo.Setup`, fatto da `src\ScanGearTwo.Setup\build.ps1`. Lo script compila app e sg2 in Release, raccoglie i file senza simboli né DirectML.Debug, si ferma se trova un file Canon, fa `Uninstall.exe` (lo stesso programma senza file dentro) e infine l'installer con i file in uno zip incorporato.
       - **cartella:** `Program Files\ScanGearTwo`; un aggiornamento sostituisce il programma e tiene `Driver` e la DLL Canon. Collegamenti nel menu Start e (a scelta) sul desktop, voce in Impostazioni > App. Casella per ScanGearTwo Tasti all'avvio di Windows (chiave Run dell'utente). Tasti acceso viene chiuso con il suo evento e riaperto dalla cartella installata, come utente e non come amministratore (tramite Explorer). Se l'app o sg2 sono aperti l'installer si ferma.
       - **pacchetto Canon** (`CanonPackage`): cercato in Download, desktop e documenti, o scelto con Sfoglia; vanno bene `4200fvst648620a_64*.exe`, `SetupSG.exe` o la DLL. Sono zip uno dentro l'altro: .NET li apre senza eseguire niente. Si prende solo `CNQ_X64\CNQL3203.DLL` e se ne controlla lo sha256 (`4a432373…c49b`).
       - **driver** (`DriverPackage`): INF nostro (`scangeartwo-winusb.inf`, classe USBDevice, `Include=winusb.inf`, DriverVer = giorno dell'installazione, così supera Canon 2006 e Zadig 2012). Il catalogo si fa con il motore di makecat in wintrust.dll (file CDF ANSI, CryptCATCDFOpen e l'enumerazione di attributi e membri: senza, OSAttr non entra): SHA-256 e SHA-1 dell'INF, OSAttr 2:10.0. La firma è PKCS #7 con SignedCms, SHA-256, con un certificato autofirmato creato al momento (RSA 2048 in memoria, uso firma codice, 30 anni); il certificato va in Root e TrustedPublisher del computer, la chiave privata non si salva mai. Poi `pnputil /add-driver … /install`. Se tutte le istanze dello scanner usano già un nostro pacchetto, l'installer lo lascia stare; altrimenti toglie i vecchi pacchetti e certificati e ne fa di nuovi.
       - **disinstallazione:** pacchetti (`pnputil /delete-driver … /uninstall /force`), certificati, avvio di Tasti, collegamenti, voce e cartella; impostazioni e calibrazioni (`%LOCALAPPDATA%\ScanGearTwo`) solo se si chiede. Lo scanner torna al driver che Windows aveva prima, se c'è (qui quello di Zadig).
       - **prova su questo PC:** Windows ha accettato il catalogo, scanner su `oem215.inf` («Avviato»), app installata aperta senza errori.
       - **[!]** Smart App Control acceso bloccherebbe i programmi non firmati (qui è spento); per distribuire servirebbe la firma digitale.
       - **icona** (3/11/2026): l'immagine scelta dall'utente (`tools\icona\ScanGearTwo-icona.webp`) diventa `src\ScanGearTwo.ico` con `tools\icona\crea-icona.ps1`. Lo script rende trasparente il bianco fuori dagli angoli, scontornando il bordo sfumato; da 16 a 64 px usa voci BMP a 32 bit, da 96 a 256 PNG. È l'icona di app, Tasti, sg2 e installer; Tasti la usa anche accanto all'orologio, letta a 16 px. Entra nella copia installata col prossimo installer.
   - Prove su Windows 7, anche in macchina virtuale con lo USB passato alla VM, e su 10 e 11.
   - Firma digitale, se si decide di distribuire.

Le fasi 1–3 sono le più incerte: dipendono da quanto del protocollo riusciamo a ricostruire. Le fasi 4 e 6 possono partire in parallelo usando il driver Canon esistente, tramite `lld_probe` e il proxy, come sorgente delle immagini.

## Decisioni (2/11/2026)

1. **Uso:** solo personale.
   - Niente firma a pagamento.
   - WinUSB viene associato con un certificato creato sul PC al momento dell'installazione, come fa Zadig.
   - Il firmware Canon viene sempre estratto dal pacchetto ufficiale.
2. **Architettura:** solo x64 (Windows 7, 10 e 11 a 64 bit).
3. **Ordine:** prima il driver proprio (fasi 1–3).
   - La libreria avrà due trasporti intercambiabili:
     - `usbscan.sys`, con gli stessi IOCTL del driver Canon: si sviluppa tenendo installato l'INF Canon, così l'oracolo resta disponibile senza cambiare driver;
     - WinUSB, quello definitivo.
4. **Shading in software** (2/11/2026). ScanGearTwo non usa lo shading hardware dello scanner.
   - Nel blocco `0x30` il byte 6 vale sempre 0: niente offset, guadagno né LUT hardware.
   - Si legge sempre a 16 bit. Gli 8 bit, la gamma e la LUT delle diapositive si calcolano dopo.
   - Correzione per pixel e per canale: `out = (raw − nero[x]) · obiettivo / (bianco[x] − nero[x])`. Nero e bianco sono medie di molte righe, scartando i valori anomali.
   - **Vantaggi:**
     - niente codifica DPCM né registri `0xFF40–0xFF58`;
     - più precisione che con il guadagno hardware a 10–12 bit;
     - stessa pipeline per piano, positivi e negativi;
     - nero e bianco si possono salvare e riusare.
   - ~~Da verificare nella fase 2: che con il byte 6 = 0 lo scanner dia davvero i dati grezzi.~~ Verificato: con il byte 6 = 0 i dati non hanno correzioni, si vedono le differenze pixel per pixel della striscia e il nero oltre il sensore, e lo shading software dà gli stessi livelli da 67 a 3200 dpi.
   - **Ripiego:** fare come il driver Canon nelle sue letture di calibrazione, cioè byte 6 = 3 con la tabella in DRAM azzerata e il guadagno iniziale `0xFFFF` in `0xFF40–45`.
