# 10 · Windows-Desktop-App mit Avalonia UI und `libmpv`

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)
- [ADR 0002](../../../docs/adr/0002-windows-desktop-avalonia-libmpv.md)

Eine schlanke, native Windows-Desktop-App in C# / .NET mit Avalonia UI und eingebettetem `libmpv` (Hardware-Dekodierung) ersetzt die träge Browser-Wiedergabe für Schnitt, Zeitleiste, Helligkeitsausgleich und Finalexport.

## Abnahme

- [x] Bestehende lokale Projekte aus `%LOCALAPPDATA%\Family Video Studio\Projekte` (oder `--projects-dir`) laden, bearbeiten und atomar im kompatiblen JSON-Format speichern.
- [x] Eingebetteter `libmpv`-Videomonitor spielt den aktuellen Schnittentwurf samt Master-Ton direkt über virtuelle EDL-Dateien ohne Vorab-Rendern ab (`Leertaste`, Schritt-Tasten, **Schnitt prüfen**, gekürzt/ungekürzt).
- [x] Moderne, GPU-gezeichnete Zeitleiste (Skia) unterstützt Kürzen an Anfang, Ende und in der Mitte (Ripple-Delete), Klick-Wiederherstellung, Musikschutz und Rückgängig (`Strg+Z`).
- [x] Helligkeit pro Aufnahme wirkt live auf der GPU (inkl. Vorher-Nachher-Umschalter und Rücksetzen) und wird identisch in den FFmpeg-Finalexport übernommen.
- [x] Automatisierte .NET-Tests prüfen Projektformat, Konzertprofil-Validator, Schnitt-/Undo-Logik, EDL-Erzeugung und FFmpeg-Finalexport mit unveränderten Originalen.

## Ergebnis

Die native Windows-Desktop-Solution liegt unter `desktop/FamilyVideoStudio.sln` (`FamilyVideoStudio.Core`, `FamilyVideoStudio.Desktop`, `FamilyVideoStudio.Tests`, .NET 8, Avalonia 11.2.5, `libmpv` 2.7 aus offiziellem Windows-Release).

`dotnet build` baut fehler- und warnungsfrei (`0 Warning(s), 0 Error(s)`). Alle 12 xUnit-Tests bestehen (Stand 2026-12-14). `libmpv-2.dll` (API 2.7) ist im Ausgabeverzeichnis eingebunden und lädt fehlerfrei unter Windows.

## Comments

**2026-12-14 · Abgleich mit dem tatsächlichen Stand.** Über die Abnahme hinaus enthält die App bereits: Projektanlage mit nativer Dateiauswahl, Audio-Synchronisation in C#, Rolling-Edit mit zwei `libmpv`-Playern, Smart-Schnitt-Presets, Szenenerkennung (`SceneDetector`, `MediaSignalAnalyzer`), lokale KI-Regie über Ollama (`AiSceneCatalog`, `AiDirectorEngine`) sowie Urlaubs- und Familienprofile. Die Tests decken dies mit ab.

Gegenüber den Python-Tickets fehlen noch: die ausdrückliche Exportfreigabe ([15](15-exportfreigabe-desktop.md)), der vollständige Validator ([16](16-validator-desktop.md)) sowie manuelle Synchronpunkte und bestätigter Ersatzton ([17](17-synchronisation-desktop.md)). Die Projekt-Digests rechnet C# anders als Python. Python kann von der Desktop-App gespeicherte Entwürfe deshalb nicht prüfen. Weil Python entfernt wird ([18](18-python-entfernen.md)), ist das kein eigenes Ticket.
