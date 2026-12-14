# 07 · Aufnahmen auf einer visuellen Zeitleiste schneiden

Status: resolved
Blocked by: Keine

Aufnahmen auf einer Zeitleiste mit Bildvorschau bearbeiten. Den Anfang oder das Ende einer Aufnahme per Ziehen kürzen oder einen ausgewählten Bereich in der Mitte herausschneiden.

## Abnahme

- [x] Kürzungen an Anfang, Ende und in der Mitte sind auf der Zeitleiste sichtbar, überprüfbar und rückgängig zu machen.
- [x] Die Wirkung ist in der Vorschau sichtbar. Vorschau und Export verwenden dieselbe Schnittfassung.
- [x] Klären, wann eine Kürzung nur die gewählte Aufnahme betrifft und wann sie den gesamten Konzertablauf kürzt. Die vorhandenen Regeln für geschützte Musik und Master-Ton berücksichtigen.

## Ergebnis

Die Schnittsemantik wurde auf Premiere-artiges Ripple-Delete festgelegt: Kürzungen an Anfang, Ende und in der Mitte entfernen den gesamten Zeitbereich synchron aus Bild und Master-Ton („einfach weg“). Perspektivwechsel bleiben über die Kamerawahl geregelt. Explizit als **Musik** markierte Abschnitte sind weiterhin gegen Kürzungen geschützt; unmarkierte Bereiche werden beim visuellen Schneiden atomar mit dem gewählten Grund (`Pause`, `Ansage` oder `Applaus`) versehen und durch denselben unabhängigen Validator geprüft.

Im Backend (`concert_draft.py`, `concert_render.py`, `studio.py`) wurden die Aktionen `cut`, `trim-edge` (`start`/`end`) und `restore-state` (exaktes Rückgängigmachen) sowie `GET /api/projects/<id>/timeline-frame/<frame>` für die Einzelbildvorschau (auch innerhalb entfernter Bereiche) ergänzt.

Im Browser-Studio (`web/timeline.js`, eingebunden in `web/studio.js`) bietet die **Visuelle Zeitleiste** einen Filmstreifen aus Originalbildern, einen Live-Bildmonitor am Abspielkopf, ziehbare Kanten-Griffe für Anfang und Ende, Aufziehen einer Mittelauswahl (plus `In`/`Out` am Abspielkopf, `Entf` zum Herausschneiden), Klick auf entfernte Bereiche zum Wiederherstellen, Zoom (`1×`/`2×`/`4×`), Synchronisation mit dem `<video>`-Player sowie **Rückgängig** (`Strg+Z`).

Alle 34 Python-Tests (inkl. neuem Integrationstest mit FFmpeg-Frame- und Farbprüfung für Anfangs-, Mittel- und Endkürzungen in Vorschau und Finalexport, Musikschutz, Kanten-Rücknahme, Undo und unveränderten Originalen) sowie die JS-Modulprüfungen sind grün.
