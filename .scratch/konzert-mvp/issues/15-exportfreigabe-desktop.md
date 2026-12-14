# 15 · Exportfreigabe in der Desktop-App

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md) (User Stories 26–29)
- [Ticket 06](06-export.md) (Regeln aus dem Python-Vorläufer)

## Ist-Stand (Review 2026-12-14)

- `MainWindow.axaml.cs:1117` setzt `allowIncomplete = Warnings.Count > 0`. Bei Quelllücken wird also automatisch unvollständig exportiert, und der Standardexport ist nicht gesperrt.
- `ConcertExporter.cs:64` setzt `ExportApproval` erst beim Export. Eine ausdrückliche Freigabe der geprüften Fassung vor dem Export gibt es nicht.

## Abnahme

- [x] Die Schaltfläche **Geprüfte Fassung freigeben** bindet die Freigabe an `draft.Digest`. Jede Änderung am Entwurf hebt die Freigabe auf, so wie heute schon in `FinalizeDraft`.
- [x] Bei Quelllücken ist nur **Als unvollständig freigeben** möglich, nach einer Bestätigung mit Liste der Lücken. Der Export ist ohne passende Freigabe gesperrt. `ConcertExporter` lehnt einen fehlenden oder veralteten Digest ab.
- [x] Freigabe und letzter Export bleiben beim Wiederöffnen erhalten, solange der Digest gleich ist.
- [x] Tests prüfen den Export ohne Freigabe, mit veralteter Freigabe, mit Lücken und Standardfreigabe (alle abgelehnt) sowie mit Lücken und unvollständiger Freigabe (erlaubt).

## Ergebnis

- `ConcertDraftEngine.ApproveExport(project, incomplete)` bindet die Freigabe an `draft.Digest`. Bei Quelllücken ist nur die unvollständige Freigabe möglich, ohne Lücken nur die vollständige (Fehlermeldungen wie im Python-Vorläufer). `IsExportApproved` prüft gespeicherten Digest, neu berechneten Digest und den zum Lückenstand passenden Modus. `DescribeSourceGaps` liefert die Lückenliste für die Bestätigung. Jede Entwurfsänderung hebt die Freigabe wie bisher in `FinalizeDraft` auf.
- `ConcertExporter.ExportMp4Async` hat keinen `allowIncomplete`-Schalter mehr. Er lehnt fehlende, veraltete oder unpassende Freigaben vor dem Rendern ab, übernimmt den Modus aus der Freigabe und überschreibt `ExportApproval` nicht mehr.
- `MainWindow`: Schaltfläche **Geprüfte Fassung freigeben** bzw. **Als unvollständig freigeben** (mit Bestätigungsdialog und Lückenliste), Finalexport nur mit gültiger Freigabe aktiv, Statusanzeige für Freigabe und letzten Export zum aktuellen Digest. Freigabe und letzter Export liegen im Projekt-JSON und bleiben beim Wiederöffnen erhalten.
- Tests in `desktop/FamilyVideoStudio.Tests/ExportApprovalTests.cs` (7 neue Tests): ohne Freigabe, mit veralteter Freigabe, mit manipuliertem Entwurf, mit Lücken und Standardfreigabe (alle abgelehnt), ohne Lücken als unvollständig (abgelehnt), mit Lücken und unvollständiger Freigabe (Export erlaubt, übersteht Wiederöffnen), Standardfreigabe ohne Lücken (Export erlaubt). Der bestehende Exporttest gibt jetzt vor dem Export frei.
- `dotnet build desktop/FamilyVideoStudio.sln`: 0 Warnungen, 0 Fehler. `dotnet test desktop/FamilyVideoStudio.sln`: 19/19 grün.
- Nicht manuell geprüft: Die neue Schaltfläche und der Bestätigungsdialog wurden nicht in der laufenden App geklickt.

## Offene Punkte (Code-Review, Branch `fix/review-migration`)

- ~~Die Freigabe verlangt keine geprüfte Vorschau (US 28, Python `studio.py` 253–256).~~ Behoben: `ConcertDraftEngine.MarkPreviewChecked` setzt `draft.Preview = draft.Digest`, sobald die EDL-Wiedergabe der aktuellen Fassung startet (mit Kürzungen nur im Modus „Gekürzt“). `ApproveExport` lehnt sonst mit „Prüfe zuerst die Vorschau der aktuellen Schnittfassung.“ ab. Der Digest enthält `Preview` nicht.
- ~~`ConcertExporter` prüft Freigabe und Validator nur vor dem Rendern.~~ Behoben: Nach dem Rendern laufen Validator und Freigabeprüfung erneut (wie `studio.py:293`); bei geänderten Originalen oder entzogener Freigabe wird das Ergebnis verworfen. Das doppelte `RejectLegacyProject` entfällt.
- Offen: Die Vorschaumarkierung beim Abspielen wurde nicht interaktiv in der laufenden App geprüft.
- Prüfung nach dem Review: `dotnet build` 0 Warnungen, `dotnet test` 74/74 grün (neue Tests in `ReviewFixTests.cs` und `LegacyProjectTests.cs`).
