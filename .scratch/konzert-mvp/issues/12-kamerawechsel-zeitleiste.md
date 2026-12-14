# 12 · Kameraperspektive auf der Zeitleiste schnell tauschen

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md) (User Story 23)

Der Tausch der Kameraperspektive ist die häufigste Korrektur nach dem automatischen Schnitt. Er soll so direkt funktionieren wie ein Multicam-Schnitt in Premiere.

## Ist-Stand (Review 2026-12-14)

- **Nur per Doppelklick auf eine Kameraspur** (`TimelineControl.cs:519`). Das ist schwer zu entdecken. Es gibt keine Tastatur, kein Kontextmenü und keinen Hinweis in der UI.
- **Es wird immer der ganze Clip getauscht** (`ConcertDraftEngine.ReplaceClipAtFrame`, `ConcertDraftEngine.cs:307`). Ein Teilbereich lässt sich nicht tauschen, und am Abspielkopf lässt sich nicht teilen. Bei langen KI-Szenen ist das zu grob.
- **Eine einzige Quelldatei muss den ganzen Clip abdecken** (`ConcertDraftEngine.cs:317–323`). An Dateigrenzen schlägt der Tausch fehl. Das betrifft genau die reale Aufnahme mit vielen kurzen MP4-Dateien und die vier MOV-Dateien.
- Vor dem Tausch sieht der Benutzer nicht, wie die anderen Kameras an dieser Stelle aussehen.

## Abnahme

- [x] Ein Tausch gilt für die Auswahl, falls eine besteht, sonst für den Clip unter dem Abspielkopf. Ein Werkzeug „Am Abspielkopf teilen“ (Taste `C` oder `S`) teilt den aktiven Clip.
- [x] Die Zifferntasten `1`–`9` schalten auf V1–V9 um. Während der Wiedergabe setzt jede Zifferntaste einen Schnitt am aktuellen Frame (Live-Umschnitt wie beim Multicam-Schnitt). Ein Rechtsklick auf einen Clip zeigt die verfügbaren Kameras.
- [x] Der Tausch verteilt den Bereich auf mehrere Quelldateien derselben Aufnahme. Nur echte Lücken in der Abdeckung oder unsichere Synchronisation verhindern ihn. Die Meldung nennt dann die Zeitspanne.
- [x] Eine Multicam-Ansicht zeigt alle Kameras am Abspielkopf als kleine Bilder (bei Pause als Einzelbild, bei Wiedergabe mindestens alle 0,5 s aktualisiert). Ein Klick oder eine Zifferntaste tauscht. Nicht verfügbare Kameras sind ausgegraut.
- [x] Der Master-Ton bleibt bei jedem Tausch unverändert. Jeder Tausch lässt sich mit `Strg+Z` rückgängig machen.
- [x] Tests prüfen den Tausch eines Teilbereichs, das Teilen am Abspielkopf, einen Tausch über eine Dateigrenze, die Ablehnung bei einer Abdeckungslücke und den unveränderten Master-Ton.

## Ergebnis

- Core (`ConcertDraftEngine`): `ReplaceRange` tauscht einen Bereich und verteilt ihn auf die sicher synchronisierten Quelldateien der Zielkamera. Gekürzte Teile des Bereichs brauchen keine Abdeckung. Eine echte Abdeckungslücke oder unsichere Synchronisation lehnt den Tausch ab, die Meldung nennt Kamera und Zeitspanne (z. B. „„Saal“ hat bei 2,40–3,60 s kein Bild.“). Dann ändert sich nichts. `ShotAt` liefert den Clip unter dem Abspielkopf, über Dateigrenzen derselben Kamera hinweg; eine vom Benutzer gesetzte Teilung beendet ihn. `ReplaceClipAtFrame` nutzt das, `SwitchCameraFrom` ist der Live-Umschnitt (ab Frame bis Ende des Clips), `SplitClipAt` teilt am Abspielkopf. Clips außerhalb des Bereichs behalten ihre Grenzen, Teilungen bleiben also erhalten. `DescribeCoverageProblem` und `VideoSourceAt` dienen der UI. Der Master-Ton wird wie bisher aus der Synchronisation gebaut und bleibt unverändert.
- UI: Tasten `1`–`9` (bei Pause Tausch für Auswahl oder Clip, bei Wiedergabe Live-Umschnitt am aktuellen Frame), `C`/`S` und Knopf „Am Abspielkopf teilen (C)“, Rechtsklick auf die Spuren mit allen Kameras (nicht verfügbare ausgegraut, Grund im Tooltip) und „Hier teilen“. Multicam-Leiste unter dem Monitor mit kleinen Bildern aller Kameras am Abspielkopf: bei Pause Einzelbild, bei Wiedergabe höchstens alle 0,5 s, asynchron über ffmpeg, abbrechbar, gecacht; Klick tauscht, nicht verfügbare Kameras ausgegraut, aktive Kamera markiert. Doppelklick bleibt. Hinweise in der Statusleiste und über der Multicam-Leiste. Jeder Schritt läuft über `ExecuteDraftEdit` und ist mit `Strg+Z` rücknehmbar.
- Tests: `CameraSwitchTests.cs` mit 9 Tests (Teilbereich, Teilen und Tausch des Clips unter dem Abspielkopf, Tausch über Dateigrenze, Ablehnung bei Lücke und bei unsicherer Synchronisation mit Zeitspanne, Live-Umschnitt, Auswahl über eine Kürzung, Undo per Snapshot, `VideoSourceAt`; Master-Ton und `ConcertDraftValidator` jeweils geprüft). `dotnet build desktop/FamilyVideoStudio.sln`: 0 Warnungen, 0 Fehler. `dotnet test desktop/FamilyVideoStudio.sln`: 83 von 83 bestanden.
- App per `dotnet run` gestartet: Hauptfenster kommt ohne Ausnahme hoch. Nicht interaktiv geprüft: Tasten, Kontextmenü, Multicam-Bilder und deren Einfluss auf die Wiedergabe mit einem echten Projekt.
- Offen: Jeder Live-Umschnitt lädt die EDL neu (kurzer Halt in der Wiedergabe, wie bei allen Schnittänderungen). Ein Tausch ohne Änderung legt trotzdem einen Undo-Schritt an.
