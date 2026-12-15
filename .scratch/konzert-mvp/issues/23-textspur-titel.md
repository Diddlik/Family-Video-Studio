# 23 · Textspur mit Titeln und Live-Vorschau

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)
- Entscheidungen aus der Befragung vom 2026-12-15 (Q1–Q15)

## Ziel

Eigene Texte (vom Nutzer geschrieben, nie von der App erzeugt) als Titel über dem Video, auf einer eigenen Textspur der Zeitleiste. Vorschau und Export zeigen den Text gleich, weil beide über libass rendern (ASS-Untertitel: mpv in der Vorschau, ffmpeg-Filter `ass` im Export).

## Abnahme

- [x] Titel liegen im Entwurf (`draft.titles`): Text, Start und Ende in **Konzertzeit**, Stil. Sie wandern beim Kürzen mit ihrem Inhalt. Ein Titel ganz in einem herausgeschnittenen Teil wird nicht gezeigt, bleibt aber erhalten.
- [x] Stil: Windows-Schrift, Größe, Farbe, fett, kursiv, Kontur, Schatten, Kasten, Ausrichtung, Position. Stilvorlagen Kinotitel, Untertitel, Bauchbinde. Standard 3 s, Ein- und Ausblenden je 0,3 s.
- [x] Textspur in der Zeitleiste: Doppelklick legt einen Titel an, Ziehen verschiebt, Ränder ändern die Dauer, Entf löscht. Überlappende Titel erlaubt.
- [x] Titel-Panel in der Seitenleiste für den gewählten Titel.
- [x] Live-Monitor zeigt die Titel (gekürzt und Original).
- [x] Export brennt die Titel ein, ohne zusätzlichen Kodierdurchgang.
- [x] Änderungen an Titeln heben die Freigabe auf (Digest), Rückgängig/Wiederholen gilt auch für Titel. Entwürfe ohne Titel behalten ihren Digest.
- [x] Tests: ASS-Erzeugung mit Zeitabbildung über Kürzungen, Digest, Export mit eingebranntem Text.

## Ergebnis

- Core `Titles.cs`: `TitleSpan` (Konzertzeit), `TitleStyle` mit Vorlagen Kinotitel, Untertitel, Bauchbinde. `TitleRenderer` bildet Titel über die Filmstücke auf Filmzeit ab (über Kürzungen hinweg zusammenhängend, Ein-/Ausblenden nur am echten Anfang/Ende) und schreibt ASS (Bezugsgröße 1920×1080, Kasten über BorderStyle 3).
- `DraftDocument.Titles` (null ohne Titel), `ConcertDraftEngine.SetTitles` (atomar, Prüfung von Länge, Lage und Stil), Digest nur mit Titeln erweitert, Rückgängig über `DraftSnapshot`, Neusynchronisieren übernimmt Titel und schneidet sie auf die neue Zeitachse zu.
- Export: Titel werden beim Kodieren jedes Clips mit dem ffmpeg-Filter `ass` eingebrannt (Clip auf seine Filmzeit verschoben), kein Zusatzdurchgang.
- Desktop: Textspur „T“ unter den Abschnitten (Doppelklick neu, Ziehen, Ränder, Entf, Einrasten, ausgeblendete Titel blass), Titel-Panel in der Seitenleiste (Text, Vorlage, Schrift aus den Windows-Schriften, Größe, Farben, Fett/Kursiv, Kontur, Schatten, Kasten mit Deckkraft, Ausrichtung, Position, Ein-/Ausblenden, „An Abspielkopf“, Löschen), Änderungen nach 400 ms Tipp-Pause als ein Rückgängig-Schritt. Live-Monitor lädt die Titel als ASS (`sub-files`), Änderungen nur per `sub-reload`.
- Geprüft: 6 neue Tests (Zeitabbildung über Kürzung und Kamerawechsel, ASS-Ausgabe und Maskierung, Kasten, Digest/Freigabe/Rückgängig, Export mit Pixelprüfung des eingebrannten Titels). libmpv mit EDL und ASS als PNG gerendert: Titel erscheint wie im ffmpeg-Export. 158 Tests grün, Desktop-Build ohne Warnungen.
- Nicht geprüft: Bedienung in der laufenden App (Textspur ziehen, Panel).
- Position bezieht sich auf das 16:9-Bild; bei Quellen in anderem Seitenverhältnis kann die Vorschau leicht von der Exportlage abweichen.
