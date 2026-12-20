# 28 · Monitor bei kleinem Fenster nicht quetschen

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)

Bei kleiner Fenstergröße wird der Videomonitor zusammengedrückt, weil Seitenleiste, Multicam-Leiste und Zeitleiste ihren Platz behalten.

## Befund vorher (Bildschirmfotos am 2026-12-21)

- 1280 × 720: Der Monitor hatte keine Höhe mehr. Multicam-Leiste und Transportleiste lagen über der Werkzeugleiste der Zeitleiste. „Freigeben“ und „Exportieren“ waren oben abgeschnitten.
- 1600 × 900: Der Monitor war etwa 70 px hoch. „Exportieren“ war abgeschnitten.

## Umsetzung

- Monitorbereich und Zeitleiste teilen sich die Höhe im Verhältnis 3 : 2. Der Monitor hat mindestens 160 px, der Monitorbereich mindestens 300 px, die Zeitleiste 190 bis 460 px. Ein Ziehgriff dazwischen verteilt den Platz von Hand. Die Spuren scrollen, wenn sie nicht passen.
- Die Werkzeugleiste der Zeitleiste bricht als ein Block um (zwei statt drei Zeilen bei 1280 px).
- Ist der mittlere Bereich niedriger als 560 px, zeigt die Multicam-Leiste nur Namen und Zustand ohne Bilder; Klick und 1–9 wirken wie vorher.
- Kopfzeile: „Ordner“, „Projektliste aktualisieren“, „Speichern unter“ und „Versionen“ stehen im Menü „Projekt ▾“; Titelkarte, Abspann, Übergänge und Tonspuren im Menü „Gestaltung ▾“. „+ Neues Projekt“, „Fassung freigeben“ und „Exportieren“ bleiben sichtbar. Unter 1500 px Breite fällt der Untertitel weg.
- Mindestgröße des Fensters: 1280 × 720 (außen).
- Das Seitenverhältnis des Bildes hält mpv selbst (schwarze Ränder).

## Abnahme

- [x] Der Monitor behält sein Seitenverhältnis und eine Mindesthöhe. Fehlt Platz, geben zuerst Multicam-Leiste und Zeitleiste nach; die Seitenleiste scrollt.
- [x] Ab 1280 × 720 sind alle Knöpfe sichtbar; kleiner lässt sich das Fenster nicht ziehen.
- [x] Geprüft mit Bildschirmfotos bei 1280 × 720, 1600 × 900, 2560 × 1440 und der Mindestgröße (Kopie des Projekts; die Fotos wurden danach gelöscht, weil sie private Aufnahmen zeigen). Das Menü „Gestaltung“ öffnet sich mit aktiven Einträgen (UI Automation).
- [ ] Bei 1280 × 720 zeigt die Zeitleiste ohne Ziehen nur zwei Spuren und die Transportleiste bricht in zwei Zeilen um. Das ist bedienbar, aber eng. Von Hand prüfen (Ticket 29).
