# Family Video Studio

## Windows-Desktop-App (Avalonia UI + `libmpv`)

Die native Windows-App in C# / .NET 8 nutzt Avalonia UI (Skia-Zeitleiste) und eingebettetes `libmpv` mit GPU-Hardware-Dekodierung (`d3d11va` / RTX 3090 Ti), um Konzertprojekte aus `%LOCALAPPDATA%\Family Video Studio\Projekte` ohne Vorab-Rendern direkt über virtuelle EDL-Schnittlisten abzuspielen, zu schneiden und als 1080p-MP4 zu exportieren ([ADR 0002](docs/adr/0002-windows-desktop-avalonia-libmpv.md)).

```powershell
dotnet run --project desktop/FamilyVideoStudio.Desktop
```

Optional mit anderem Projektordner:

```powershell
dotnet run --project desktop/FamilyVideoStudio.Desktop -- --projects-dir "D:\MeineProjekte"
```

Bedienung im Desktop-Studio:
- **Neues Projekt (`+ Neues Projekt`):** Projektname, Profil (`Konzert`, `Urlaub`, `Familienereignis`) und Aufnahmen/Kameras direkt mit nativer Windows-Dateiauswahl (inkl. UNC-Netzwerkfreigaben) anlegen; Audio-Synchronisation (Multicam) oder chronologische Verkettung (Einzelkamera-Urlaub) läuft nativ in C#/FFmpeg mit Fortschrittsanzeige.
- **Wiedergabe:** `Leertaste` (Play/Pause), `←`/`→` (±1 s), `Shift+←`/`→` (±5 s), `Alt+←`/`→` (±1 Frame), **✂ Schnitt prüfen** (2 s Vorlauf über die Schnittkante), Umschalter **Gekürzt** / **Original**.
- **Mehrspur-Zeitleiste & On-the-Fly Rolling-Edit:** Eigene Spuren (`PGM`, `V1..Vn`, `A1`), Zoom per `Strg + Mausrad` direkt um den Mauszeiger (`1×`–`16×`). Die Schnittkante zwischen zwei aktiven Clips lässt sich per Maus ziehen (einer wird länger, der andere kürzer) mit **GPU-beschleunigter Dual-`libmpv`-Split-Vorschau** (links Bild davor, rechts Bild danach, live on the fly). Doppelklick auf eine Kameraspur wechselt die Perspektive; gelbe Kanten oder **Anfang/Ende hier** kürzen die Enden; Mittelauswahl (`I`/`O` oder Ziehen) + `Entf` entfernt Bereiche; `Strg+Z` macht Schritte rückgängig.
- **Smart-Schnitt & lokale KI-Regie (Ollama):** Vollständige Multicam-Presets (**Konzert · Ruhig**, **Konzert · Musikalisch-dynamisch**) und Kürzungs-Presets mit Zielzeit in Minuten (**Urlaub · Highlights**, **Familienereignis**) mit Live-Fortschritt (`2/3 Kamera · % · min/min`) und Abbrechen-Funktion. Über **⚙ KI-Setup** lässt sich lokales Ollama direkt installieren (`winget` oder `ollama.com`), starten und ein empfohlenes Vision-Modell (`qwen2.5vl:7b`, `qwen3-vl:8b`, `gemma3:12b`, `gemma3:27b`, `qwen2.5vl:3b` oder eigenes Modell) mit `%`/`GB`-Fortschritt herunterladen. Pro Projekt wird einmalig ein gecachter Vision-Szenen- und Kamerakatalog (`*.ai-catalog.json`) erstellt, auf dem freie deutsche **Regie-Prompts** validiert in der Zeitleiste laufen.
- **Helligkeit:** Pro Aufnahme links in Echtzeit auf der GPU (`−50 %` bis `+100 %`, inkl. **Nachher / Vorher** und Rücksetzen). Vorschau und 1080p-Finalexport übernehmen dieselbe Korrektur; Quelldateien bleiben unverändert.

Voraussetzungen: .NET 8 SDK, `ffmpeg` und `ffprobe` im PATH (für den Finalexport mit den Encodern `libx264` und `aac`) sowie `libmpv-2.dll` unter `desktop/FamilyVideoStudio.Desktop/native/` für die Wiedergabe.


## Projektformat

Jedes Projekt liegt als `<Projekt-ID>.json` im Projektordner. Die Quelldateien werden nur gelesen und bleiben unverändert. Unbekannte Felder bleiben beim Speichern erhalten.

- `recordings` enthält je Aufnahme `id`, `name` und `sources`, die Quelldateien in ihrer tatsächlichen Reihenfolge. `master` ist die bevorzugte Tonquelle.
- `sync_settings` enthält je Quelldatei höchstens zwei manuelle Synchronpunkte (`anchors` mit `source_seconds` und `project_seconds`) und optional den gewählten Tonstream `audio_stream`.
- `synchronization` ist der Synchronisationsbericht. Je Quelldatei gilt `projektsekunden = offset_seconds + rate * quellsekunden`. Alle Frame-Intervalle beginnen einschließlich `start_frame` und enden vor `end_frame`, bei 25 fps. Die äußeren Grenzen enthalten auch sicher zugeordnete Überhänge. Material vor dem Beginn der bevorzugten Aufnahme hat negative Projektzeiten. `duration_frames` gibt die Gesamtlänge an. `master_timeline_complete` gibt an, ob alle Dauern der bevorzugten Aufnahme bekannt sind. `identity` hält Größe und Änderungszeit jeder Quelldatei zum Zeitpunkt der Synchronisation fest.
- `master_audio.segments` enthält die belegten Zeitbereiche des Master-Tons mit Aufnahme, Quelle und Stream-Kennung. Offene und bestätigte Lücken stehen samt Ersatzkandidaten in `master_audio.gaps`. Ein Ersatz zählt erst, wenn `approved_candidate` gesetzt ist.
- `draft` ist der Schnittentwurf mit `sync_digest`, `digest`, `direction`, `sections`, `cuts`, `brightness`, `video`, `audio` und `warnings`. `warnings` enthält `kind` (`video` oder `audio`) und das Originalintervall `[start_frame, end_frame)`. Die Ausgabe enthält alle Originalintervalle außer den ausdrücklich markierten `cuts`. Nur Ansage, Applaus und Pause dürfen gekürzt werden.
- `export_approval` bindet die Freigabe mit `digest` und `mode` (`complete` oder `incomplete`) an die geprüfte Fassung. `final_export` beschreibt den letzten Finalexport.

`ConcertDraftValidator.Validate` prüft den Entwurf vor Vorschau, Freigabe und Export gegen die aktuelle Synchronisation, die Dateikennungen, die Zeitgrenzen, die vollständige Reihenfolge, die Helligkeitswerte und den unabhängigen Master-Ton. `ConcertExporter.ExportMp4Async` rendert nur eine gültig freigegebene Fassung aus den Originalen mit 1920 × 1080 Pixeln, 25 fps, H.264-Bild und AAC-Ton in den Unterordner `Exporte/<Projekt-ID>` des Projektordners.

Projekte aus der früheren Browser-Version öffnen sich weiter. Vorschau, Freigabe und Export melden für sie „Projekt aus älterer Version: bitte neu synchronisieren.“ Nach einer neuen Synchronisation in der Desktop-App ist das Projekt voll nutzbar. Die Synchronisation erzeugt dabei einen neuen Schnittentwurf.

## Tests

```powershell
dotnet build desktop/FamilyVideoStudio.sln
dotnet test desktop/FamilyVideoStudio.sln
```

Die Tests erzeugen ihre Video- und Tondateien lokal mit FFmpeg und entfernen sie anschließend. Private Aufnahmen sind für die Tests nicht erforderlich.
