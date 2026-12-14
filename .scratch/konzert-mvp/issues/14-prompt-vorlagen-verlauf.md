# 14 · Regie-Prompts als Vorlage speichern und Verlauf

Status: ready-for-agent
Blocked by: Keine

- [Spezifikation](../spec.md) (User Story 14)

Bewährte Regie-Prompts sollen wiederverwendbar sein. Frühere Prompts sollen mit ihrem Ergebnis nachvollziehbar bleiben.

## Ist-Stand (Review 2026-12-14)

`DirectorPromptBox` in `MainWindow.axaml` ist ein freies Textfeld. Der Prompt wird weder gespeichert noch einem Schnittentwurf zugeordnet.

## Abnahme

- [ ] **Vorlagen:** Den aktuellen Prompt unter einem Namen als Vorlage speichern, umbenennen, überschreiben und löschen. Vorlagen gelten projektübergreifend und liegen lokal unter `%LOCALAPPDATA%\Family Video Studio` (oder `--projects-dir`). Eine Auswahlliste über dem Prompt-Feld fügt eine Vorlage ein. Die Vorlage kann Preset und Zielzeit mitspeichern.
- [ ] **Verlauf:** Jede ausgeführte KI-Regie wird pro Projekt mit Zeitpunkt, Prompt, Preset, Zielzeit, Modell und Kurzergebnis gespeichert (Anzahl Einstellungen, Dauer, Zusammenfassung aus `AiDirectorResult`). Die Liste ist neueste zuerst und auf 50 Einträge begrenzt.
- [ ] Ein Verlaufseintrag lässt sich wieder in das Prompt-Feld laden oder direkt als Vorlage speichern. Ob ein Eintrag zum aktuellen Schnittentwurf gehört, zeigt ein Vergleich mit `draft.Digest`.
- [ ] Prompts und Verlauf bleiben lokal (Datenschutz laut SPEC). Das Projektformat bleibt abwärtskompatibel: Ältere Projekte ohne Verlauf öffnen sich ohne Fehler.
- [ ] Tests prüfen Speichern, Laden und Löschen von Vorlagen, die Begrenzung des Verlaufs, das Öffnen älterer Projekte und die Zuordnung zum Digest.
