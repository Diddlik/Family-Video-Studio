# ADR 0001: Lokales Browser-Studio als Oberfläche für die nächste Ausbaustufe

- **Status:** Abgelöst durch [ADR 0002](0002-windows-desktop-avalonia-libmpv.md) (ursprüngliche Entscheidung aus [Ticket 09](../../.scratch/konzert-mvp/issues/09-technologieentscheidung.md))
- **Datum:** 2026-12-13
- **Kontext:** Konzert-MVP abgeschlossen (Tickets 01–06); Vorbereitung der visuellen Zeitleiste ([Ticket 07](../../.scratch/konzert-mvp/issues/07-visueller-schnitt.md)) und des Helligkeitsausgleichs ([Ticket 08](../../.scratch/konzert-mvp/issues/08-helligkeitsausgleich.md)).

## Kontext

Family Video Studio läuft lokal unter Windows (RTX 3090 Ti, 24 GB VRAM). Die **Quelldateien** liegen auf einer lokalen Festplatte oder Netzwerkfreigabe (UNC-Pfade) und bleiben unverändert. Analyse, **Schnittentwurf**, Validierung und **Finalexport** bleiben vollständig lokal ohne Cloud-Dienste.

Der abgeschlossene Konzert-MVP besteht aus:

- einem getesteten Python-/FFmpeg-Backend (`projects.py`, `media.py`, `sync.py`, `project_sync.py`, `concert_draft.py`, `concert_render.py`, `studio.py`) mit 25 automatisierten Tests und ausschließlich NumPy sowie FFmpeg/FFprobe als Abhängigkeiten,
- einem lokalen Browser-Studio über Loopback (`127.0.0.1`) mit strikter Content-Security-Policy, HTTP-Range-Streaming für MP4-Vorschauen und serverseitiger Ordnernavigation für Laufwerke und UNC-Pfade (`web/index.html`, `web/studio.css`, `web/studio.js`).

Für die nächste Ausbaustufe stehen interaktivere Bearbeitungsfunktionen an:

1. **Aufnahmen** auf einer visuellen Zeitleiste mit Bildvorschau kürzen ([Ticket 07](../../.scratch/konzert-mvp/issues/07-visueller-schnitt.md)).
2. Helligkeit zwischen unterschiedlich belichteten **Aufnahmen** visuell mit Vorher-Nachher-Vorschau angleichen ([Ticket 08](../../.scratch/konzert-mvp/issues/08-helligkeitsausgleich.md)).

Es ist zu entscheiden, ob das lokale Browser-Studio weitergeführt, in eine Desktop-Shell verpackt oder durch eine native Windows-Desktop-Oberfläche abgelöst wird.

## Betrachtete Optionen

1. **Option A: Lokales Browser-Studio weiterentwickeln** (Python-/FFmpeg-Backend + lokale Web-Oberfläche auf `127.0.0.1`, schrittweise modularisiert).
2. **Option B: Desktop-Shell um das Browser-Studio** (z. B. Edge WebView2 über Tauri oder `pywebview` als Fenster um dasselbe Web-Frontend und Python-Backend).
3. **Option C: Native Windows-Desktop-Oberfläche** (z. B. Python + PySide6/Qt mit `libmpv`, oder WinUI 3 / WPF in .NET bzw. Rust-GUI mit Anbindung an das Python-/FFmpeg-Backend).

## Vergleich anhand der Bewertungskriterien

| Kriterium | Option A: Browser-Studio | Option B: Desktop-Shell (WebView2/Tauri) | Option C: Native Desktop-App (Qt / WinUI / Rust) |
| --- | --- | --- | --- |
| **Visuelle Zeitleiste** | Sehr gut mit `<canvas>`/SVG, DOM-Overlays, Pointer-Events und vorgerenderten Filmstrip-Thumbnails umsetzbar; bei 3 **Aufnahmen** problemlos flüssig. | Identisch zu Option A (gleiche Web-Engine). | Sehr gut (z. B. `QGraphicsView` oder Direct2D/Skia); erst bei sehr großen Projekten mit tausenden Clips spürbar im Vorteil. |
| **Flüssige Multicam-Vorschau** | Sehr gut mit lokalen H.264-Proxies pro **Aufnahme** und HTTP-Range-Streaming; ohne Proxies bremst das vollständige FFmpeg-Neurendern. | Identisch zu Option A; die Shell löst den Proxy-/Render-Engpass nicht. | Direktes Dekodieren nativer Codecs (z. B. MPG/HEVC/PCM über `libmpv`/MediaFoundation) möglich; echte driftkorrigierte Multi-Stream-Sync über mehrere **Quelldateien** ist jedoch aufwändig und fehleranfällig. |
| **Live-Helligkeitskorrektur** | Echtzeit-Vorschau (60 fps) und Vorher-Nachher-Vergleich einfach per CSS-Filter oder WebGL2-Canvas; Filterparameter müssen zum FFmpeg-Export kalibriert werden. | Identisch zu Option A. | Echtzeit per Shader/Direct2D möglich, aber deutlich höherer Einrichtungs- und Testaufwand; Kalibrierung gegen FFmpeg-Export bleibt ebenso nötig. |
| **Dateiauswahl & UNC-Zugriff** | Standard-Browser-Dialoge liefern keine UNC-/Vollpfade. Serverseitiger Picker über Python (`os.scandir`) funktioniert bereits für Laufwerke und UNC; kein Explorer-Komfort (Netzwerkumgebung, Favoriten, Drag-and-Drop mit Vollpfaden). Bei Bedarf optional durch lokalen Win32-Dateidialog aus dem Python-Prozess ergänzbar. | Nativer Windows-Dateidialog und Explorer-Integration direkt möglich. | Beste Integration: nativer Windows-Dateidialog, Schnellzugriff, Netzwerkumgebung und Drag-and-Drop mit vollständigen Pfaden. |
| **Wiederverwendung Python-/FFmpeg-Backend** | 100 % direkte Wiederverwendung aller Module, der HTTP-API und der 25 bestehenden Tests. Zukünftige lokale ML-Modelle (z. B. Vision, Whisper) bleiben im selben Ökosystem. | Hohe Wiederverwendung über lokale HTTP-API, aber zusätzliche Sidecar-/Prozess-Steuerung nötig. | PySide6: Fachmodule wiederverwendbar, HTTP-API und gesamte Web-UI entfallen. .NET/Rust: entweder doppelter Sprach-Stack mit IPC zum Python-Backend oder kostspielige Neuimplementierung. |
| **Aufwand für Umsetzung, Betrieb & Updates** | Geringster Aufwand: keine zusätzliche GUI-Runtime, keine Packaging-Toolchain, schneller Änderungszyklus, einfache HTTP-/DOM-Tests. | Mittlerer Zusatzaufwand für Prozesslebenszyklus, Packaging und WebView-Debugging ohne funktionalen Zugewinn bei Timeline/Vorschau. | Hoher Aufwand: Neubau der kompletten Oberfläche, schwere Binärabhängigkeiten (z. B. Qt6/`libmpv`) oder zwei Toolchains, aufwändigere UI-Tests. |

### Zentrale technische Erkenntnis

Der maßgebliche Engpass für eine flüssige Bearbeitung im aktuellen MVP ist nicht die Browser-Oberfläche, sondern die bisherige Vorschau-Pipeline: `concert_render.py` rendert bei jeder Änderung die gesamte **Schnittfassung** aus den Originaldateien neu in eine MP4. Ein Wechsel auf eine Desktop-Oberfläche würde dieses Problem bei 49 über eine UNC-Freigabe verteilten **Quelldateien** mit individueller Uhrdrift nicht automatisch beseitigen. Lokale Proxies und Thumbnails pro **Aufnahme** lösen die Reaktionszeit direkt an der Ursache und lassen sich auf der vorhandenen RTX 3090 Ti perspektivisch sogar hardwarebeschleunigt (NVENC) erzeugen.

## Entscheidung

**Family Video Studio bleibt für die nächste Ausbaustufe beim lokalen Browser-Studio auf Basis des bestehenden Python-/FFmpeg-Backends (Option A).**

Ergänzende Leitplanken:

1. **Backend als einzige fachliche Wahrheit:** Validierung (**Konzertprofil**, **Master-Ton**, Zeitgrenzen), **Exportfreigabe** und **Finalexport** aus den Originalen bleiben vollständig im Python-/FFmpeg-Backend.
2. **Interaktive Vorschau von verbindlichem Render trennen:** Für flüssiges Scrubbing, visuelles Schneiden und Live-Helligkeitsanpassungen nutzt das Browser-Studio lokale Hilfsmedien (Proxies/Thumbnails) und Live-Filter im Browser. Vor der **Exportfreigabe** und beim **Finalexport** erzeugt weiterhin FFmpeg die verbindliche Ausgabe aus den unveränderten **Quelldateien**.
3. **Web-Frontend ohne schweren Stack modularisieren:** `studio.js` (aktuell über 800 Zeilen) wird bei der Umsetzung der nächsten Tickets in kleine, direkt vom Browser ladbare ES-Module (z. B. Zeitleiste, Vorschau, Projekt-UI) gegliedert, ohne zunächst einen Node-/Bundler-Build-Schritt zu erzwingen.
4. **UNC-Komfort gezielt im Bestand verbessern:** Statt die Plattform wegen der Dateiauswahl zu wechseln, kann der bestehende Dateidialog bei Bedarf um gemerkte Ordner/UNC-Favoriten oder optional einen lokal über Python geöffneten Windows-Dateidialog ergänzt werden.

## Folgen für die nächsten Tickets

- **[Ticket 08 · Helligkeit zwischen Aufnahmen angleichen](../../.scratch/konzert-mvp/issues/08-helligkeitsausgleich.md):**
  - Die Helligkeitskorrektur wird pro **Aufnahme** im Projekt gespeichert und geht in den Digest des **Schnittentwurfs** ein, sodass jede Änderung eine neue **Exportfreigabe** verlangt.
  - Die Live-Vorher-Nachher-Vorschau erfolgt im Browser (CSS/Canvas/WebGL) ohne sofortiges Neurendern; die Parameter werden reproduzierbar auf den FFmpeg-Filter in `concert_render.py` abgebildet, sodass gerenderte Vorschau und **Finalexport** übereinstimmen.
  - Die **Quelldateien** bleiben unverändert.
- **[Ticket 07 · Aufnahmen auf einer visuellen Zeitleiste schneiden](../../.scratch/konzert-mvp/issues/07-visueller-schnitt.md):**
  - Die visuelle Zeitleiste wird im Browser-Studio (Canvas/DOM mit Pointer-Events, Zoom, Abspielkopf und Rückgängig-Funktion) auf einer modularisierten ES-Modul-Struktur umgesetzt.
  - Für flüssige Bildvorschau beim Ziehen und Scrubben sind lokale Thumbnails bzw. Proxies pro synchronisierter **Aufnahme** vorzusehen, ohne den Original-Renderpfad für den **Finalexport** zu verändern.
  - Vor der Implementierung ist fachlich zu klären, wann eine Kürzung nur die Bildabdeckung einer einzelnen **Aufnahme** betrifft und wann sie den gesamten Konzertablauf (unter Wahrung von Musikschutz und **Master-Ton**) verkürzt.
- **Spätere Ausbaustufen (`konzept.md`):**
  - Das lokale Python-Ökosystem bleibt ohne Sprachbruch offen für lokale Analyse- und KI-Modelle auf der RTX 3090 Ti.

## Bedingungen für eine Neubewertung

Diese Entscheidung sollte wieder geöffnet werden, wenn im realen Einsatz eine der folgenden Grenzen erreicht wird:

- Der Browser-Medienstack reicht trotz lokaler Proxies nicht für flüssige Multicam-Wiedergabe (z. B. bei mehr als drei parallelen Streams oder 10-Bit-HDR-Farbmanagement).
- Es wird eine reine Doppelklick-Windows-App ohne Python-/Browser-Start oder intensives Explorer-Drag-and-Drop mit Originalpfaden zur harten Anforderung. (In diesem Fall wäre zuerst Option B als dünne WebView2-Hülle um das bestehende Web-Studio zu prüfen, bevor ein nativer Neubau nach Option C erwogen wird.)
