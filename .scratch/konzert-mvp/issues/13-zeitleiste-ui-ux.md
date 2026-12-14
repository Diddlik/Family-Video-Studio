# 13 · Zeitleiste: Bedienung und Leistung

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)
- [Ticket 07](07-visueller-schnitt.md) (Funktionsumfang des Browser-Vorläufers)

Die Skia-Zeitleiste (`desktop/FamilyVideoStudio.Desktop/Controls/TimelineControl.cs`) soll bei einem einstündigen Konzert flüssig und framegenau bedienbar sein.

## Review-Befunde (2026-12-14)

**Leistung**
- `Render` erzeugt bei jedem Zeichnen neue Brushes, Pens und `FormattedText`. Es zeichnet alle Clips, Quellen und Abschnitte, auch die außerhalb des sichtbaren Bereichs. Bei 1 h und 8-s-Einstellungen sind das über 450 Clips pro Spur.
- Jede Bewegung des Abspielkopfs während der Wiedergabe zeichnet die ganze Zeitleiste neu (`PlayheadFrame` → `InvalidateVisual`).

**Bedienung**
- Der Zoom endet bei 16×. Bei 1 h Konzertdauer bleiben das mehrere Frames pro Pixel, ein framegenauer Schnitt ist nicht möglich.
- Beim Abspielen folgt die Ansicht dem Abspielkopf nicht (kein Auto-Scroll).
- Es gibt keine Tonwellenform des Master-Tons und keinen Filmstreifen mit Vorschaubildern. Der Browser-Vorläufer hatte einen Filmstreifen (Ticket 07), das ist also ein Rückschritt. Ohne Wellenform lassen sich Applaus und Ansagen kaum präzise kürzen.
- Es gibt kein Einrasten an Abspielkopf, Schnittkanten, Szenengrenzen und Auswahl.
- Ein einfacher Klick auf einen entfernten Bereich stellt ihn sofort wieder her (`TimelineControl.cs:687–691`). Das passiert leicht aus Versehen.
- Es gibt nur Rückgängig, kein Wiederholen.
- Die Griffe für Anfang und Ende und die Schnittkanten haben überlappende Trefferzonen. Welche Aktion ein Ziehen auslöst, ist nicht erkennbar (nur der Cursor `SizeWestEast`).
- Die Abschnittsleiste hat keine Beschriftung und keinen Tooltip. Die Farben für Ansage, Applaus und Pause sind kaum zu unterscheiden.

## Abnahme

- [x] Brushes, Pens und Texte werden gecacht. Gezeichnet wird nur der sichtbare Ausschnitt. Der Abspielkopf liegt auf einer eigenen, leichten Ebene. Eine 1-h-Projektdatei mit über 450 Clips bleibt beim Abspielen und Scrubben flüssig (Zeitmessung im Test oder Protokoll mit Frame-Zeiten).
- [x] Der Zoom reicht bis auf Frame-Ebene. Dazu kommen „Zoom auf Auswahl“ und „Ganzes Projekt“. Beim Abspielen folgt die Ansicht dem Abspielkopf, und der Benutzer kann das abschalten.
- [x] Die Master-Ton-Spur zeigt eine Wellenform. Die Kameraspuren zeigen beim Zoomen Vorschaubilder. Beide werden lokal gecacht, die Originale bleiben unverändert.
- [x] Ziehen rastet an Abspielkopf, Schnittkanten, Szenengrenzen ([Ticket 11](11-ki-szenenerkennung.md)) und Auswahl ein. `Alt` hält das Einrasten an.
- [x] Entfernte Bereiche werden ausdrücklich wiederhergestellt (Schaltfläche beim Überfahren oder Kontextmenü). `Strg+Y` / `Strg+Umschalt+Z` stellt wieder her.
- [x] Beim Überfahren zeigen Griffe, Schnittkanten und Abschnitte einen Tooltip mit Aktion beziehungsweise Abschnittsart und Zeit. Die Abschnittsfarben sind klar unterscheidbar und haben eine Legende.
- [x] Die vorhandenen Tests für Schnitt, Undo und Rolling-Edit bleiben grün. Dazu kommen Tests für Einrasten und Wiederholen.

## Ergebnis

- Core (testbar, ohne Avalonia): `TimelineViewport` (sichtbarer Ausschnitt, Zoom von „ganzes Projekt“ bis 24 px je Frame, Zoom um den Mauszeiger, Zoom auf Bereich, Auto-Follow mit Umblättern, Linealraster bis auf Frames), `TimelineCulling` (binäre Suche nach den sichtbaren Spannen, Prüfung auf sortiert und überlappungsfrei), `TimelineSnapping` (Abspielkopf, Auswahl, Kanten entfernter Bereiche, Schnittkanten, Szenengrenzen; Toleranz 8 px, eigene Startposition ausgenommen), `EditHistory<T>` (Rückgängig/Wiederholen, neue Änderung leert den Wiederholen-Stapel), `WaveformPeaks`/`WaveformBuilder`/`WaveformCache`/`TimelineWaveform` (Spitzenwerte 100 je Sekunde aus ffmpeg-PCM, gestreamt, lokal unter `%LOCALAPPDATA%\FamilyVideoStudio\cache\waveforms`, Schlüssel aus Pfad, Größe, Änderungszeit und Stream), `ThumbnailPlanner`/`ThumbnailCache<T>`/`ThumbnailDiskStore` (festes Raster je Zoomstufe, LRU mit 400 Bildern, höchstens 2 ffmpeg-Aufrufe gleichzeitig, neueste Anfrage zuerst, aus dem Bild gescrollte Anfragen werden verworfen, JPEG-Kopien unter `...\cache\thumbnails`), `FrameGrabber.GrabSourceFrameJpegAsync`, `TimeFormat.Timecode`. Originaldateien werden nur gelesen.
- `TimelineControl`: alle Brushes und Pens sind statisch und unveränderlich, Texte liegen in einem Cache. Gezeichnet werden nur die sichtbaren Clips, Tonsegmente, entfernten Bereiche und Abschnitte. Der Abspielkopf ist eine eigene Ebene (`PlayheadLayer`); seine Bewegung zeichnet die Spuren nicht neu. Die Zeitleiste scrollt horizontal selbst (eigene Bildlaufleiste, Spurköpfe bleiben stehen). Strg+Mausrad zoomt um den Mauszeiger, Umschalt+Mausrad blättert, `+`/`−` zoomen um den Abspielkopf. Wellenform auf A1, Vorschaubilder auf den Kameraspuren ab etwa einem Bild je 60 s (asynchron, Neuzeichnen gebündelt). Einrasten beim Ziehen von Anfang/Ende, Schnittkanten, Auswahl und beim Scrubben, mit gelber Linie und Beschriftung des Ziels; `Alt` hält es an. Ein Klick in einen entfernten Bereich setzt nur den Abspielkopf; wiederhergestellt wird über die Schaltfläche „↺ Wiederherstellen“ beim Überfahren oder den neuen Eintrag im Rechtsklickmenü. Tooltips für Anfangs-/Endgriff, Schnittkanten, entfernte Bereiche und Abschnitte (Aktion bzw. Art, Timecode, Dauer). Getrennte Trefferzonen: Griffe nur über der Griffbreite plus 3 px, Schnittkanten ±5 px, der jeweils getroffene Teil wird hervorgehoben. Abschnittsfarben Musik grün, Ansage blau, Applaus orange, Pause violett, unmarkiert grau, mit Beschriftung im Balken und Legende unter der Zeitleiste.
- `MainWindow`: Zoomleiste „Ganzes Projekt“, „Zoom auf Auswahl“, „−“, „+“, „Frames“, Anzeige der sichtbaren Dauer, Schalter „Abspielkopf folgen“. Knopf „↪ Wiederholen“, `Strg+Y` und `Strg+Umschalt+Z`. Fehlgeschlagenes Rückgängig/Wiederholen legt den Schritt zurück. Die Wellenform wird beim Öffnen und nach der Synchronisation im Hintergrund berechnet, Szenengrenzen kommen aus dem gecachten KI-Szenenkatalog (Ticket 11), sonst gibt es keine.
- Tests: `TimelineTests.cs` mit 34 Testfällen (Zoom bis Frame-Ebene, Zoom-Anker, Zoom auf Auswahl, Auto-Follow, Lineal, Culling, Einrasten, Wiederholen, Wellenform aus Samples, Streaming, Cache und echter Datei, Vorschaubild-Cache, Plattencache, Raster, Quellzeit, Bild aus echter Datei mit unverändertem Original, Timecode, Leistung). `dotnet build desktop/FamilyVideoStudio.sln`: 0 Warnungen, 0 Fehler. `dotnet test desktop/FamilyVideoStudio.sln`: 117 von 117 bestanden (die vorhandenen Tests für Schnitt, Undo und Rolling-Edit eingeschlossen).
- Leistung, synthetisches 1-h-Projekt (25 fps, 515 Clips à 7 s, 3 Kameras, 120 Abschnitte, 30 entfernte Bereiche, Wellenform über die ganze Stunde), 1400 × 260 px, echtes Skia-Rastern über `RenderTargetBitmap` (`dotnet run -c Release --project desktop/tools/TimelineBench`, Mittel / p95 aus 200 Durchläufen):

  | Ansicht | Sichtbare Clips | Spuren neu zeichnen | Nur Abspielkopf |
  |---|---|---|---|
  | Ganzes Projekt (1×) | 515 | 6,3 / 9,6 ms | 0,09 / 0,22 ms |
  | 8× | 67 | 4,0 / 4,7 ms | 0,06 / 0,15 ms |
  | 64× | 11 | 2,5 / 3,2 ms | 0,05 / 0,05 ms |
  | Frame-Ebene (1725×) | 3 | 2,0 / 3,2 ms | 0,05 / 0,05 ms |

  Vorher (alter Stand 63d8efc, gleiches Projekt ohne Wellenform, gleiches Messprogramm): 1× 13,8 / 22,2 ms, 8× 5,1 / 12,2 ms, 16× 16,2 / 24,3 ms, und jede Bewegung des Abspielkopfs kostete genauso viel, weil sie alles neu zeichnete. Der Test `Visible_part_of_a_one_hour_project_with_over_450_clips_is_found_in_microseconds` misst Culling und Wellenformspalten je Bild: 247 µs (1×), 228 µs (8×), 56 µs (64×), 29 µs (Frame-Ebene); eine Einrast-Abfrage gegen 577 Ziele 0,12 µs (Debug-Build, eine Messung).
- App per `dotnet run --project desktop/FamilyVideoStudio.Desktop` gestartet: Hauptfenster „Family Video Studio“ kommt ohne Ausnahme hoch und reagiert, danach beendet.
- Nicht interaktiv geprüft: Bedienung mit einem echten Projekt (Ziehen mit Einrasten und `Alt`, Hover-Schaltfläche und Tooltips, Auto-Follow während der Wiedergabe, Bildlaufleiste, Wellenform und Vorschaubilder aus echten Konzertdateien, Wiederholen über die Tastatur). Die Messung läuft auf der CPU ohne Fenster; in der App rastert der Compositor, die Werte sind also eine obere Schranke für das Zeichnen, nicht gemessene Frame-Zeiten der laufenden App.
- Offen: Vorschaubilder nutzen schnelles Suchen in ffmpeg und können bis zu einem Bruchteil einer Sekunde neben dem genauen Frame liegen. Die Wellenform zeigt Spitzen in 10-ms-Stufen; auf Frame-Ebene ist das grob, aber für Applaus und Ansagen ausreichend. Szenengrenzen gibt es nur, wenn ein KI-Szenenkatalog berechnet wurde. Während der Wiedergabe springt die Ansicht zurück zum Abspielkopf, wenn der Benutzer wegscrollt, solange „Abspielkopf folgen“ an ist. Die Caches unter `%LOCALAPPDATA%` werden nicht automatisch aufgeräumt.
