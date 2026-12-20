# 32 · Separate Tonspuren hinzufügen

Status: needs-info
Blocked by: Keine

- [Spezifikation](../spec.md)
- [Ticket 17](17-synchronisation-desktop.md) (Master-Ton und Ersatzton)

Der Benutzer möchte zusätzliche Tonspuren ins Projekt holen, zum Beispiel einen externen Rekorder, ein Ansteckmikrofon, Hintergrundmusik oder einen gesprochenen Kommentar.

## Ist-Stand (2026-12-20)

- Es gibt genau einen Ton: den Master-Ton aus der bevorzugten Tonquelle, mit bestätigtem Ersatz in Lücken (Ticket 17). Andere Aufnahmen liefern nur Bild oder Ersatzton.
- Der Export legt genau eine Tonspur unter das Bild (`ConcertExporter`, `-map 1:a:0`). Es wird nichts gemischt.
- Die Zeitleiste hat genau eine Tonzeile (A1).

## Offene Fragen (vor der Umsetzung klären)

1. Welche Arten von Tonspuren: synchroner Ton zum Konzert (Rekorder, Mikrofon), freie Musik oder Kommentar, oder beides?
2. Synchroner Ton: automatisch über den Ton ausrichten wie die Kameras (mit Drift und Synchronpunkten), oder nur von Hand platzieren?
3. Mischen oder ersetzen: läuft die neue Spur zusätzlich zum Master-Ton, oder kann sie ihn ganz oder abschnittsweise ersetzen?
4. Lautstärke: eine Lautstärke je Spur, oder Lautstärke-Keyframes; automatisches Absenken der Musik unter Sprache (Ducking)?
5. Verhalten bei Kürzungen: wird freie Musik mitgekürzt oder läuft sie durch, mit Ausblendung am Ende?
6. Export: alles in eine Stereospur gemischt, oder zusätzlich getrennte Tonspuren in der MP4?
7. Wie viele Spuren höchstens?

## Abnahme (vorläufig, wird nach den Antworten ergänzt)

- [ ] Eine Tondatei (WAV, MP3, M4A, FLAC) oder die Tonspur einer Videodatei lässt sich als eigene Spur hinzufügen und wieder entfernen.
- [ ] Jede Spur erscheint als eigene Zeile auf der Zeitleiste, mit Wellenform, Name, Stumm und Lautstärke.
- [ ] Vorschau und Export geben die Spuren gemischt mit dem Master-Ton wieder, ohne Versatz.
- [ ] Ältere Projekte ohne zusätzliche Spuren öffnen sich unverändert. Originaldateien werden nur gelesen.
- [ ] Tests mit synthetischen Tondateien prüfen Platzierung, Mischung im Export und das Öffnen älterer Projekte.
