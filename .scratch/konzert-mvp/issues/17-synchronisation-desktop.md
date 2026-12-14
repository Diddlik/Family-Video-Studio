# 17 · Manuelle Synchronpunkte und Ersatzton in der Desktop-App

Status: ready-for-agent
Blocked by: Keine

- [Spezifikation](../spec.md) (User Stories 9–13)
- [Ticket 04](04-synchronisation-master-ton.md) (Regeln aus dem Python-Vorläufer)

## Ist-Stand (Review 2026-12-14)

`AudioSyncEngine` richtet die Aufnahmen aus und schätzt die Drift aus zwei Ankern. Diese Teile fehlen:

- Manuelle Synchronpunkte: Ein Punkt korrigiert den Offset, zwei korrigieren zusätzlich die Drift.
- Tonlücken im Master-Ton mit Ersatzkandidaten und ausdrücklicher Bestätigung. `MasterAudioReport` enthält nur `Segments`.
- Die Auswahl der bevorzugten Tonquelle und des Tonstreams in der UI.
- Eine sichtbare Markierung unsicherer Zuordnungen auf der Zeitleiste.

## Abnahme

- [ ] Unsichere Quelldateien sind auf der Zeitleiste markiert, mit Grund im Tooltip.
- [ ] Synchronpunkte lassen sich setzen: Abspielkopf in Projektzeit plus Zeit in der Quelldatei, alternativ gemeinsames Ausrichten zweier Kameras im Monitor. Danach wird neu berechnet.
- [ ] Tonlücken der bevorzugten Quelle erscheinen mit einem Ersatzvorschlag. Erst nach Bestätigung übernimmt der Master-Ton den Ersatz. Eine geänderte Synchronisation verlangt eine neue Bestätigung.
- [ ] Bevorzugte Tonquelle und Tonstream sind wählbar.
- [ ] Tests mit synthetischen Medien prüfen Offset und Drift durch manuelle Punkte, Lücke und bestätigten Ersatz sowie die ungültig gewordene Bestätigung.
