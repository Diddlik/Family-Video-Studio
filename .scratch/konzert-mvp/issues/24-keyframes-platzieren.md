# 24 · Keyframes für Titel und Fenster „Platzieren“

Status: resolved
Blocked by: [23](23-textspur-titel.md)

## Abnahme

- [x] Keyframes pro Titel (Zeit relativ zum Titelstart) für Position, Größe, Deckkraft, Drehung; Interpolation linear oder weich.
- [x] Umsetzung als ASS (`\move`, `\t` mit Beschleunigung); mehrere Keyframe-Abschnitte als aufeinanderfolgende Ereignisse.
- [x] Fenster „Platzieren“: Standbild an der Abspielposition, Text mit der Maus ziehen und an den Ecken skalieren, „Keyframe hier setzen“.
- [x] Keyframe-Liste im Titel-Panel (springen, ändern, löschen).
- [x] Tests: Interpolation und ASS-Ausgabe.

## Ergebnis

- Core: `TitleKeyframe` (Zeit in ms ab Titelstart, X, Y, Größe, Deckkraft, Drehung, Kurve linear/weich), `TitleSpan.StateAt` (vor dem ersten und nach dem letzten Keyframe steht der Titel still), `SetStateAt` (mit Keyframes wird am Abspielkopf ein Keyframe gesetzt oder ersetzt, ohne Keyframes ändert sich der Stil). Der Stil kennt jetzt auch Größe, Deckkraft und Drehung; Position darf für Einflüge zwischen −50 % und 150 % liegen.
- ASS: Animierte Titel werden in 100-ms-Stücke zerlegt (plus Keyframe- und Blendenzeiten), jedes mit `\move` und `\t` für Größe, Drehung und Transparenz. So wirken auch weiche Kurven und Ein-/Ausblenden (in die Deckkraft eingerechnet). Über eine Kürzung springt die Animation mit ihrem Inhalt.
- Prüfung in `ConcertDraftEngine`: Keyframes im Titel, aufsteigend, gültige Werte.
- Desktop: Titel-Panel mit Abschnitt „Bewegung“ (Position, Größe, Deckkraft, Drehung zeigen die Werte am Abspielkopf und folgen ihm), „◆ Keyframe“, ◀ ▶, Kurve des Keyframes am Abspielkopf, Keyframe löschen, alle entfernen, Liste der Keyframes zum Anspringen. Fenster „Platzieren“ mit Standbild der Kamera am Abspielkopf: Text ziehen (rastet in der Mitte ein, Alt nicht), Ecke ziehen für die Größe, Mausrad dreht, sicherer Bildbereich als Rahmen, „Übernehmen“ oder „Als Keyframe setzen“. Beim Verschieben eines Titels wandern die Keyframes mit; beim Verschieben nur des Anfangs bleiben sie an ihrem Konzertmoment.
- Tests: 5 neue (Interpolation, Keyframe setzen, ASS-Stücke mit Blende und Drehung, Sprung über eine Kürzung, Export mit wanderndem Block per Pixelprüfung). 163 Tests grün, Desktop-Build ohne Warnungen, App startet.
- Nicht geprüft: Bedienung des Panels und des Fensters „Platzieren“ in der laufenden App. Das Fenster zeigt den Text mit Avalonia nachgebildet (ohne Kontur); maßgeblich ist der Live-Monitor.
