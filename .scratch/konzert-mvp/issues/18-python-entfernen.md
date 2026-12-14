# 18 · Python-Vorläufer entfernen

Status: resolved
Blocked by: [15](15-exportfreigabe-desktop.md), [16](16-validator-desktop.md), [17](17-synchronisation-desktop.md)

- [ADR 0002](../../../docs/adr/0002-windows-desktop-avalonia-libmpv.md) (Folgen: Python bleibt, bis Projektanlage und Synchronisation nativ abgedeckt sind)

Die Desktop-App ist die einzige Bedienoberfläche. Das Python-CLI-/Browser-Studio wird entfernt, sobald die Desktop-App seine fachlichen Regeln abdeckt.

## Vorher

- Den aktuellen Stand committen. Tickets 07–10 und `desktop/` sind bisher in keinem Commit, `main` hat keine Commits. Die alte Historie liegt in `.git-mvp` (`integration/konzert-mvp`).
- Der Benutzer bestätigt das Löschen.

## Abnahme

- [x] `family_video_studio/`, `tests/test_*.py` und `requirements.txt` sind entfernt. `.gitignore` ist bereinigt.
- [x] README beschreibt nur noch die Desktop-App. `SPEC.md` nennt C#/.NET als Plattform. ADR 0002 ist um den Abschluss ergänzt.
- [x] Bestehende, mit Python angelegte Projekte öffnen sich in der Desktop-App. Ein Test mit einer Python-Projektdatei als Fixture prüft das.
- [x] `dotnet build` und `dotnet test` sind grün.

## Ergebnis

- Vor dem Löschen hat der echte Python-Code ein Projekt erzeugt (Helfer aus `tests/test_studio.py`, HTTP-API des Studios): zwei Kameras mit synthetischen Medien, Synchronisation, Schnittentwurf „Bevorzuge Kamera 2 und wechsle alle 2 Sekunden.“. Die Projektdatei liegt unter `desktop/FamilyVideoStudio.Tests/Fixtures/python-konzertprojekt.json`. Die Medienpfade beginnen mit dem Platzhalter `{MEDIA}`, die Tests erzeugen vergleichbare Medien neu.
- `SourceIdentity` behält unbekannte Felder (`[JsonExtensionData]`) und schreibt `modified_utc_ticks` nur, wenn es gesetzt ist. Die Python-Felder `device`, `inode`, `size`, `modified_ns` und `changed_ns` bleiben beim Speichern erhalten.
- `ConcertDraftValidator.IsLegacyProject` erkennt eine Python-Synchronisation an der Python-Dateikennung. `Validate` (und damit Vorschau und Freigabe) und `ConcertExporter.ExportMp4Async` (vor der Freigabeprüfung) melden dann „Projekt aus älterer Version: bitte neu synchronisieren.“ statt der Digest-Meldung.
- Tests in `LegacyProjectTests.cs` (4): Projekt öffnet sich, Speichern verliert kein Feld (JSON-Vergleich, nur `revision` +1), Validator/Vorschau/Freigabe/Export melden die neue Meldung, nach `AudioSyncEngine.SynchronizeProjectAsync` laufen Validator, Vorschau, Freigabe und Export.
- Entfernt: `family_video_studio/`, `tests/`, `requirements.txt`, die Python-Einträge in `.gitignore`. README beschreibt nur die Desktop-App, der Abschnitt zum Projektformat ist auf C# übertragen. `SPEC.md` nennt C#/.NET als Plattform. ADR 0002 hat einen Abschnitt „Abschluss“. `.scratch/konzert-mvp/spec.md`, Ticket 16 und `konzept.md` kennzeichnen Python-Bezüge als historisch.
- `dotnet build desktop/FamilyVideoStudio.sln`: 0 Warnungen, 0 Fehler. `dotnet test desktop/FamilyVideoStudio.sln`: 60/60 bestanden.

Offene Punkte:
- ~~Die Neu-Synchronisation baut den Schnittentwurf neu auf (bestehendes Verhalten von `AudioSyncEngine`). Regiewunsch, Abschnitte und Kürzungen aus dem Python-Entwurf gehen dabei verloren, nur die Helligkeit bleibt.~~ Behoben (Code-Review): Abschnitte, Kürzungen, Regie und Helligkeit bleiben erhalten, soweit sie auf der neuen Zeitachse gültig sind; das Bild wird mit der bestehenden Regie neu geplant. Verworfenes meldet `ResyncResult.Discarded`, die App zeigt es an. Bei unverändertem Digest bleiben Vorschau und Freigabe bestehen, der Undo-Stack wird nur bei geändertem Entwurf geleert. Getestet mit der Python-Fixture.
- ~~Ein Python-Projekt, dessen Quelldateien beim Synchronisieren nicht lesbar waren (`identity: null`), wird nicht als älter erkannt und erhält weiter die Digest-Meldung.~~ Behoben (Code-Review): Quellen ohne `identity` laufen in dieselbe Meldung „Projekt aus älterer Version: bitte neu synchronisieren.“
- Die Meldung in der laufenden App wurde nicht interaktiv geprüft.
