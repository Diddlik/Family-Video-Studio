# 21 · Erweiterter Export: Auflösung, Codec, Qualität

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)
- [Ticket 15](15-exportfreigabe-desktop.md) (Freigabe vor dem Export bleibt Pflicht)

## Ziel

Der Finalexport war fest auf 1080p H.264 (x264 `veryfast`, CRF 23, AAC 192 kbit/s) in den Projektordner. Wie in CapCut oder Media Encoder soll man vor dem Export einstellen können, wie die Datei aussieht.

## Abnahme

- [x] Exportdialog mit Vorlagen (Empfohlen 1080p, YouTube 1080p, YouTube 4K, Klein zum Teilen 720p, Archiv in Originalauflösung) und frei einstellbaren Feldern.
- [x] Auflösung: Original (größte Quelle, auf 16:9), 2160p, 1440p, 1080p, 720p, 480p. Hinweis, wenn größer als das Original.
- [x] Codec H.264 (überall abspielbar) oder H.265 (kleiner). H.265 mit `hvc1`-Kennung, damit es auch auf Apple-Geräten läuft.
- [x] Qualität als Stufe (Niedrig, Empfohlen, Hoch, Sehr hoch) oder als Zielbitrate in Mbit/s.
- [x] Geschwindigkeit: Schnell, Ausgewogen, Beste Qualität.
- [x] Grafikkarte nutzen (NVENC, Quick Sync, AMF), nur angeboten, wenn ein Probelauf mit genau diesen Einstellungen klappt.
- [x] Ton: AAC 128 bis 320 kbit/s.
- [x] Speicherort und Dateiname frei wählbar.
- [x] Geschätzte Dateigröße, Fortschritt pro Clip, Abbrechen beendet ffmpeg.
- [x] Die Einstellungen bleiben im Projekt gespeichert.
- [x] Bildrate bleibt die des Projekts (nicht Teil dieses Tickets).
- [x] Tests: H.265 in hoher Qualität, Zielbitrate, Ausgabe an frei gewähltem Pfad, Abbrechen.

## Ergebnis

- `ExportSettings` (Core): Auflösung, Codec, Hardware-Familie, Qualitätsstufe oder Zielbitrate, Geschwindigkeit, Tonbitrate, Zielpfad. `VideoEncoderArguments()` übersetzt das für x264, x265, NVENC, Quick Sync und AMF. `EstimateBytes` schätzt die Größe, `OriginalSize` nimmt die kurze Seite der schärfsten Quelle als Höhe (4K ergibt 2160p, ein Hochkant-Handyvideo 1080p).
- `ExportEncoders.DetectHardwareAsync` kodiert mit jeder Grafikkarten-Familie fünf Probebilder in H.264 und H.265, mit genau den Exportargumenten. Nur was klappt, wird angeboten.
- `ConcertExporter.ExportMp4Async(project, dir, settings, progress, ct)`: rendert in einen Arbeitsordner neben der Zieldatei, meldet jeden Clip, überschreibt eine vorhandene Datei erst am Ende, beendet ffmpeg beim Abbrechen. `FinalExportInfo.Encoder` hält den verwendeten Encoder fest. Die alte Überladung mit Breite und Höhe bleibt (x264 `veryfast`, CRF 23 wie vorher).
- `MediaProbe` liefert Breite und Höhe, bei Drehung um 90° vertauscht.
- Desktop: Knopf **Exportieren …** öffnet `ExportDialog` mit Vorlagen (Empfohlen 1080p, YouTube 1080p/4K, Klein zum Teilen 720p, Archiv Original H.265), allen Feldern, Zusammenfassung mit Größe und Hinweisen (Hochskalieren, Überschreiben). Standardziel ist der Videos-Ordner mit dem Projektnamen. Beim ersten Export eines Projekts ist die Grafikkarte vorgewählt, wenn eine da ist. Fortschritt mit Restzeit und **Stop** in der Fortschrittsleiste der Seitenleiste. Die Einstellungen liegen im Projekt (`export_settings`).
- Tests: 8 neue in `ExportApprovalTests` (H.265 mit `hvc1` an frei gewähltem Pfad mit Umlaut, Fortschritt in Reihenfolge, Zielbitrate überschreibt vorhandene Datei, Abbrechen hinterlässt nichts, NVENC-Export wenn vorhanden, ungültige Größen, Encoder-Argumente und Größenschätzung, Originalgröße). 150 Tests grün, Desktop-Build ohne Warnungen.
- Nicht geprüft: Quick Sync und AMF (keine solche Grafikkarte hier; sie werden nur nach erfolgreichem Probelauf angeboten). Der Dialog wurde nicht in der laufenden App geklickt.
