# 16 · Vollständiger Konzertprofil-Validator in C#

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md) (User Story 21, Implementierungsentscheidung „Regie und Validierung“)
- Referenz (historisch, mit [Ticket 18](18-python-entfernen.md) entfernt): `validate_draft` in `family_video_studio/concert_draft.py`

KI-Regie und Smart-Schnitt erzeugen Entwürfe automatisch. Ein unabhängiger Validator muss sie vor Vorschau und Export vollständig prüfen.

## Ist-Stand (Review 2026-12-14)

`ConcertDraftEngine.ValidateTimeline` prüft nur Abschnitte, Kürzungen und Zeitgrenzen. Diese Prüfungen fehlen:

- Medienreferenzen: Aufnahme, `SourceIndex`, `StreamIndex` und Dateikennung gegen den Synchronisationsstand.
- Liegt jeder Videoclip innerhalb der sicher synchronisierten Abdeckung seiner Quelle?
- Kontinuität des Master-Tons und Unabhängigkeit vom Bildschnitt.
- Gültigkeit der Helligkeitswerte.
- Die Prüfung von `draft.Digest` und `sync_digest`.

## Abnahme

- [x] Ein Validator prüft alle oben genannten Punkte. Er läuft vor Vorschau und Export und nach jeder KI-Regie oder jedem Smart-Schnitt.
- [x] Ein abgelehnter KI-Vorschlag wird nicht übernommen. Die Meldung nennt Zeitstelle und Grund.
- [x] Tests mit absichtlich manipulierten Entwürfen prüfen jede Ablehnungsart, darunter einen KI-Vorschlag, der Musik kürzt oder eine unsichere Kamera verwendet.

## Ergebnis

- Neue Klasse `ConcertDraftValidator` (`desktop/FamilyVideoStudio.Core/ConcertDraftValidator.cs`), Gegenstück zu `validate_draft`. Sie prüft:
  - `draft.Digest` und `sync_digest` (neu: `ConcertDraftEngine.ComputeSyncDigest`, auch von `AudioSyncEngine` verwendet),
  - Synchronisationsstand: vollständige Master-Zeitachse, 25 fps, Aufnahmen und Quelldateien passend zum Projekt, `source_index`,
  - Dateikennung: neues optionales Feld `identity` (Größe und Änderungszeit) in `SyncSourceReport`, das `AudioSyncEngine` beim Synchronisieren setzt,
  - Abschnitte und Kürzungen (nur Ansage, Applaus oder Pause dürfen gekürzt werden),
  - Bildschnitt: lückenlos in Originalreihenfolge, Aufnahme, `SourceIndex` und `StreamIndex` gegen sicher synchronisierte Quellen, Clip innerhalb der Abdeckung und Dateidauer, markierte Bildlücke nur ohne sichere Perspektive,
  - Master-Ton: nur Referenzsegmente der Master-Aufnahme oder bestätigte Lückenersatz-Kandidaten, Entwurfston gleich Master-Ton innerhalb der ungekürzten Bereiche (unabhängig vom Bildschnitt),
  - Helligkeit (bekannte Aufnahme, −50 bis 100, keine 0-Einträge) und Lückenwarnungen.
- Ablehnungen werfen `ConcertDraftValidationException` (abgeleitet von `InvalidOperationException`) mit Grund und, wo möglich, `Frame` und „Zeitstelle: m:ss,ff“ in der Meldung.
- Aufrufe: `MpvEdlBuilder.Build` (Vorschau), `ConcertExporter.ExportMp4Async` (vor dem Rendern), `SmartCutEngine.Apply` und `AiDirectorEngine.ApplyAsync`. Beide Engines arbeiten jetzt auf einer Kopie (`ConcertDraftEngine.CloneDraft`) und übernehmen den Vorschlag erst nach bestandener Prüfung. Die UI meldet „KI-Vorschlag abgelehnt und nicht übernommen: …“ und sperrt die Vorschau bei ungültigem Entwurf.
- Tests: neue Datei `ConcertDraftValidatorTests.cs` mit manipulierten Entwürfen für jede Ablehnungsart, darunter Kürzung durch Musik und unsichere Kamera, sowie Integrationstests für echte Synchronisation mit Speichern und Laden, Vorschau, Export, Smart-Schnitt und KI-Regie.
- Angepasste Bestandstests in `ConcertCoreTests.cs`: `SampleProject` nutzte den Platzhalter `SyncDigest = "deadbeef"`, und drei Tests verlängerten den Sync-Bericht nachträglich, ohne die Digests zu erneuern. Beides verstößt gegen die Regel, dass der Entwurf zur aktuellen Synchronisation gehören muss. Jetzt wird der echte Sync-Digest berechnet bzw. nach der Änderung erneuert (`ResealAfterSyncChange`).
- Nach Merge von Ticket 15 (Exportfreigabe): `ConcertDraftEngine.ApproveExport` prüft ebenfalls mit dem Validator. `ConcertExporter` prüft zuerst die Freigabe und dann den Validator, vor dem Rendern. Die Fixture in `ExportApprovalTests.cs` nutzte ebenfalls `SyncDigest = "deadbeef"` und berechnet jetzt den echten Sync-Digest.
- Die Testdatei `ConcertDraftValidatorTests.cs` enthält 31 Tests.
- `dotnet build desktop/FamilyVideoStudio.sln`: 0 Warnungen, 0 Fehler. `dotnet test desktop/FamilyVideoStudio.sln`: 50/50 bestanden.

Offene Punkte:
- ~~Projekte ohne `identity` (vor diesem Ticket synchronisiert) werden ohne Dateikennungsprüfung akzeptiert. Nach erneuter Synchronisation greift die Prüfung.~~ Behoben (Code-Review): Sichere Quellen ohne `identity` werden wie im Vorläufer abgelehnt, mit „Projekt aus älterer Version: bitte neu synchronisieren.“
- (Erledigt mit Ticket 18: Meldung „Projekt aus älterer Version: bitte neu synchronisieren.“) Vom Python-Vorläufer erzeugte Projekte haben anders berechnete Digests und werden als „gehört nicht zur aktuellen Projektfassung“ abgelehnt, bis sie neu synchronisiert sind.
- Die Dauerprüfung erlaubt einen Frame Toleranz, weil `AudioSyncEngine` Frame-Grenzen rundet.
- Code-Review: Die doppelte Logik zwischen `ConcertDraftValidator` und `ConcertDraftEngine` (`Fps`, Abschnittsarten, `RequireTimeline`, `ValidateTimeline`, `CheckSpan`) ist zusammengeführt; der Validator ist die einzige Quelle. Bearbeitungen im Entwurf verlangen dadurch wie im Vorläufer eine vollständige Zeitachse.
