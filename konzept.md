# Family Video Studio

> Historisches Ausgangskonzept. Plattform und Bedienform sind inzwischen entschieden: eine native Windows-Desktop-App in C# / .NET ([ADR 0002](docs/adr/0002-windows-desktop-avalonia-libmpv.md), [SPEC.md](SPEC.md)). Die hier genannten Python-Komponenten gehören nicht mehr zum Projekt.

## 1. Vision und Zielsetzung

Eine selbst gehostete, agentengesteuerte Anwendung, die private Familienvideos analysiert und daraus automatisch hochwertige, nachvollziehbare und nachbearbeitbare Filme erstellt. Der Benutzer beschreibt das gewünschte Ergebnis in natürlicher Sprache, prüft einen Schnittentwurf und exportiert den Film. Originaldateien bleiben unverändert.

**Zielplattform:** Ein Windows-Arbeitsrechner mit RTX 3090 Ti (24 GB VRAM) führt die gesamte Verarbeitung lokal aus. Die Originale liegen auf einer Netzwerkfreigabe. Analyse, Regie, Vorschau und Export laufen ohne Cloud-Dienste. Für den ersten Stand ist eine Browseroberfläche auf demselben Rechner vorgesehen. Die endgültige Bedienform (lokale Weboberfläche oder Windows-App) und die Implementierungssprache bleiben offen.

## 2. Anwendungsfälle

| Profil | Anforderungen |
|---|---|
| Urlaub | Chronologie, abwechslungsreiche Motive, Vermeidung redundanter Szenen, Musik und Originalton, Zielzeit beispielsweise 8–12 Minuten |
| Klavierkonzert | Vollständige Darbietung, kontinuierlicher Master-Ton, Synchronisierung mehrerer Kameras, musikalisch sinnvolle Perspektivwechsel, keine automatische Kürzung des Stücks |
| Familienereignis | Gespräche und besondere Momente erhalten, Fotos und Videos kombinieren, natürliche Farben, zurückhaltende Übergänge |
| Archiv | Automatische Beschreibung, Suche, Qualitätsbewertung und Gruppierung ohne zwingende Filmerstellung |

**Erstes Projekt:** Ein Konzert mit drei Aufnahmen desselben Ereignisses. Die erste besteht aus mehreren MPG-Dateien, die zweite aus vier längeren MOV-Dateien, die dritte stammt vom Handy. Zahl und Format der Handydateien, zeitliche Abdeckung und Eignung der Tonspuren sind noch zu prüfen.

## 3. Benutzerablauf

1. Projekt erstellen, NAS-Ordner auswählen und Profil festlegen.
2. Medien inventarisieren, Metadaten lesen, Proxy-Dateien erzeugen und analysieren.
3. Agent erhält Szenenkatalog und Benutzerwünsche; er erstellt einen strukturierten Schnittplan.
4. Regelbasierter Validator prüft Zeitgrenzen, Medienreferenzen, Tonkontinuität und Profilregeln.
5. Vorschau rendern und im Browser anzeigen. Benutzer kann Szenen sperren, ersetzen, kürzen oder per Textanweisung ändern.
6. Die geprüfte Fassung freigeben und mit den Originaldateien als Quelle rendern. Jede Änderung am Schnitt erfordert eine neue Freigabe. Der MVP exportiert MP4, der bearbeitbare Schnittentwurf bleibt im Projekt gespeichert.

Beispiel: „Erstelle einen zehnminütigen Urlaubsfilm. Bevorzuge gemeinsame Aktivitäten und schöne Landschaften. Erhalte wichtige Gespräche und verwende nur die von mir ausgewählte Musik.“

## 4. Früherer Architekturvorschlag

Dieser Entwurf dokumentiert die ursprüngliche Server- und Worker-Variante. Für die weitere Planung gilt die lokale Windows-Zielplattform aus Abschnitt 1. Die Komponenten und Technologien werden dafür neu bewertet.

```mermaid
flowchart TD
  NAS[Synology NAS: Originale und Exporte] --> W[GPU Worker: Windows]
  UI[Web UI] --> API[Ubuntu: API und Orchestrator]
  API --> DB[(PostgreSQL: Projekte, Szenen, Jobs)]
  API --> W
  W --> DB
  DB --> A[Director Agent: lokal oder optional Cloud]
  A --> V[Timeline Validator]
  V --> R[FFmpeg Renderer]
  R --> NAS
  R --> UI
  UI --> API
```

Der Server verwaltet Projekte und Jobs dauerhaft. Der GPU-Worker meldet sich an, holt Aufträge ab und verarbeitet die Medien, sobald der Windows-PC verfügbar ist. Bei ausgeschaltetem PC bleiben GPU-Jobs in der Warteschlange. Der Server kann leichte CPU-Jobs optional selbst übernehmen.

### Technologievorschlag

| Komponente | Vorschlag | Aufgabe |
|---|---|---|
| Frontend | React + TypeScript | Projektverwaltung, Medienbrowser, Timeline, Vorschau |
| Backend | FastAPI + Python | REST-API, Agentenwerkzeuge, Validierung |
| Datenbank | PostgreSQL | Metadaten, Analysen, Jobzustände, Versionen |
| Job-System | PostgreSQL-basierte Jobqueue, später optional Redis | Leasing, Retry, Fortschritt, Abbruch |
| Video | FFmpeg / ffprobe | Proxies, Metadaten, Rendern, Audio |
| Szenenerkennung | PySceneDetect | Schnittgrenzen innerhalb von Dateien |
| Bildanalyse | OpenCV | Schärfe, Helligkeit, Bewegung, Duplikatkandidaten |
| Semantik | Lokales Qwen-VL-Modell, zunächst quantisierte geeignete Variante | Bild- und Szenenbeschreibungen |
| Sprache | faster-whisper | Transkripte mit Zeitstempeln |
| Audioanalyse | librosa, NumPy/SciPy | Rhythmus, Pegel, Audiosynchronisierung |
| Timeline | Eigenes JSON-Schema + OpenTimelineIO | Reproduzierbarer Schnitt, Austausch |
| Agenten | Provider-Adapter + optional MCP | Planung und Revision |

Python ist hier wegen des ML-Ökosystems gewählt. Ein .NET-8-Backend wäre ebenfalls möglich, würde aber zusätzliche Python-Worker-Schnittstellen erfordern. Modellversionen, Lizenzen und tatsächliche GPU-Auslastung müssen vor Implementierung geprüft werden.

## 5. Medienanalyse

### 5.1 Import und technische Analyse

- SHA-256 oder schneller Fingerprint mit nachgelagerter Hashprüfung; Änderungen über Größe und Zeitstempel erkennen.
- EXIF-/Container-Metadaten, Aufnahmezeit, Rotation, FPS, Auflösung, Audio, HDR und Farbraum erfassen.
- Zeitstempel mit Zeitzone speichern; fehlende oder widersprüchliche Aufnahmezeiten kennzeichnen und editierbar machen.
- Proxies in etwa 720p mit stabilen Zeitbezügen erzeugen; Originalzeitstempel bei variabler Framerate korrekt abbilden.
- Szenengrenzen erkennen und lange kontinuierliche Aufnahmen zusätzlich in analysierbare Fenster unterteilen. Analysefenster sind keine verpflichtenden Schnitte.

### 5.2 Visuelle und akustische Analyse

Pro Szene mehrere zeitlich verteilte Keyframes analysieren, bei hoher Bewegung oder Unsicherheit mehr Frames verwenden. Ein lokales Vision-Modell liefert Beschreibung, sichtbare Aktivitäten und mögliche Highlights. Keine zuverlässige Identifizierung von Familienmitgliedern aus dem Modell voraussetzen; optional manuelle Personen-Tags.

Weitere Merkmale: Schärfe, Belichtung, Kamerabewegung, visuelle Ähnlichkeit, Sprachsegmente, Audioqualität und gegebenenfalls musikalische Beats. Qualitätswerte dienen als Hinweise, nicht als Ausschlussregel: eine verwackelte, aber wichtige Erinnerung kann erhalten bleiben.

Beispiel eines Szenendatensatzes (illustrative Werte):

```json
{
  "scene_id": "s_0042",
  "asset_id": "v_0012",
  "start_ms": 12400,
  "end_ms": 28600,
  "description": "Familie am Strand, gemeinsames Spielen",
  "tags": ["strand", "familie", "aktivitaet"],
  "quality": {"sharpness": 0.81, "stability": 0.74},
  "speech_present": true,
  "highlight_score": 0.87,
  "confidence": 0.78
}
```

Scores sind heuristisch und müssen anhand eigener Videos kalibriert werden. Transkripte und Keyframes werden zwischengespeichert, damit Änderungen am Schnitt keine erneute Analyse aller Videos erfordern.

## 6. Agentenarchitektur

Keine autonome Agentenschleife mit unbegrenzten Shell-Rechten. Ein Orchestrator steuert klar definierte Werkzeuge und Zustände. Für den MVP reicht ein einziger Director Agent mit regelbasierter Prüfung; spezialisierte Rollen sind später möglich.

| Rolle | Verantwortung |
|---|---|
| Analyzer | Deterministische Pipeline und lokale Modelle; erstellt Szenenkatalog |
| Director | Geschichte, Auswahl, Reihenfolge, Dauer und Schnittplan |
| Editor | Übersetzt gültigen Plan in konkrete Renderoperationen |
| Reviewer | Prüft Wiederholungen, Tempo, Tonübergänge und Benutzerwünsche |
| Validator | Nicht-LLM-Prüfung aller technischen und profilbezogenen Regeln |

### MCP-Werkzeuge / interne API

- `list_assets(project_id)`
- `search_scenes(project_id, query, filters, limit)`
- `get_scene_details(scene_id)`
- `get_keyframes(scene_id, limit)`
- `get_transcript(asset_id, start_ms, end_ms)`
- `get_timeline(project_id, version)`
- `propose_timeline(project_id, base_version, timeline)`
- `validate_timeline(project_id, version)`
- `render_preview(project_id, version)`
- `get_job_status(job_id)`

Finalexport über Benutzerfreigabe. Werkzeuge dürfen nur auf registrierte Projektdateien zugreifen. Keine beliebigen Dateipfade oder Shell-Kommandos aus Agentenausgaben ausführen.

### Lokale Verarbeitung und Datenschutz

- Medienanalyse, Regie und Rendering erfolgen lokal.
- Originale und abgeleitete Inhalte wie Keyframes, Transkripte und Szenenbeschreibungen bleiben in der lokalen Umgebung.
- Kandidaten über Datenbankfilter reduzieren; Agent ruft Details nur bei Bedarf ab.
- Kontext- und Aufruflimits, begrenzte Revisionsrunden, Nutzungsprotokoll.

## 7. Schnittplan und Rendering

Timeline als versioniertes JSON mit Medienreferenzen, Quellzeit, Zielzeit, Tonspuren und Übergängen. Alle Zeiten sind ganzzahlige Millisekunden; beim Rendern werden sie anhand der Quellzeitbasis auf tatsächliche Frames abgebildet. Für musikalische Synchronisation intern zusätzlich samplegenaue Audio-Offsets speichern.

```json
{
  "schema_version": 1,
  "profile": "vacation",
  "video_tracks": [{"clips": [
    {"asset_id": "v_0012", "source_in_ms": 12400,
     "source_out_ms": 20400, "timeline_in_ms": 0,
     "transition_out": {"type": "cut", "duration_ms": 0}}
  ]}],
  "audio_tracks": [{"type": "source_audio", "gain_db": 0}],
  "output": {"width": 3840, "height": 2160, "fps": 30}
}
```

Der Validator prüft Medienexistenz, gültige Zeitbereiche, Spurüberlappungen, Übergangslängen, maximal erlaubte Filmdauer und Pflichtszenen. Der Renderer kompiliert den Plan in FFmpeg-Operationen, normalisiert Format und Farbraum bewusst und nutzt optional NVENC. Audio-Ducking nur bei passendem Profil. Keine künstliche 4K-Qualität versprechen, wenn das Original niedriger aufgelöst ist.

Ausgabe: MP4 (H.264/H.265, wählbar), Vorschau, Schnittplan und Analysebericht. OTIO-Export ergänzen; Resolve-Kompatibilität mit konkreter Version, Effekten, Audio und Übergängen praktisch testen. Bei Bedarf FCPXML oder EDL als zusätzliche Austauschformate implementieren. Kein verlustfreier Roundtrip für beliebige Effekte garantiert.

## 8. Konzertprofil

1. Quelldateien beim Import den drei Aufnahmen zuordnen und die vorgeschlagene Reihenfolge je Aufnahme prüfen. Die Anwendung schlägt eine bevorzugte Tonquelle für den Master-Ton vor.
2. Audio-Korrelation zur Offset-Ermittlung verwenden; bei langen Aufnahmen Clock-Drift über mehrere Anker messen und bei Bedarf kompensieren. Bei einer Unterbrechung der bevorzugten Tonquelle schlägt die Anwendung einen synchronen Ersatzabschnitt aus einer anderen Aufnahme vor. Tonwechsel stehen zur Freigabe. Fehlt der Ton in allen Aufnahmen, wird die Lücke vor dem Export angezeigt.
3. Unsichere Synchronisation markieren und im Entwurf eine sicher synchronisierte Perspektive bevorzugen. Ist an einer Stelle keine sicher synchronisierte Perspektive verfügbar, muss der Benutzer die Stelle vor dem Export prüfen. Manuelle Synchronpunkte können die Zuordnung korrigieren.
4. Kameras nach Bildqualität, Verfügbarkeit und Bildausschnitt bewerten. Perspektiven auf Hände, Gesicht oder Gesamtansicht erkennen, sofern sichtbar.
5. Schnittkandidaten bei musikalisch sinnvollen Stellen bevorzugen; keine hektischen Wechsel. Mindestdauer pro Einstellung konfigurierbar, beispielsweise 5 Sekunden.
6. Im ersten Entwurf den zeitlichen Ablauf einschließlich Ansagen, Applaus und Pausen erhalten. Der Benutzer kann diese Abschnitte bei der Prüfung kürzen. Alle musikalischen Beiträge bleiben vollständig und in ihrer ursprünglichen Reihenfolge. Master-Ton bei Perspektivwechseln durchlaufen lassen. Pegelanpassung optional.
7. Bei fehlender Kamera auf eine verfügbare Perspektive zurückfallen; Lücken oder fehlenden Master-Ton vor Export melden, nicht kaschieren.

Das gewählte Konzertprofil gibt der lokalen Regie die Regeln vor. Ein optionaler Zusatzprompt steuert die Bildregie, etwa die bevorzugte Perspektive bei Soli oder die Häufigkeit der Wechsel. Der Validator prüft unabhängig vom Prompt die Vollständigkeit der Musik und die Kontinuität des Master-Tons bei Bildschnitten.

Im Konzert-MVP kürzt der Benutzer Ansagen, Applaus oder Pausen selbst. Automatische Kürzung solcher Abschnitte ist ein späterer eigener Modus. Das Urlaubsprofil darf später Szenen automatisch auswählen, kürzen und auf eine gewünschte Filmlänge zuschneiden.

Fehlt während eines Stücks in allen Aufnahmen Bild oder Ton, markiert die Vorschau die betroffene Stelle und der Standardexport bleibt gesperrt. Der Benutzer kann diese konkrete Fassung mit dokumentierter Lücke ausdrücklich als unvollständig freigeben und exportieren.

Abnahme eines vollständigen Exports: Alle musikalischen Beiträge sind lückenlos und in der ursprünglichen Reihenfolge enthalten. Der Master-Ton hat keine unbeabsichtigten Sprünge oder unzulässigen Zeitdehnungen. Die Synchronität wird an mehreren Kontrollpunkten geprüft. Als vorläufiger Messwert gilt maximal ein Ausgabeframe A/V-Abweichung an diesen Punkten, sofern das Quellmaterial dies ermöglicht.

## 9. Früherer Deployment-Vorschlag

Die folgende Server- und Worker-Aufteilung gehört zum ursprünglichen Entwurf. Die Speicherorte für Arbeitsdaten und Exporte des Windows-Betriebs sind offen.

```text
NAS / FamilyVideoStudio/
  originals/            # nur lesbar für Worker
  projects/<id>/
    proxies/
    keyframes/
    analysis/
    timelines/
    previews/
    exports/
```

Ubuntu: Docker Compose mit API, Web UI und PostgreSQL. Windows: Worker als lokaler Prozess oder Windows-Dienst; Python/CUDA-Umgebung separat installieren. Alternativ WSL2/Docker mit GPU-Passthrough nach erfolgreichem Test. Schneller lokaler SSD-Cache für Proxies und temporäre Renderdateien, NAS via SMB. Pfadmapping zwischen Linux und Windows über logische Medien-IDs statt identischer absoluter Pfade.

Jobs: `queued -> leased -> running -> completed/failed/cancelled`. Heartbeats, Ablauf der Lease, begrenzte Retries, idempotente Schritte, Checkpoints, atomare Ausgabedateien. GPU-Slots zunächst auf einen schweren Analysejob begrenzen; Ressourcenverbrauch messen, bevor Parallelität erhöht wird.

Sicherheit: LAN/VPN-Zugriff, Authentifizierung, Worker-Token, getrennte Read-only-Originale und Schreibverzeichnisse, keine ungeprüften Uploads oder öffentlich exponierten Admin-Endpunkte. Datenbank und Projektmanifeste sichern. Proxies und Analysedaten ebenfalls als private Daten behandeln; Löschfunktion pro Projekt anbieten.

## 10. Bedienoberfläche

- Dashboard: Projekte, Jobstatus, Fortschritt, Fehler und GPU-Worker-Verfügbarkeit.
- Projektassistent: Medienordner, Profil, gewünschte Dauer, Musik, Pflichtszenen, Datenschutzmodus.
- Szenenbrowser: Keyframes, Beschreibung, Zeitstempel, Qualitätsindikatoren, Filter und manuelle Tags.
- Timeline: Vorschau, Clips umordnen, In/Out-Punkte bearbeiten, sperren, entfernen und ersetzen; Undo über Timeline-Versionen.
- Agentenchat: Änderungen als neue Timeline-Version vorschlagen, Unterschiede anzeigen, gesperrte Szenen respektieren.
- Export: Auflösung, Codec, Zielordner und Timeline-Format; Warnungen vor Freigabe.

## 11. Entwicklungsplan

| Phase | Umfang | Abnahmekriterium |
|---|---|---|
| Technikprototyp | Import der drei Konzertaufnahmen, Zeitbasis, Audio-Sync und kurze Vorschau | Alle drei Aufnahmen lassen sich lokal einlesen. Ausschnitte prüfen die Synchronität bei einem Perspektivwechsel und an mindestens einer Dateigrenze. Fehlende Überlappung wird festgehalten. |
| Konzert-MVP | Lokale Regie, Validator, Multicam-Schnitt, Vorschau, Korrektur und Freigabe | Benutzer beauftragt den Entwurf per Text, prüft die Vorschau, ersetzt bei Bedarf einen Clip und exportiert das freigegebene Konzertvideo |
| Ausbau | Weitere Profile, OTIO/Resolve, Archivsuche | Eigene Abnahmekriterien je Erweiterung |

MVP bewusst ohne Gesichtserkennung, komplexe Effekte, generative Videos, automatische Musiksuche und vollständigen NLE-Ersatz. Musik zunächst nur aus vom Benutzer bereitgestellten, entsprechend nutzbaren Dateien.

## 12. Repository-Vorschlag

```text
family-video-studio/
  apps/web/
  services/api/
  workers/media/
  packages/timeline-schema/
  packages/agent-tools/
  deploy/compose.yaml
  tests/fixtures/
  tests/integration/
  docs/architecture.md
  docs/profiles.md
  AGENTS.md
  README.md
```

Tests: synthetische Videos mit bekannten Zeitstempeln, unterschiedliche Frameraten, Rotation, beschädigte Dateien, fehlendes Audio, Audioversatz und Drift, Wiederaufnahme nach Worker-Absturz, ungültige Agentenausgaben und Exportvergleich. Keine privaten Familienvideos in öffentliche Testfixtures oder Git einchecken.

## 13. Erfolgskriterien und offene Entscheidungen

- Originale bleiben unverändert; erneutes Rendering desselben Plans ist nachvollziehbar.
- Der gesamte Workflow einschließlich Regie funktioniert ohne Cloud-Zugang.
- Jeder automatische Schnitt ist über die Timeline nachvollziehbar und korrigierbar.
- Verarbeitungskosten, Analysezeit, VRAM-Bedarf, Renderzeit und Qualität anhand realer Testprojekte messen, nicht vorab garantieren.
- Für den ersten durchgängigen Workflow die drei vorhandenen Konzertaufnahmen verwenden.

Offen: konkretes Vision- und Regiemodell, unterstützte Quellformate, gewünschter Resolve-Workflow, Benutzerverwaltung, NAS-Pfade, Umgang mit HDR sowie optimale Standardwerte für Szenendauer und Qualität. Die vorgeschlagene Architektur ist ein Entwurf, keine bereits implementierte oder getestete Lösung. Externe Projekte sind keine zwingenden Abhängigkeiten; ihre Eignung und Lizenzen wären separat zu prüfen.

**Erster Entwicklungsauftrag nach Abschluss der Konzeptklärung:** Mit einem lokalen CLI-Prototyp in Python und FFmpeg die Konzertdateien inventarisieren, die Zeitbasis und gemeinsamen Audioabschnitte prüfen und eine kurze Multicam-Vorschau rendern. Danach entscheiden, ob Rust für die Windows-Anwendung einen konkreten Vorteil bietet und welche Analysebausteine in Python bleiben.
