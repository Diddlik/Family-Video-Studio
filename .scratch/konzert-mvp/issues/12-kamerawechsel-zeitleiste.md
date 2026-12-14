# 12 · Kameraperspektive auf der Zeitleiste schnell tauschen

Status: ready-for-agent
Blocked by: Keine

- [Spezifikation](../spec.md) (User Story 23)

Der Tausch der Kameraperspektive ist die häufigste Korrektur nach dem automatischen Schnitt. Er soll so direkt funktionieren wie ein Multicam-Schnitt in Premiere.

## Ist-Stand (Review 2026-12-14)

- **Nur per Doppelklick auf eine Kameraspur** (`TimelineControl.cs:519`). Das ist schwer zu entdecken. Es gibt keine Tastatur, kein Kontextmenü und keinen Hinweis in der UI.
- **Es wird immer der ganze Clip getauscht** (`ConcertDraftEngine.ReplaceClipAtFrame`, `ConcertDraftEngine.cs:307`). Ein Teilbereich lässt sich nicht tauschen, und am Abspielkopf lässt sich nicht teilen. Bei langen KI-Szenen ist das zu grob.
- **Eine einzige Quelldatei muss den ganzen Clip abdecken** (`ConcertDraftEngine.cs:317–323`). An Dateigrenzen schlägt der Tausch fehl. Das betrifft genau die reale Aufnahme mit vielen kurzen MP4-Dateien und die vier MOV-Dateien.
- Vor dem Tausch sieht der Benutzer nicht, wie die anderen Kameras an dieser Stelle aussehen.

## Abnahme

- [ ] Ein Tausch gilt für die Auswahl, falls eine besteht, sonst für den Clip unter dem Abspielkopf. Ein Werkzeug „Am Abspielkopf teilen“ (Taste `C` oder `S`) teilt den aktiven Clip.
- [ ] Die Zifferntasten `1`–`9` schalten auf V1–V9 um. Während der Wiedergabe setzt jede Zifferntaste einen Schnitt am aktuellen Frame (Live-Umschnitt wie beim Multicam-Schnitt). Ein Rechtsklick auf einen Clip zeigt die verfügbaren Kameras.
- [ ] Der Tausch verteilt den Bereich auf mehrere Quelldateien derselben Aufnahme. Nur echte Lücken in der Abdeckung oder unsichere Synchronisation verhindern ihn. Die Meldung nennt dann die Zeitspanne.
- [ ] Eine Multicam-Ansicht zeigt alle Kameras am Abspielkopf als kleine Bilder (bei Pause als Einzelbild, bei Wiedergabe mindestens alle 0,5 s aktualisiert). Ein Klick oder eine Zifferntaste tauscht. Nicht verfügbare Kameras sind ausgegraut.
- [ ] Der Master-Ton bleibt bei jedem Tausch unverändert. Jeder Tausch lässt sich mit `Strg+Z` rückgängig machen.
- [ ] Tests prüfen den Tausch eines Teilbereichs, das Teilen am Abspielkopf, einen Tausch über eine Dateigrenze, die Ablehnung bei einer Abdeckungslücke und den unveränderten Master-Ton.
