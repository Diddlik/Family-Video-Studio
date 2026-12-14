# 08 · Helligkeit zwischen Aufnahmen angleichen

Status: resolved
Blocked by: Keine

Unterschiedlich helle Kameraperspektiven visuell angleichen. Die Helligkeit pro Aufnahme einstellen und den Effekt beim Perspektivwechsel in der Vorschau prüfen.

## Abnahme

- [x] Anpassung pro Aufnahme mit sichtbarer Vorher-Nachher-Vorschau und Rücksetzfunktion.
- [x] Vorschau und Export übernehmen die gespeicherte Korrektur. Die Quelldateien bleiben unverändert.

## Ergebnis

Der Schnittentwurf speichert Helligkeitskorrekturen pro Aufnahme in `draft["brightness"]` (−50 % bis +100 %, kanonisch ohne Nullwerte) und bezieht sie in `draft["digest"]` ein. Änderungen verlangen wie gewohnt eine neue Vorschau und Exportfreigabe; beim Neu-Vorschlagen des Bildschnitts bleiben die gespeicherten Helligkeitswerte erhalten.

Im Browser-Studio (`web/brightness.js`, eingebunden als ES-Modul über `web/studio.js`) bietet **Helligkeit zwischen Aufnahmen angleichen** pro Aufnahme Regler, Zahleneingabe, Einzel- und Gesamt-Rücksetzung sowie einen direkten Vorher-Nachher-Bildvergleich über `GET /api/projects/<id>/recording-frame/<recording_id>`. In der Videovorschau wirkt die Helligkeitskorrektur live pro aktiver Perspektive inklusive Umschalter **Nachher (korrigiert)** / **Vorher (Original)** und Direkt-Sprüngen zu Perspektivwechseln.

Im Renderer (`concert_render.py`) wenden Vorschau und Finalexport denselben kalibrierten RGB-Multiplikator (`colorchannelmixer`) an wie der Browser-Filter. Alle 33 Tests (inkl. neuem Integrationstest mit FFmpeg-Pixelprüfung für Vorschau und Finalexport, Persistenz nach Neustart, Teil-/Gesamt-Reset, Validierung und SHA-256-Nachweis unveränderter Originale) sowie die JS-Modulprüfungen sind grün.
