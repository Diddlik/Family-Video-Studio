# 14 · Regie-Prompts als Vorlage speichern und Verlauf

Status: done
Blocked by: Keine

- [Spezifikation](../spec.md) (User Story 14)

Bewährte Regie-Prompts sollen wiederverwendbar sein. Frühere Prompts sollen mit ihrem Ergebnis nachvollziehbar bleiben.

## Ist-Stand (Review 2026-12-14)

`DirectorPromptBox` in `MainWindow.axaml` ist ein freies Textfeld. Der Prompt wird weder gespeichert noch einem Schnittentwurf zugeordnet.

## Abnahme

- [x] **Vorlagen:** Den aktuellen Prompt unter einem Namen als Vorlage speichern, umbenennen, überschreiben und löschen. Vorlagen gelten projektübergreifend und liegen lokal unter `%LOCALAPPDATA%\Family Video Studio` (oder `--projects-dir`). Eine Auswahlliste über dem Prompt-Feld fügt eine Vorlage ein. Die Vorlage kann Preset und Zielzeit mitspeichern.
- [x] **Verlauf:** Jede ausgeführte KI-Regie wird pro Projekt mit Zeitpunkt, Prompt, Preset, Zielzeit, Modell und Kurzergebnis gespeichert (Anzahl Einstellungen, Dauer, Zusammenfassung aus `AiDirectorResult`). Die Liste ist neueste zuerst und auf 50 Einträge begrenzt.
- [x] Ein Verlaufseintrag lässt sich wieder in das Prompt-Feld laden oder direkt als Vorlage speichern. Ob ein Eintrag zum aktuellen Schnittentwurf gehört, zeigt ein Vergleich mit `draft.Digest`.
- [x] Prompts und Verlauf bleiben lokal (Datenschutz laut SPEC). Das Projektformat bleibt abwärtskompatibel: Ältere Projekte ohne Verlauf öffnen sich ohne Fehler.
- [x] Tests prüfen Speichern, Laden und Löschen von Vorlagen, die Begrenzung des Verlaufs, das Öffnen älterer Projekte und die Zuordnung zum Digest.

## Ergebnis (2026-12-15)

- Vorlagen (`DirectorPrompts.cs`, `PromptTemplateStore`): Datei `regie-vorlagen.json` im Projektordner (Standard `%LOCALAPPDATA%\Family Video Studio\Projekte`, sonst `--projects-dir`). Namen eindeutig ohne Rücksicht auf Groß- und Kleinschreibung, atomar geschrieben. Eine kaputte Datei ergibt eine leere Liste statt eines Fehlers.
- Über dem Prompt-Feld: Auswahlliste „Vorlage einfügen …“ (setzt Prompt, Preset und Zielzeit), Knopf „Vorlagen ▾“ (speichern, überschreiben, umbenennen, löschen) und Knopf „Verlauf“.
- Verlauf: `project.director_history`, neueste zuerst, höchstens 50, mit Zeitpunkt, Prompt, Preset, Zielzeit, Modell, Einstellungen, Filmdauer, Zusammenfassung und Digest des erzeugten Entwurfs. Im Verlaufsfenster ist der Lauf grün markiert, dessen Ergebnis der aktuelle Schnitt ist. Ein Eintrag lässt sich ins Prompt-Feld laden oder als Vorlage speichern.
- Ältere Projekte ohne Verlauf öffnen sich unverändert. Das Feld wird erst mit dem ersten Lauf geschrieben.
- Nur KI-Regie-Läufe kommen in den Verlauf, der schnelle Smart-Schnitt ohne KI nicht.
- Tests: `DirectorPromptTests` (4). Nicht geprüft: Bedienung in der laufenden App von Hand.
