# Family Video Studio

## Windows-Desktop-App (Avalonia UI + `libmpv`)

Die native Windows-App in C# / .NET 8 nutzt Avalonia UI (Skia-Zeitleiste) und eingebettetes `libmpv` mit GPU-Hardware-Dekodierung (`d3d11va` / RTX 3090 Ti), um bestehende Konzertprojekte aus `%LOCALAPPDATA%\Family Video Studio\Projekte` ohne Vorab-Rendern direkt über virtuelle EDL-Schnittlisten abzuspielen, zu schneiden und als 1080p-MP4 zu exportieren ([ADR 0002](docs/adr/0002-windows-desktop-avalonia-libmpv.md)).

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

.NET-Tests ausführen:

```powershell
dotnet test desktop/FamilyVideoStudio.sln
```

## Browser-Studio & CLI (Vorläufer)

Der lokale Konzertprototyp inventarisiert Quelldateien, meldet Audio-Offsets und rendert eine kurze Multicam-Vorschau. Die CLI im Projektordner mit Python 3.10 oder neuer, NumPy aus `requirements.txt` sowie `ffmpeg` und `ffprobe` im PATH ausführen. Für die MP4-Ausgabe benötigt FFmpeg die Encoder `libx264` und `aac`.

## Konzertprojekt im Browser

```powershell
python -m family_video_studio studio
```

Das Browser-Studio benötigt Python 3.10 oder neuer. Die ausgegebene Adresse `http://127.0.0.1:8765` im Browser desselben Rechners öffnen. Für die Dateiprüfung muss `ffprobe` im PATH stehen, für die Synchronisation zusätzlich `ffmpeg` und NumPy aus `requirements.txt`. Unter Windows liegen die Projektdateien standardmäßig in `%LOCALAPPDATA%\Family Video Studio\Projekte`. Mit `--projects-dir` kann beim Start ein anderer lokaler Ordner gewählt werden. Pro Projektordner kann ein Studioprozess laufen. `--port` ändert den lokalen Port.

1. Ein benanntes Projekt anlegen und für jede Kameraperspektive eine Aufnahme hinzufügen.
2. Bei der passenden Aufnahme **Durchsuchen …** wählen, zum Ordner navigieren und die gewünschten Dateien markieren. Der Dialog unterstützt Laufwerke und vollständige UNC-Ordnerpfade wie `\\Server\Freigabe\Konzert 2025`. Alternativ die Quelldateien im Explorer mit **Als Pfad kopieren** übernehmen und je einen vollständigen Pfad pro Zeile einfügen.
3. Die erste Dateiliste wird nach Dateinamen mit Zahlen in natürlicher Reihenfolge sortiert. **Reihenfolge vorschlagen** sortiert die gesamte Aufnahme erneut. Mit den Pfeilen lässt sich die tatsächliche Abfolge einstellen.
4. **Quelldateien prüfen** zeigt die Dauer lesbarer Dateien oder einen Lesefehler. Unter **Tonspur und Synchronpunkte** lässt sich bei Dateien mit mehreren Spuren die gewünschte Tonspur auswählen. Die Originale werden ausschließlich gelesen.
5. **Synchronisation berechnen** speichert die aktuellen Einstellungen und vergleicht mehrere Tonanker pro Quelldatei. Das Ergebnis zeigt Offset und Uhrdrift oder den Grund für eine unsichere Zuordnung. Ohne ausgewählte Tonquelle nutzt das Studio die Aufnahme mit der längsten zusammenhängenden Tonabdeckung als Zeitbasis. Die Empfehlung lässt sich übernehmen und die bevorzugte Aufnahme jederzeit ändern.
6. Unter **Tonspur und Synchronpunkte** einer anderen Aufnahme die passenden Zeiten im Projekt und in der Quelldatei in Sekunden eintragen. Ein Punkt korrigiert den Offset, zwei korrigieren zusätzlich die Drift. Die Einstellungen übernehmen und die Synchronisation erneut berechnen.
7. Tonlücken erscheinen mit ihrem Zeitbereich, auch wenn sicher synchronisiertes Material vor oder nach der bevorzugten Aufnahme liegt. **Ersatz bestätigen** übernimmt den vorgeschlagenen Abschnitt in den Master-Ton. Lücken ohne belastbar ausgerichteten Ersatz bleiben offen. Nach Änderungen an Quellen, Reihenfolge, Zeitbasis oder Synchronisationseinstellungen erneut berechnen und den Ersatz erneut bestätigen.

Mit **Projekt speichern** lassen sich Gruppierung, Reihenfolge und Einstellungen auch ohne Berechnung sichern. Das Projekt lässt sich aus **Lokale Projekte** erneut öffnen. Die gespeicherte Synchronisation und bestätigte Ersatzabschnitte erscheinen wieder.

Die Browser-Zeitbasis folgt den bekannten Dateidauern der bevorzugten Aufnahme in der gespeicherten Reihenfolge. Fehlt die Dauer einer Datei, bleibt der nachfolgende Zeitbereich unbestimmt. Das Studio meldet Tonintervalle und Bildabdeckung in ganzen Frames bei 25 fps. Eine Dateigrenze zwischen zwei Frames kann deshalb einen zusätzlichen Prüfabschnitt erzeugen. Das Studio kann fehlende oder verkürzte Tonspuren markieren. Ob aufgezeichnete Stille zum Konzert gehört, lässt sich an der Abdeckung allein nicht erkennen.

Für Schnitt und Vorschau enthält das Projekt bei berechneter Synchronisation `synchronization`. Je Quelldatei gilt `projektsekunden = offset_seconds + rate * quellsekunden`. Alle Frame-Intervalle beginnen einschließlich `start_frame` und enden vor `end_frame`. Die äußeren Grenzen enthalten auch sicher zugeordnete Überhänge. Material vor dem Beginn der bevorzugten Aufnahme hat negative Projektzeiten. `duration_frames` gibt die Gesamtlänge an. Die Zeit in Vorschau und Export beginnt bei Frame 0. `master_audio.segments` enthält belegte Zeitbereiche mit Aufnahme, Quelle und Stream-Kennung. Offene und bestätigte Lücken stehen samt Kandidaten in `master_audio.gaps`. `master_timeline_complete` gibt an, ob alle Dauern der bevorzugten Aufnahme bekannt sind.

## Schnittentwurf und Vorschau

1. Nach dem Synchronisieren **Schnittentwurf erzeugen** wählen. Das Konzertprofil übernimmt die ganze bekannte Originalzeit einschließlich Musik, Ansagen, Applaus und Pausen. Alle Abschnitte sind zunächst geschützt. Unveränderte defekte oder fehlende Quellen außerhalb der bevorzugten Aufnahme führen zur Wahl verfügbarer Perspektiven oder zu sichtbaren Lücken. Sobald eine registrierte Quelldatei erscheint oder sich ändert, ist eine neue Synchronisation erforderlich. Projekte mit älterem Synchronisationsstand brauchen ebenfalls eine neue Berechnung, damit vor dem Export die erweiterte Zeitachse geprüft werden kann.
2. Optional einen Regiewunsch eingeben, etwa „Beginne mit Bühne und wechsle alle 8 Sekunden“ oder „Wechsle nur zwischen Bühne und Seite, einmal pro Minute“. Bei einer Beschränkung wechselt die Regie zwischen den genannten Perspektiven und nimmt nur bei fehlender Abdeckung eine andere sicher synchronisierte Kamera. Wechselabstände von 1 bis 60 Sekunden sind möglich. Ohne Angabe verwendet die Regie 8 Sekunden. „Häufiger“ setzt 4 Sekunden und „seltener“ 15 Sekunden. Die Oberfläche zeigt die angewendete Interpretation und meldet, ob sich der Bildschnitt geändert hat. Das Studio analysiert keine Bildinhalte. Ein Wunsch ohne erkannten Aufnahmenamen oder Wechselabstand wird zurückgewiesen. Wünsche zum Entfernen, Umsortieren oder Stummschalten weist das Konzertprofil zurück.
3. Unter **Perspektiven prüfen und tauschen** stehen für jede Einstellung die anderen sicher synchronisierten Aufnahmen zur Auswahl, die den kompletten Bereich abdecken. Der Master-Ton bleibt bei Bildwechseln durchgehend. **Bildschnitt neu vorschlagen** erzeugt einen neuen Bildschnitt mit den vorhandenen Abschnittsmarkierungen, Kürzungen und Helligkeitswerten.
4. Über **Schnitt-Monitor & Zeitleiste** lässt sich das Konzert direkt mit **▶ Abspielen** (`Leertaste`), Schritt-Tasten (`−5 s`, `−1 s`, `+1 s`, `+5 s`) und **✂ Schnitt prüfen** (spielt 2 Sekunden vor dem Schnitt über die Schnittkante) abspielen. Kürzungen an Anfang und Ende (**Anfang hier abschneiden**, **Ende hier abschneiden** oder Kanten ziehen) sowie in der Mitte (**In `[`** / **Out `]`** oder Bereich aufziehen + **✂ Bereich entfernen** / `Entf`) wirken sofort live beim Abspielen als Ripple-Delete auf Bild und Master-Ton, ohne dass die gesamte Vorschau nach jedem Schnitt neu gerendert werden muss. Als **Musik** markierte Abschnitte bleiben geschützt. Entfernte Bereiche lassen sich per Klick oder **↩ Rückgängig** (`Strg+Z`) wiederherstellen.
5. Unter **Helligkeit zwischen Aufnahmen angleichen** lässt sich die Helligkeit pro Aufnahme zwischen −50 % und +100 % einstellen und einzeln oder gesamt zurücksetzen. Der direkte Vorher-Nachher-Vergleich je Aufnahme sowie der Umschalter **Vorher (Original)** / **Nachher (korrigiert)** und die Sprünge zu Perspektivwechseln in der Videovorschau zeigen den Effekt sofort. **Helligkeit speichern** übernimmt die Korrektur in den Schnittentwurf für Vorschau und Finalexport; die Quelldateien bleiben unverändert.
6. Unter **Originalablauf markieren und kürzen** lassen sich Bereiche zusätzlich sekundengenau in Originalzeit als **Musik**, **Ansage**, **Applaus** oder **Pause** markieren, kürzen und wiederherstellen.
7. **Vorschau rendern** erstellt lokal eine abspielbare MP4 der aktuellen Fassung mit 640 × 360 Pixeln. Bildlücken werden schwarz und Tonlücken bleiben stumm. Die Warnliste nennt die betroffenen Zeiten im Original und in der Vorschau. **Ausschnitt ansehen** rendert bis zu 30 Sekunden um die gewählte Quelllücke mit bis zu fünf Sekunden Kontext davor und danach. Für die Exportfreigabe bleibt die vollständige Vorschau erforderlich. Nach einer Schnitt- oder Helligkeitsänderung neu rendern. Wenn sich Quellen oder Synchronisation ändern, einen neuen Entwurf auf Grundlage der aktualisierten Synchronisation erstellen.

Die Vorschau liest die registrierten Originale und braucht lokalen Platz für die MP4 und temporäre Renderdateien. Ältere Vorschau-MP4s bleiben im Projektordner erhalten, weil andere Projekte sie als Quelle verwenden können. Das Studio bietet nur die aktuelle Fassung zur Wiedergabe an. Regie, Entwurf, Rendering und Wiedergabe laufen über den lokalen Studioprozess.

## Finalexport

1. Die aktuelle Vorschau abspielen und mit **Geprüfte Fassung freigeben** bestätigen. Änderungen an Schnitt, Synchronisation oder Quellen erfordern eine neue Vorschau und Freigabe. Die Freigabe bleibt beim Wiederöffnen des Projekts erhalten, solange die geprüfte Fassung aktuell ist.
2. Bei angezeigten Quelllücken ist der Standardexport gesperrt. **Geprüfte Fassung als unvollständig freigeben** erlaubt den Export der bekannten Zeitachse. Bildlücken werden schwarz und Tonlücken bleiben stumm. Ist die weitere Konzertdauer unbekannt, bleibt der Export gesperrt, bis die fehlenden Quellen geprüft sind und die Synchronisation aktualisiert wurde.
3. **MP4 exportieren** beziehungsweise **Unvollständige MP4 exportieren** rendert aus den Originalen mit 1920 × 1080 Pixeln, 25 fps, H.264-Bild und AAC-Ton. Die MP4 liegt im Unterordner `Exporte/<Projekt-ID>` des Projektordners. **Letzter Finalexport** zeigt den vollständigen Dateipfad, den Freigabemodus sowie bei Lücken die Zeiten im Original und im Export. Jeder Export erzeugt eine eigene Datei. Der Schnittentwurf bleibt bearbeitbar.

Lokale Quelldateien lassen sich ohne Internetverbindung bearbeiten und exportieren. Bei einer UNC-Quelle braucht der Rechner weiterhin Zugriff auf die zugehörige Freigabe.

### Schnittfassung für den Export

`family_video_studio.concert_draft.validate_draft(project)` prüft das gespeicherte `draft` gegen die aktuelle Synchronisation, Dateikennungen, Zeitgrenzen, vollständige Reihenfolge, Helligkeitswerte pro Aufnahme und den unabhängigen Master-Ton. Es liefert die validierte Schnittfassung mit `digest`, `sections`, `cuts`, `brightness`, `video`, `audio` und `warnings`. `warnings` enthält `kind` (`video` oder `audio`) und das Originalintervall `[start_frame, end_frame)`. Die Ausgabe enthält alle Originalintervalle außer den ausdrücklich markierten `cuts`. Für die aktuelle Vorschau gilt `draft.get("preview") == draft["digest"]`.

`family_video_studio.concert_render.render_concert(project, output, width=640, height=360)` validiert und rendert aus den Originalen in eine neue MP4. Bild und Ton werden getrennt mit `projektsekunden = offset_seconds + rate * quellsekunden` verarbeitet. Die Funktionsaufrufe arbeiten pro Clip und führen die temporären Spuren anschließend zusammen, sodass die Anzahl der Dateien die FFmpeg-Kommandozeile kaum beeinflusst. Das Ziel muss ein neuer `.mp4`-Pfad sein.

## Konzert für die CLI erfassen

In `konzert.json` stehen die Quelldateien in der tatsächlichen Reihenfolge je Aufnahme. Relative Pfade beziehen sich auf den Ordner des Manifests. Absolute Windows-Pfade und UNC-Pfade können direkt eingetragen werden. Backslashes in JSON müssen verdoppelt werden.

```json
{
  "master": "buehne",
  "recordings": {
    "buehne": ["medien/buehne-01.mov", "medien/buehne-02.mov"],
    "seite": ["medien/seite-01.mpg"],
    "publikum": ["medien/handy.mp4"]
  }
}
```

```powershell
python -m family_video_studio inventory konzert.json
python -m family_video_studio sync konzert.json
python -m family_video_studio preview konzert.json vorschau.mp4 --start 0 --duration 12 --shot-seconds 3
```

- `inventory` gibt je Quelldatei den Pfad, die Dauer in Sekunden, die primäre Stream-Zeitbasis und die Stream-Daten oder einen konkreten Lesefehler aus.
- `sync` vergleicht mehrere Abschnitte der ersten Tonspur jeder Quelldatei mit dem Master-Ton und gibt die Zuordnung als JSON aus. `offset_seconds` ist der Beginn der Quelldatei relativ zum ersten Sample des Master-Tons. Ein negatives Offset bedeutet, dass die Quelldatei vorher beginnt. `uncertain` nennt den Grund für eine unsichere Zuordnung. `correlation` beschreibt die Ähnlichkeit der Audiopegel in mehreren Frequenzbändern.
- `preview` richtet die Quellen erneut aus. Es wechselt zwischen sicher zugeordneten Perspektiven in der Reihenfolge des Manifests, beginnend mit der Master-Aufnahme. Wenn eine Perspektive an einer Dateigrenze weiterläuft, kann die CLI die nächste Quelldatei derselben Aufnahme verwenden. Das JSON benennt die tatsächlich verwendeten Bild- und Tonclips. Bildwechsel verwenden durchgehend den gewählten Master-Ton. Die Ausgabe ist eine neue MP4-Datei mit 640 × 360 Pixeln bei 25 fps.

Die CLI meldet Lesefehler im JSON mit Exitcode 1. Andere Ausführungs- oder Eingabefehler ergeben Exitcode 2. Der Synchronisationsbericht kann unsichere Zuordnungen auch bei Exitcode 0 enthalten. Die Vorschau braucht eine Bildabdeckung für den gewählten Zeitraum, mindestens zwei verwendbare Perspektiven und eine durchgehend lesbare Master-Aufnahme. Bei fehlender Überlappung kann ein anderer Ausschnitt über `--start`, `--duration` und `--shot-seconds` gewählt werden.

Der Prototyp reiht die Master-Dateien lückenlos in Manifestreihenfolge aneinander. Der Abgleich sucht passende Audioabschnitte im 20-ms-Raster und meldet einen festen Offset pro Quelldatei. Stark abweichende Kameratonspuren, wiederholte Passagen, zu kurze Überlappungen und Uhrdrift können eine Zuordnung erschweren. Die Abnahme mit Konzertaufnahmen ist in [Ticket 02](.scratch/konzert-mvp/issues/02-reale-abnahme.md) dokumentiert.

## Tests

```powershell
python -m unittest discover -s tests -v
```

Die Tests erzeugen ihre Video- und Tondateien lokal und entfernen sie anschließend. Private Aufnahmen sind für die Tests nicht erforderlich.
