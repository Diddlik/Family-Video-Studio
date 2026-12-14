# 15 · Exportfreigabe in der Desktop-App

Status: ready-for-agent
Blocked by: Keine

- [Spezifikation](../spec.md) (User Stories 26–29)
- [Ticket 06](06-export.md) (Regeln aus dem Python-Vorläufer)

## Ist-Stand (Review 2026-12-14)

- `MainWindow.axaml.cs:1117` setzt `allowIncomplete = Warnings.Count > 0`. Bei Quelllücken wird also automatisch unvollständig exportiert, und der Standardexport ist nicht gesperrt.
- `ConcertExporter.cs:64` setzt `ExportApproval` erst beim Export. Eine ausdrückliche Freigabe der geprüften Fassung vor dem Export gibt es nicht.

## Abnahme

- [ ] Die Schaltfläche **Geprüfte Fassung freigeben** bindet die Freigabe an `draft.Digest`. Jede Änderung am Entwurf hebt die Freigabe auf, so wie heute schon in `FinalizeDraft`.
- [ ] Bei Quelllücken ist nur **Als unvollständig freigeben** möglich, nach einer Bestätigung mit Liste der Lücken. Der Export ist ohne passende Freigabe gesperrt. `ConcertExporter` lehnt einen fehlenden oder veralteten Digest ab.
- [ ] Freigabe und letzter Export bleiben beim Wiederöffnen erhalten, solange der Digest gleich ist.
- [ ] Tests prüfen den Export ohne Freigabe, mit veralteter Freigabe, mit Lücken und Standardfreigabe (alle abgelehnt) sowie mit Lücken und unvollständiger Freigabe (erlaubt).
