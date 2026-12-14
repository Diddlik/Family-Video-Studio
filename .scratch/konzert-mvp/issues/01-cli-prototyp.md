# 01 · CLI-Prototyp mit synthetischen Aufnahmen

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)

Ein lokales Python-Kommando inventarisiert geordnete Quelldateien pro Aufnahme, prüft deren Zeitbasis, richtet sie anhand gemeinsamer Audioabschnitte aus und rendert eine kurze Multicam-Vorschau.

## Abnahme

- [x] Inventar nennt pro Quelldatei Pfad, Zeitbasis, Dauer und verfügbare Streams oder einen konkreten Lesefehler.
- [x] Der Bericht zeigt ermittelte Offsets und kennzeichnet unsichere Zuordnungen.
- [x] Die Vorschau verwendet mindestens zwei Perspektiven mit durchgehendem Master-Ton und kann eine Dateigrenze überqueren.
- [x] CLI-Tests mit synthetischen Medien prüfen Offsets, Perspektivwechsel, Dateigrenze und unveränderte Originale.

## Ergebnis

`python -m family_video_studio` stellt `inventory`, `sync` und `preview` bereit. [Einstieg und Grenzen des Prototyps](../../../README.md).

Fünf CLI-Tests mit Python 3.14.5 und FFmpeg/FFprobe N-112534 bestanden. Sie prüfen Inventar und Lesefehler, Zuordnungen mit zwei bekannten Offsets, unsicheren Ton, Perspektivwechsel und Dateigrenzen in der MP4, durchgehenden Master-Ton, Prüfsummen der Quelldateien, Schutz vor Überschreiben und CLI-Hilfe bei umgeleiteter Ausgabe. Die Prüfung mit Originalaufnahmen bleibt bei [Ticket 02](02-reale-abnahme.md).
