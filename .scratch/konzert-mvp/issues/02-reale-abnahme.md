# 02 · CLI-Abnahme am realen Konzert

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)

Das Konzertmaterial liefert den Nachweis, auf dem die weitere Implementierung aufbaut.

## Abnahme

- [x] Alle drei Aufnahmen inventarisieren und gemeinsame Audioabschnitte prüfen.
- [x] Synchronität an einem Perspektivwechsel und mindestens einer Dateigrenze in der gerenderten Vorschau prüfen.
- [x] Fehlende Überlappung oder Zugriffsprobleme dokumentieren. Private Medien und Prüfartefakte verbleiben lokal.

## Ergebnis

Alle 49 Videodateien waren lesbar. Das Inventar enthält 44 MP4 mit H.264/AAC, vier MOV mit H.264/PCM und eine Handy-MP4 mit HEVC/AAC. Die Kopie enthielt keine MPG-Videos. Die durchgehende Handy-Tonspur diente als Master-Ton.

Der Abgleich über mehrere Frequenzbänder bestätigte alle vier MOV-Dateien und zwölf Dateien der MP4-Serie. Ein kurzer Clip um 165–168 s blieb unsicher. Für 31 Clips aus einem laut Zeitstempeln späteren Aufnahmeblock war im Masterfenster von 0 bis 1219,33 s keine gemeinsame Tonstelle nachweisbar.

Die 15-s-Vorschau enthält alle drei Perspektiven im Masterfenster 303,64–318,64 s. Der erste Perspektivwechsel liegt bei 4,00 s Vorschauzeit. Die MOV-Dateigrenze folgt bei 6,00 s. Dekodierte Frames vor und nach den Schnitten wurden den Quelldateien zugeordnet. Ein separater Audioabgleich an den verwendeten Kamerasegmenten ergab höchstens 5 ms Restversatz. Bei den Schnitten und der Dateigrenze blieb der dekodierte Master-Ton gegenüber der Quelle im Raster der 8-kHz-Prüfung ohne messbaren Versatz. Die vollständige MP4 ließ sich fehlerfrei dekodieren.

Sechs CLI-Tests bestanden. Der neue Regressionstest deckt verschiedene Tonpassagen mit derselben Gesamtlautstärke ab.
