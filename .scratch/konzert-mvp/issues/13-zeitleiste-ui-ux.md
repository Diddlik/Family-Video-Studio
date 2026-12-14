# 13 · Zeitleiste: Bedienung und Leistung

Status: ready-for-agent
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

- [ ] Brushes, Pens und Texte werden gecacht. Gezeichnet wird nur der sichtbare Ausschnitt. Der Abspielkopf liegt auf einer eigenen, leichten Ebene. Eine 1-h-Projektdatei mit über 450 Clips bleibt beim Abspielen und Scrubben flüssig (Zeitmessung im Test oder Protokoll mit Frame-Zeiten).
- [ ] Der Zoom reicht bis auf Frame-Ebene. Dazu kommen „Zoom auf Auswahl“ und „Ganzes Projekt“. Beim Abspielen folgt die Ansicht dem Abspielkopf, und der Benutzer kann das abschalten.
- [ ] Die Master-Ton-Spur zeigt eine Wellenform. Die Kameraspuren zeigen beim Zoomen Vorschaubilder. Beide werden lokal gecacht, die Originale bleiben unverändert.
- [ ] Ziehen rastet an Abspielkopf, Schnittkanten, Szenengrenzen ([Ticket 11](11-ki-szenenerkennung.md)) und Auswahl ein. `Alt` hält das Einrasten an.
- [ ] Entfernte Bereiche werden ausdrücklich wiederhergestellt (Schaltfläche beim Überfahren oder Kontextmenü). `Strg+Y` / `Strg+Umschalt+Z` stellt wieder her.
- [ ] Beim Überfahren zeigen Griffe, Schnittkanten und Abschnitte einen Tooltip mit Aktion beziehungsweise Abschnittsart und Zeit. Die Abschnittsfarben sind klar unterscheidbar und haben eine Legende.
- [ ] Die vorhandenen Tests für Schnitt, Undo und Rolling-Edit bleiben grün. Dazu kommen Tests für Einrasten und Wiederholen.
