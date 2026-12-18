# CanoScan 4200F — nuovo software (Windows 11 x64)

## Cosa sappiamo

- USB `04a9:221b`, USB 2.0 Hi-Speed. CCD a 6 linee, 3200×6400 dpi, 48 bit, guida per pellicola 35 mm (4 fotogrammi) e 2 diapositive nel coperchio.
- **Nessun supporto SANE.** `sane-find-scanner` ipotizzava un GL841, ma gli sviluppatori SANE (2010, 2015) ritengono che non sia un chip Genesys noto.
- Chip segnalati sulla scheda (sane-devel, 2015, attribuzione dubbia): ST L6219DS (driver per il motore passo-passo), ESMT M12L16161 (SDRAM da 16 Mbit), "WM81NS80S" (probabile AFE Wolfson). **Il controller principale non è identificato.**
- Canon pubblica **ScanGear CS 8.6.2.0a per Vista/7 a 64 bit** (`4200fvst648620a_64it.exe`). Se il suo INF usa `usbscan.sys` di Microsoft, il driver originale potrebbe installarsi su Windows 11. In quel caso potremmo **catturare il traffico USB reale**.

## Ambiente installato (31/10/2026)

- Ghidra 12.1.4 in `%USERPROFILE%\Tools\ghidra_12.1.4_PUBLIC` (REA 6.8.0 supporta solo la linea 12.1.x).
- JDK Temurin 25 (`JAVA_HOME`), Node.js 26.13 LTS, `rea-agents` 6.8.0 globale, registrato come MCP in Claude Code.
- Wireshark 4.6.9, USBPcap 1.5.4 (filtro attivo dopo il riavvio), 7-Zip 26.05.

## Fasi

0. **Strumenti**: JDK 21 (Temurin), Ghidra 11.x, REA (`morluto/rea`, con `GHIDRA_INSTALL_DIR` e `JAVA_HOME`), Wireshark + USBPcap, 7-Zip.
1. **Driver originale**: estrarre l'eseguibile *senza installarlo* e leggere INF e binari (TWAIN DS, eventuale minidriver WIA, file di calibrazione). Poi provare l'installazione su Windows 11 e una scansione da un'app TWAIN o WIA.
2. **Analisi statica (Ghidra + REA)**: trovare lo strato di I/O USB (`DeviceIoControl` con gli IOCTL di usbscan, `ReadFile`/`WriteFile` sui pipe bulk) e ricostruire:
   - set di comandi e registri;
   - sequenza di inizializzazione;
   - calibrazione (dark/shading);
   - tabelle del motore;
   - lampada e unità per trasparenti (TPU);
   - formato dei dati di scansione.
3. **Analisi dinamica** (se la fase 1 riesce): catture USBPcap di anteprima, riflessivo a 300/1200/3200 dpi, negativo e diapositiva, da confrontare con l'analisi statica.
4. **Implementazione**: libreria userspace (WinUSB, oppure `usbscan.sys` se il driver Canon resta installato), poi CLI e infine GUI o sorgente TWAIN/WIA.

## Fonti utili

- Thread sane-devel: [2010](https://alioth-lists.debian.net/pipermail/sane-devel/2010-September/027447.html), [2015](https://alioth-lists.debian.net/pipermail/sane-devel/2015-September/033909.html), [2015 (risposta)](https://alioth-lists.debian.net/pipermail/sane-devel/2015-September/033912.html)
- Log USB del 2007 (probabilmente non più online, da cercare su Wayback): `http://www.keenan.dk/rkimgz/canoscan4200FLogs.tar.bz`
- Note SANE: http://www.sane-project.org/unsupported/canon-4200f.html
