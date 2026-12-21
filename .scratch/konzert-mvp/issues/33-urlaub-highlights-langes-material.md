# 33 · Urlaubs-Highlights aus langem Material (ca. 1 h → 5–10 min)

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)
- [Ticket 11](11-ki-szenenerkennung.md) (Szenenspur und KI-Regie)

Vor dem ersten realen Testlauf mit rund einer Stunde Urlaubsmaterial (Ziel: 5–10 Minuten Schnitt) werden die größten Schwachstellen für lange Einzelkamera- und Handy-Sammlungen behoben.

## Umfang

1. **Chronologische Sortierung nach Aufnahmedatum** (Profil `urlaub`): `MediaProbe` liest `com.apple.quicktime.creationdate` bzw. `creation_time` aus Container- und Stream-Metadaten. `AudioSyncEngine` sortiert Quelldateien pro Aufnahme im Profil `urlaub` nach Aufnahmedatum (Fallback: Dateizeit, bei Gleichstand ursprüngliche Reihenfolge).
2. **Adaptives Video-Sampling für kurze Clips**: In langen Projekten (> 30 min) werden kurze Clips (z. B. 1,5 s) dennoch mit mindestens ca. 2 Samples erfasst statt beim 4-Sekunden-Raster leer auszugehen.
3. **Clip-Grenzen in der Szenenerkennung erhalten**: `SceneDetector.DetectScenes` erhält optional `maxScenes`. Die Szenenspur (`SceneTrack`) und der Schnitt bleiben ungedeckelt; für den Vision-Katalog gilt ein höherer Deckel (`AiSceneCatalogBuilder.MaxVisionScenes = 160`), und beim Zusammenlegen werden zuerst Nicht-Clip-Grenzen zusammengeführt.
4. **Globales Zielzeit-Budget in der KI-Regie**: `AiDirectorEngine` fragt pro Segment einen optionalen `score` (0–1) ab, gibt jedem Batch einen Richtwert für die Zielzeit mit und gleicht die Gesamtauswahl am Ende chronologisch über Kapitel-Buckets auf die Zielzeit ab (geschützte Musik bleibt unantastbar, Musik-Einheiten werden nicht zerschnitten).

## Ergebnis

Umgesetzt in `MediaProbe.cs`, `AudioSyncEngine.cs`, `NewProjectDialog.axaml`, `MediaSignalAnalyzer.cs`, `SceneDetector.cs`, `AiSceneCatalog.cs` und `AiDirectorEngine.cs`. Neue Tests in `VacationLongVideoTests.cs`.

Verifikation: `dotnet build desktop\FamilyVideoStudio.sln --no-restore` erfolgreich (0 Fehler, 1 bekannte Vorwarnung aus Ticket 31 in `TitleTests.cs`). `dotnet test desktop\FamilyVideoStudio.sln --no-build --verbosity minimal`: **205/205 bestanden**.

## Abnahme

- [x] Im Profil `urlaub` werden Quelldateien mit `creation_time` chronologisch sortiert; im Profil `konzert` bleibt die bisherige Reihenfolge erhalten.
- [x] Kurze Clips (< 2 s) innerhalb eines langen Projekts (> 30 min) liefern Video-Samples im `MediaSignalAnalyzer`.
- [x] `SceneDetector.DetectScenes` behält ohne `maxScenes` alle Clip-Grenzen; mit `maxScenes` werden innere Grenzen vor Clip-Grenzen zusammengelegt. `AiSceneCatalogBuilder.MaxVisionScenes` ist 160.
- [x] `AiDirectorEngine` hält bei 1 Stunde Material und 8 min Zielzeit sowohl bei Über- als auch bei Unterauswahl des Modells die Zielzeit sauber ein (chronologisch verteilt, hoch bewertete Segmente bevorzugt, Musik geschützt).
- [x] `dotnet build` und `dotnet test` laufen ohne Fehler durch.
