# 25 · Titelkarten am Anfang und Ende, MP4-Vorschaubild

Status: resolved
Blocked by: [24](24-keyframes-platzieren.md)

## Abnahme

- [x] Titelkarte am Filmanfang, optional Abspann am Ende; an Filmanfang bzw. -ende gebunden.
- [x] Hintergrund: eigenes Bild, Standbild aus dem Video oder Farbe/Verlauf; optional Ken-Burns-Bewegung mit Keyframes.
- [x] Ton: Standard „liegt über dem Filmanfang“ (Konzertton läuft, Film wird nicht länger); wählbar „eigene Karte mit Stille“ (Film wird länger).
- [x] Das Kartenbild wird als Vorschaubild (attached picture) in die MP4 eingebettet.
- [x] Vorschau im Live-Monitor, Export, Tests.

## Ergebnis

- Core: `TitleCard` (Text mit Titelstil, Dauer, Blende, Ton „über dem Film“ oder „allein mit Stille“, Hintergrund Farbe, Verlauf, eigenes Bild oder Standbild einer Kamera, Ken Burns mit Anfangs- und Endansicht und Kurve). `DraftDocument.Intro`/`Outro`, im Digest nur wenn vorhanden (alte Freigaben bleiben gültig), Rückgängig über `DraftSnapshot`, Prüfung in `SetCards`/`Seal`. Neu synchronisieren behält die Karten; ein Standbild außerhalb des Konzerts wird zum Verlauf.
- Rendering: `TitleCardRenderer` erzeugt die Karte als Video mit Transparenz (FFV1, yuva420p): Hintergrund, Ken Burns per `zoompan` auf doppelter Auflösung, Text per libass, Blende als Alpha. Export, Monitor-Vorschau und MP4-Vorschaubild nutzen dieselbe Ebene.
- Export: Karten über dem Film werden auf die betroffenen Clips gelegt (Titel bleiben oben), der Film bleibt gleich lang. Karten mit Stille werden als eigene Clips vor/nach dem Film eingefügt, mit genau passender Stille. Die Titelkarte (sonst der Abspann) ist das Vorschaubild der MP4 (`attached_pic`). Lückenzeiten berücksichtigen eine vorangestellte Karte.
- Live-Monitor: `CardPreviewRenderer` rechnet die Karte in 640×360 (über dem Film mit dem Film darunter) im Hintergrund und speichert sie im Cache. `MpvEdlBuilder` ersetzt damit den Filmanfang/-ende oder setzt sie davor/dahinter (Ton: Stille), die Zeitleiste bleibt in Konzertzeit. Nur in der geschnittenen Fassung.
- Desktop: Knöpfe „Titelkarte …“ und „Abspann …“; Fenster mit Text, Stil-Vorlage, Schrift, Größe, Farbe, Position, Hintergrund (Farbe/Verlauf/Bild wählen/Bild am Abspielkopf), Ken Burns (Zoom und Ausschnitt am Anfang und Ende, Kurve), Dauer, Blende, Ton, und einem mit ffmpeg gerechneten Vorschaubild.
- Tests: 10 neue (Zeiten, Ken-Burns-Ausdruck, Kartentext, Bild mit Ken Burns und Transparenz, Filmstücke unter der Karte, EDL über/vor dem Film, Digest/Rückgängig/Prüfung, Export über dem Film mit Cover, Export mit Stille vorn und hinten, Monitor-Vorschau mit Cache). 173 Tests grün, Build ohne Warnungen, App startet. Mit echtem Material (Standbild, Ken Burns, Text) in Speicher geprüft, Ausgabe gelöscht.
- Nicht geprüft: Bedienung des Fensters und die Monitor-Vorschau in der laufenden App. Die Monitor-Vorschau einer Karte über dem Film braucht bei 4K-Quellen etwa 10 s; bis dahin zeigt der Monitor den Film ohne Karte. Die ungeschnittene Ansicht zeigt keine Karten.
