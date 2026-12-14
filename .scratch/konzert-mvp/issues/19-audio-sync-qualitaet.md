# 19 · Audio-Synchronisation auf das Niveau des Python-Vorläufers bringen

Status: ready-for-agent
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

- [ ] Der Abgleich verwendet mehrbandige Pegel und mehrere über die Datei verteilte Anker, wie im Vorläufer. Offset und Drift werden robust aus den übereinstimmenden Ankern bestimmt. Ausreißer-Anker werden verworfen.
- [ ] Eine Zuordnung gilt nur als sicher, wenn mehrere Anker übereinstimmen. Die Begründung für „unsicher“ bleibt verständlich (z. B. „nur 1 von 9 Tonankern eindeutig“).
- [ ] Die gespeicherten Anker der automatischen Zuordnung bleiben im Bericht erhalten (für die Eingrenzung von Ersatzton, Ticket 17).
- [ ] Die Laufzeit bleibt für ein 20-min-Konzert mit drei Kameras im Bereich weniger Minuten (Messung im Ergebnis festhalten).
- [ ] Tests mit synthetischen Medien prüfen:
  - Musik mit wiederholter Passage (gleiche Lautstärkekurve an zwei Stellen), die nur über die Frequenzbänder eindeutig wird
  - bekannter Versatz und bekannte Drift
  - eine kurze Datei unter 60 s
  - eine Datei ohne gemeinsamen Ton (bleibt unsicher)
- [ ] Gegenprobe mit einer Kopie des echten Projekts: Anteil sicher zugeordneter Canon-Dateien vorher und nachher im Ergebnis festhalten. Die Originalprojektdatei wird nicht verändert.
