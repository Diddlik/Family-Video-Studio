# 16 · Vollständiger Konzertprofil-Validator in C#

Status: ready-for-agent
Blocked by: Keine

- [Spezifikation](../spec.md) (User Story 21, Implementierungsentscheidung „Regie und Validierung“)
- Referenz: `validate_draft` in `family_video_studio/concert_draft.py` (bis [Ticket 18](18-python-entfernen.md))

KI-Regie und Smart-Schnitt erzeugen Entwürfe automatisch. Ein unabhängiger Validator muss sie vor Vorschau und Export vollständig prüfen.

## Ist-Stand (Review 2026-12-14)

`ConcertDraftEngine.ValidateTimeline` prüft nur Abschnitte, Kürzungen und Zeitgrenzen. Diese Prüfungen fehlen:

- Medienreferenzen: Aufnahme, `SourceIndex`, `StreamIndex` und Dateikennung gegen den Synchronisationsstand.
- Liegt jeder Videoclip innerhalb der sicher synchronisierten Abdeckung seiner Quelle?
- Kontinuität des Master-Tons und Unabhängigkeit vom Bildschnitt.
- Gültigkeit der Helligkeitswerte.
- Die Prüfung von `draft.Digest` und `sync_digest`.

## Abnahme

- [ ] Ein Validator prüft alle oben genannten Punkte. Er läuft vor Vorschau und Export und nach jeder KI-Regie oder jedem Smart-Schnitt.
- [ ] Ein abgelehnter KI-Vorschlag wird nicht übernommen. Die Meldung nennt Zeitstelle und Grund.
- [ ] Tests mit absichtlich manipulierten Entwürfen prüfen jede Ablehnungsart, darunter einen KI-Vorschlag, der Musik kürzt oder eine unsichere Kamera verwendet.
