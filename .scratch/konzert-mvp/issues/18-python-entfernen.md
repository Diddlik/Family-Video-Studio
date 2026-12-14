# 18 · Python-Vorläufer entfernen

Status: ready-for-agent
Blocked by: [15](15-exportfreigabe-desktop.md), [16](16-validator-desktop.md), [17](17-synchronisation-desktop.md)

- [ADR 0002](../../../docs/adr/0002-windows-desktop-avalonia-libmpv.md) (Folgen: Python bleibt, bis Projektanlage und Synchronisation nativ abgedeckt sind)

Die Desktop-App ist die einzige Bedienoberfläche. Das Python-CLI-/Browser-Studio wird entfernt, sobald die Desktop-App seine fachlichen Regeln abdeckt.

## Vorher

- Den aktuellen Stand committen. Tickets 07–10 und `desktop/` sind bisher in keinem Commit, `main` hat keine Commits. Die alte Historie liegt in `.git-mvp` (`integration/konzert-mvp`).
- Der Benutzer bestätigt das Löschen.

## Abnahme

- [ ] `family_video_studio/`, `tests/test_*.py` und `requirements.txt` sind entfernt. `.gitignore` ist bereinigt.
- [ ] README beschreibt nur noch die Desktop-App. `SPEC.md` nennt C#/.NET als Plattform. ADR 0002 ist um den Abschluss ergänzt.
- [ ] Bestehende, mit Python angelegte Projekte öffnen sich in der Desktop-App. Ein Test mit einer Python-Projektdatei als Fixture prüft das.
- [ ] `dotnet build` und `dotnet test` sind grün.
