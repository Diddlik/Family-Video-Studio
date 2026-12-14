# 17 · Manuelle Synchronpunkte und Ersatzton in der Desktop-App

Status: resolved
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

- [x] Unsichere Quelldateien sind auf der Zeitleiste markiert, mit Grund im Tooltip.
- [x] Synchronpunkte lassen sich setzen: Abspielkopf in Projektzeit plus Zeit in der Quelldatei, alternativ gemeinsames Ausrichten zweier Kameras im Monitor. Danach wird neu berechnet.
- [x] Tonlücken der bevorzugten Quelle erscheinen mit einem Ersatzvorschlag. Erst nach Bestätigung übernimmt der Master-Ton den Ersatz. Eine geänderte Synchronisation verlangt eine neue Bestätigung.
- [x] Bevorzugte Tonquelle und Tonstream sind wählbar.
- [x] Tests mit synthetischen Medien prüfen Offset und Drift durch manuelle Punkte, Lücke und bestätigten Ersatz sowie die ungültig gewordene Bestätigung.

## Ergebnis

`AudioSyncEngine` übernimmt manuelle Synchronpunkte aus `sync_settings` (Status `manual`): Ein Punkt setzt den Versatz, zwei Punkte zusätzlich die Drift. Die Regeln entsprechen dem Python-Vorläufer (höchstens zwei Punkte, nichtnegative Sekunden, Drift zwischen 0,5 und 2, Punkt außerhalb der Datei macht die Quelle unsicher). Ein Wechsel der bevorzugten Tonquelle verwirft die manuellen Punkte. Der Tonstream pro Quelldatei ist wählbar; eine fehlende Spur erscheint als `audio_error`. Der Bericht enthält `suggested_master` getrennt von der gewählten Quelle.

`master_audio.gaps` listet Lücken der bevorzugten Tonquelle mit Ersatzkandidaten aus manuell oder automatisch zugeordneten Aufnahmen. Erst `ConfirmReplacement` übernimmt einen Kandidaten als Segment mit `gap`-Verweis, baut den Entwurfston neu und hebt die Exportfreigabe auf. Lücken- und Kandidaten-IDs werden aus Frames und Zeitabbildung des Kandidaten abgeleitet: Eine unveränderte Neuberechnung behält die Bestätigung, eine geänderte Zuordnung verlangt eine neue. Das JSON bleibt zu den Python-Feldern kompatibel (`sync_settings`, `anchors`, `audio_stream`, `gaps`, `candidates`, `approved_candidate`, unbekannte Felder bleiben erhalten). Helligkeiten bleiben bei einer Neuberechnung erhalten.

Desktop: Neuer Bereich „Synchronisation & Master-Ton“ in der Seitenleiste mit Auswahl der bevorzugten Tonquelle (Vorschlag markiert), Quelldatei, Tonstream, Synchronpunkt „Quellzeit = Abspielkopf“, Ausrichten im geteilten Monitor (links Zeitbasis am Abspielkopf, rechts Quelldatei mit ±1 Frame/±1 s) und Lückenliste mit Bestätigung. Jede Änderung berechnet die Synchronisation neu und speichert. Unsichere Quelldateien sind im Spurkopf der Zeitleiste mit ⚠ und Rahmen markiert; der Tooltip nennt Datei und Grund.

Tests: `SyncPointTests.cs` mit sechs Tests (synthetische FFmpeg-Medien): Versatz und Drift durch einen bzw. zwei Punkte, Lücke mit Ersatzvorschlag und bestätigtem Ersatz, Bestätigung bleibt bei unveränderter Neuberechnung und verfällt bei geänderter Synchronisation, Tonstream- und Tonquellenwahl, Öffnen und Bestätigen eines Python-Projekts, Tooltip-Text für unsichere Quellen. Der bestätigte Ersatz besteht die Prüfung von `ConcertDraftValidator` (Ticket 16), der dafür jetzt die typisierten Lücken liest. Nach dem Merge von `integration/python-migration`: `dotnet build` 0 Warnungen, `dotnet test` 56/56 grün. Die UI wurde nur gebaut, nicht interaktiv mit libmpv geprüft.

## Offene Punkte (Code-Review, Branch `fix/review-migration`)

- ~~Der Bereich „Synchronisation & Master-Ton“ ist während Analyse, Export und KI-Regie nicht gesperrt; `SetMaster` und `ClearSyncPoints` werfen ungefangen.~~ Behoben: Gemeinsame Sperre über `_busy`, Fehler erscheinen in der Statuszeile.
- ~~Ein Wechsel der bevorzugten Tonquelle verwirft die manuellen Punkte.~~ Behoben: `sync_settings` bleiben erhalten, die Synchronisation ignoriert nur die Punkte der neuen Zeitbasis. Hinweis: `projects.py` 164–166 des Vorläufers hat die Punkte beim Wechsel geleert; umgesetzt ist die im Review vorgegebene Regel.
- ~~Automatisch zugeordnete Quellen bieten Ersatzton über ihre ganze Tonspur an.~~ Behoben: Der Bericht speichert die Anker der automatischen Zuordnung; Ersatz gibt es nur zwischen erstem und letztem Anker (`project_sync.py` 166–171).
- ~~Unsichere Zuordnungen sind nur im Spurkopf markiert (US 9).~~ Behoben: Zusätzlich schraffiert an der Zeitstelle auf der Kameraspur (Videospanne, sonst geschätzte Spanne aus Versatz und Dauer).
- ~~Die Neu-Synchronisation verwirft Abschnitte, Kürzungen und Regie.~~ Behoben, siehe Ticket 18.
- Offen: Die UI-Änderungen wurden nur gebaut, nicht interaktiv geprüft.
- Prüfung nach dem Review: `dotnet build` 0 Warnungen, `dotnet test` 74/74 grün (neue Tests in `ReviewFixTests.cs` und `LegacyProjectTests.cs`).
