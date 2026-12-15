# 22 · Speichern unter, Versionen und gesperrte App beim Export

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)
- [Ticket 21](21-export-einstellungen.md)

## Wunsch

- Beim Export ein Fortschrittsbalken über dem Programm; solange er läuft, lässt sich nichts ändern.
- Projekt unter neuem Namen speichern, um Zwischenstände festzuhalten.
- Im Projekt Versionen anlegen: „v1 – Datum“ oder „v2 – Name“.

## Abnahme

- [x] Export öffnet ein modales Fenster mit Balken, Schritt, verstrichener und geschätzter Restzeit und **Export abbrechen**. Das Hauptfenster ist bis zum Ende gesperrt. Schließen des Fensters bricht den Export ab; es verschwindet erst, wenn ffmpeg beendet ist. Das modale Fenster liegt als eigenes Fenster auch über dem nativen `libmpv`-Monitor.
- [x] **Speichern unter …**: Kopie mit neuer ID und neuem Namen, mit Signal-Analyse und KI-Katalog, ohne Versionen und ohne letzten Export. Danach ist die Kopie geöffnet.
- [x] **Versionen …**: aktuellen Stand mit optionalem Namen speichern, Liste (neueste oben, Datum, Filmdauer), wiederherstellen und löschen jeweils mit Bestätigung. Ohne Namen heißt eine Version „v1 – 15.12.2026 14:30“.
- [x] Eine Version ist der ganze Projektstand (Synchronisation, Schnitt, Helligkeit, Freigabe), damit ein wiederhergestellter Schnitt zu seiner Synchronisation passt. Der Projektname bleibt beim Wiederherstellen.
- [x] Vor dem Wiederherstellen wird der aktuelle Stand automatisch als Version „Stand vor Wiederherstellung von vN“ gesichert.
- [x] Tests: Nummerierung und Beschriftung, Wiederherstellen mit Sicherung, Löschen, Speichern unter mit Caches.

## Ergebnis

- `ProjectVersions` (Core): Versionen als `Versionen/<id>/v<n>.json` neben den Projekten. Nummern zählen weiter, auch wenn eine Version gelöscht wurde.
- `ProjectStore.SaveAs(project, name)`.
- Desktop: Knöpfe **Speichern unter …** und **Versionen …** in der Kopfleiste, `MainWindow.Versions.cs` mit Versionsdialog, Namensabfrage und `ExportProgressWindow`.
- 4 neue Tests in `ProjectVersionsTests`. 154 Tests grün, Desktop-Build ohne Warnungen.
- Nicht in der laufenden App geklickt.
