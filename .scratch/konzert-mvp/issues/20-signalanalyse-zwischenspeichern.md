# 20 · Signal-Analyse zwischenspeichern

Status: resolved
Blocked by: Keine
Priorität: hoch

## Befund (2026-12-14)

Vor jedem Smart- oder KI-Schnitt liest die App alle Kameras neu (Ton und Bild). Beim echten Projekt (Medien auf Netzlaufwerk) dauert das etwa 15 min (gemessen 919 s). Das Ergebnis lag nur im Arbeitsspeicher und wurde beim Öffnen des Projekts verworfen. Nach jedem App-Start wirkte der erste Klick deshalb wie aufgehängt.

## Abnahme

- [x] Die Analyse wird neben dem Projekt gespeichert (`<Projekt-ID>.signal-analysis.json`) und nach einem App-Start wiederverwendet.
- [x] Nach einer Neu-Synchronisation (anderer `sync_digest`) wird sie nicht verwendet.
- [x] Eine fehlende oder kaputte Datei führt zu einer neuen Analyse, nicht zu einem Fehler. Eine Formatversion verwirft Dateien eines älteren Analyseverfahrens.

## Ergebnis

- `MediaSignalAnalyzer.TryLoadCached`, `SaveCached` und `CachePath`, gleiches Muster wie der KI-Szenenkatalog (atomar über eine temporäre Datei).
- `MainWindow.RunAnalysisAndCutAsync` lädt die gespeicherte Analyse, bevor neu analysiert wird, und speichert neue Ergebnisse.
- Tests: `SignalAnalysisCacheTests` (3 Tests). `dotnet test`: 125/125 grün, Build ohne Warnungen.
- Nicht in der laufenden App geprüft.
