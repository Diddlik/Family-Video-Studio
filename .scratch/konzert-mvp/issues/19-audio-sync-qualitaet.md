# 19 · Audio-Synchronisation auf das Niveau des Python-Vorläufers bringen

Status: resolved
Blocked by: Keine
Priorität: hoch

- [Spezifikation](../spec.md) (User Stories 7–9)
- [Ticket 02](02-reale-abnahme.md) (reale Abnahme mit dem Python-Abgleich)
- Referenz: `git show 1acb6b6:family_video_studio/sync.py` und `project_sync.py` (`automatic_mapping`, Z. 70–120)

## Befund (2026-12-14)

Mit dem Python-Abgleich ließen sich alle vier MOV-Dateien und zwölf Dateien der Canon-MP4-Serie sicher zuordnen (Ticket 02). Nach der Neu-Synchronisation in der Desktop-App ist die Canon dagegen großteils unsicher: „Keine eindeutige gemeinsame Tonstelle gefunden (Korrelation 0,36)“.

| | Python-Vorläufer | `AudioSyncEngine` (C#) |
|---|---|---|
| Merkmale | Log-Pegel in 8 Frequenzbändern (62–2000 Hz, FFT mit Hann-Fenster, 4 kHz, 50 Blöcke/s) | eine Lautstärke-Hüllkurve (8 kHz, 50/s) |
| Anker | bis zu 9 Anker (2–12 s) über die ganze Datei verteilt, Offset als Median, Drift aus der Steigung getrennter Ankerpaare | ein 25-s-Fenster in der Dateimitte, Drift nur bei ≥ 60 s aus zwei Fenstern |
| Eindeutigkeit | Abstand zum zweitbesten Treffer ≥ 0,08, Peak-Radius 0,2 s | Korrelation ≥ 0,35 und Abstand ≥ 0,12 |

Bei Musik mit wiederkehrenden Passagen ist eine einzelne Lautstärkekurve mehrdeutig.

## Abnahme

- [x] Der Abgleich verwendet mehrbandige Pegel und mehrere über die Datei verteilte Anker, wie im Vorläufer. Offset und Drift werden robust aus den übereinstimmenden Ankern bestimmt. Ausreißer-Anker werden verworfen.
- [x] Eine Zuordnung gilt nur als sicher, wenn mehrere Anker übereinstimmen. Die Begründung für „unsicher“ bleibt verständlich (z. B. „nur 1 von 9 Tonankern eindeutig“).
- [x] Die gespeicherten Anker der automatischen Zuordnung bleiben im Bericht erhalten (für die Eingrenzung von Ersatzton, Ticket 17).
- [x] Die Laufzeit bleibt für ein 20-min-Konzert mit drei Kameras im Bereich weniger Minuten (Messung im Ergebnis festhalten).
- [x] Tests mit synthetischen Medien prüfen:
  - Musik mit wiederholter Passage (gleiche Lautstärkekurve an zwei Stellen), die nur über die Frequenzbänder eindeutig wird
  - bekannter Versatz und bekannte Drift
  - eine kurze Datei unter 60 s
  - eine Datei ohne gemeinsamen Ton (bleibt unsicher)
- [x] Gegenprobe mit einer Kopie des echten Projekts: Anteil sicher zugeordneter Canon-Dateien vorher und nachher im Ergebnis festhalten. Die Originalprojektdatei wird nicht verändert.

## Ergebnis

- Neues Modul `AudioBandMatcher.cs` (Core) mit eigener Radix-2-FFT, keine neuen Abhängigkeiten. Wie im Vorläufer: Ton mit 4 kHz, Log-Pegel in 8 Bändern (62–2000 Hz, Hann-Fenster 256, 50 Blöcke/s), je Datei der bevorzugten Tonquelle eine eigene Referenz, bis zu 9 Anker à 3 s gleichmäßig über die Quelldatei, Schwelle 0,73, Peak-Radius 0,2 s, Abstand zum Zweitbesten ≥ 0,08.
- Zuordnung: Aus den eindeutigen Ankern wird die größte Gruppe gesucht, die auf einer Zeitgeraden liegt (Toleranz 40 ms, Drift 0,97–1,03). Ausreißer-Anker werden verworfen. Sicher ist eine Datei nur, wenn mindestens 2 Anker und mehr als die Hälfte der eindeutigen Anker übereinstimmen. Offset ist der Median, die Drift der Median der Steigungen getrennter Ankerpaare (≥ 3 s), wie in `automatic_mapping`. Die Peaks werden parabolisch unter das 20-ms-Raster verfeinert.
- Begründungen bei „unsicher“: „Keine sichere gemeinsame Tonstelle: nur 1 von 9 Tonankern eindeutig.“, „Die Tonanker ergeben keine gemeinsame Zeitbasis: nur 2 von 5 eindeutigen Tonankern stimmen überein.“ und „Zu wenige verteilte Tonanker, um die Uhrdrift zu bestimmen.“
- Die übereinstimmenden Anker stehen im Bericht (`anchors`, gemessene Projektzeit und Korrelation). Die Eingrenzung des Ersatztons nutzt weiter den ersten und letzten Anker.
- Tests: neue Datei `AudioSyncQualityTests.cs` mit 5 Tests: wiederholte Passage mit gleicher Lautstärke, die nur über die Frequenzbänder eindeutig ist (mit dem alten Abgleich rot: „Keine eindeutige gemeinsame Tonstelle gefunden (Korrelation 1,00)“), bekannter Versatz 15 s mit Drift 0,1 %, 20-s-Datei, Ausreißer-Anker, Datei ohne gemeinsamen Ton. `ReviewFixTests.AlignedSource_OffersReplacementOnlyBetweenItsAudioAnchors` hing am alten 25-s-Mittelfenster. Der Test hat jetzt eine Lücke mitten in der bevorzugten Tonquelle (mit Ersatz) und eine am Ende (ohne Ersatz, weil dort kein Anker liegt). `dotnet build` ohne Warnungen, `dotnet test`: 122/122 grün.
- Gegenprobe auf einer Kopie des echten Projekts (Fuji als Zeitbasis, 4 Dateien, etwa 20 min; Canon 44 Dateien; Handy 1 Datei), Medien nur gelesen, Originalprojekt unverändert (Prüfsumme verglichen):

  | | vorher (3632aff) | nachher |
  |---|---|---|
  | Canon sicher / unsicher | 12 / 32 | 13 / 31 |
  | Handy sicher / unsicher | 1 / 0 | 1 / 0 |
  | Laufzeit `SynchronizeProjectAsync` (Release, Medien auf Netzlaufwerk) | 28 s | 32 s |

  Die 13 sicheren Canon-Dateien bilden eine lückenlose Folge über das Konzert. Vorher fehlte eine Datei mitten in dieser Folge. Die Versätze der übrigen 12 Dateien stimmen vorher und nachher auf etwa 15 ms überein (Ausnahme: 33 ms bei einer Datei). Pro sicherer Datei stimmen jetzt 2 bis 9 Anker überein. Bei den 31 unsicheren Canon-Dateien ist keiner der 9 Anker eindeutig. Wahrscheinlich liegen sie außerhalb der Fuji-Aufnahme. Das deckt sich mit Ticket 02 (12 sichere Canon-Dateien mit dem Python-Abgleich).

### Offene Punkte

- Ist kein Anker über der Schwelle, bleibt der geschätzte Versatz einer unsicheren Datei bei 0. Die unsicheren Bereiche auf der Zeitleiste liegen dann am Anfang. Vorher war es der beste, aber unzuverlässige Hüllkurven-Treffer.
- Der Startzeitpunkt des Tonstroms (`audio_range` im Vorläufer) wird wie bisher nicht berücksichtigt.
- Ob die 31 unsicheren Canon-Dateien wirklich außerhalb der Fuji-Aufnahme liegen, hat niemand von Hand geprüft.
