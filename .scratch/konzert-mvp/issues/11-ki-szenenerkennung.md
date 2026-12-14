# 11 · KI-Szenenerkennung als Grundlage für den automatischen Schnitt

Status: in-progress
Blocked by: Keine
Priorität: hoch

- [Spezifikation](../spec.md)
- [ADR 0002](../../../docs/adr/0002-windows-desktop-avalonia-libmpv.md)

Der automatische Schnitt soll auf erkannten Szenen aufbauen: Musik, Ansage, Applaus und Pause, dazu Bildwechsel und die beste Kamera je Szene. Nur so schneidet die Regie an sauberen Stellen und lässt die Musik vollständig.

## Ist-Stand (Review 2026-12-14)

- `SceneDetector.DetectScenes` erkennt Szenengrenzen aus Dateigrenzen, Tonzuständen (Sprache, Musik, Applaus, Stille) und Bildwechseln. `AiSceneCatalogBuilder` ergänzt per Ollama die Kamerarollen und pro Szene `best_camera`, `avoid_cameras` und `highlight`. Der Katalog wird als `*.ai-catalog.json` gecacht.
- **Die erkannten Tonarten fließen nicht in `draft.Sections` ein.** Der Musikschutz greift in `AiDirectorEngine` nur für manuell als `music` markierte Abschnitte (`AiDirectorEngine.cs:293`). Bei Kürzungs-Presets oder einer Zielzeit kann die KI deshalb ungeschützte Musik entfernen.
- Die Szenen sind auf der Zeitleiste nicht sichtbar. Der Benutzer kann sie weder prüfen noch korrigieren.
- `MediaSignalAnalysis` liegt nur im Speicher (`_cachedAnalysis`) und wird nach jedem Neustart neu berechnet.
- Kandidatensegmente richten sich nach dem Tempo des Presets. Sie liegen nicht zwingend auf erkannten Szenen- oder Tongrenzen.

## Zielbild und Stand (2026-12-15)

Der automatische Schnitt muss für jedes Ereignis funktionieren (Konzert, Urlaub, Geburtstag …), gekürzt und ungekürzt. Kameras können sich bewegen; ein Gesicht ist mal zu sehen, mal nicht. Deshalb keine festen Kamerarollen und keine manuellen Einstellungen pro Projekt, sondern Werte pro Kamera und Moment.

Erledigt:
- Sprache (Gedicht, Rede, Ansage) wird aus Silbenrhythmus und Pausen erkannt (`SpeechFeature`). Echtes Konzert: Lieder 0,00–0,11, Gedichte 0,58–0,81.
- Signalanalyse wird gespeichert (Ticket 20). Regie und Szenenanalyse wählen automatisch ein Modell ohne Thinking.

Befund: Sprachmodelle (qwen3-vl:8b, gemma3:12b) beurteilen nicht verlässlich, ob eine Kamera das Gesicht frontal zeigt (Fuji im Profil wurde meist als frontal eingestuft).

Plan:
- [x] Lokale Gesichtserkennung (YuNet über ONNX Runtime) in der Signalanalyse: pro Kamera und Abtastbild ein Gesichtswert 0..1 (Größe, Sicherheit, Frontalität aus den Gesichtspunkten).
- [x] Kamerawahl im Smart-Schnitt und in der KI-Regie nutzt den Gesichtswert: bei Sprache stark, sonst als Zusatz zur Bildqualität. Wechselt das Gesicht in einer Kamera, folgt der Schnitt.
- [x] Die Gesichtsprüfung per Sprachmodell entfällt; das Modell bleibt für Bedeutung und Höhepunkte zuständig.
- [x] Tests: Frontalität aus Gesichtspunkten, Dekodierung der Modellausgabe, Kamerawahl bei wechselndem Gesicht; Gegenprobe mit dem echten Konzert.

Gegenprobe echtes Konzert (2026-12-15): Gesichtswert während der Gedichte Fuji (Profil) 0,00–0,14, Canon und Handy 0,31–0,93. Smart-Schnitt und KI-Regie zeigen die Fuji in Gedichten nur noch, wo sie als einzige Kamera aufnimmt (0:00–0:10) oder im Übergang zum nächsten Lied, wenn niemand mehr frontal zu sehen ist. Die Analyse dauert mit Gesichtserkennung 29,7 statt 14,7 min (Medien auf Netzlaufwerk); danach ist sie gespeichert. Ein Test mit einem echten Gesichtsfoto fehlt (kein Fixture im Repo).

## Abnahme

- [ ] Nach der Analyse schlägt die App eine Abschnittsmarkierung vor (Musik, Ansage, Applaus, Pause). Der Benutzer übernimmt sie per Klick. Übernommene Musik ist danach wie jede manuelle Markierung geschützt.
- [ ] Szenen und Abschnittsvorschläge erscheinen als eigene Spur auf der Zeitleiste, mit Grund der Grenze und vorgeschlagener Kamera als Tooltip. Der Benutzer kann eine Grenze verschieben, eine Szene umetikettieren und einen Vorschlag verwerfen.
- [ ] Automatische Kameraschnitte und Kürzungen liegen auf Szenen- oder Tongrenzen. Ausnahme: lange Szenen, die das Tempo des Presets zusätzlich unterteilt. Kürzungen schneiden nie in erkannte oder markierte Musik.
- [ ] Die Signalanalyse wird pro Synchronisationsstand gecacht (wie der Katalog) und nach einem Neustart wiederverwendet.
- [ ] Ohne Ollama läuft die Szenenerkennung allein aus Ton und Bild. Die KI ergänzt nur Kamerawahl und Bewertung.
- [ ] Tests mit einem synthetischen Konzert (Ton für Musik, Applaus und Sprache, bekannte Bildwechsel) prüfen die erkannten Grenzen innerhalb einer Toleranz von ±0,5 s, den automatischen Musikschutz bei einem Kürzungs-Preset und die Wiederverwendung des Caches.
