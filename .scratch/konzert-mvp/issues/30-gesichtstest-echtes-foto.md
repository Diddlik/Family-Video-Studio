# 30 · Gesichtserkennung mit echtem Foto testen

Status: needs-info
Blocked by: Keine

- [Spezifikation](../spec.md)
- [Ticket 11](11-ki-szenenerkennung.md)

Die Gesichtserkennung (YuNet) ist nur mit synthetischen Werten und am echten Konzert geprüft. Ein Test mit einem echten Gesichtsfoto fehlt, weil das Repo kein passendes Bild enthält.

## Offene Frage

- Welches Foto darf ins Repo? Es braucht ein frei lizenziertes Bild (frontal und im Profil) oder ein Foto, das der Benutzer dafür freigibt. Private Aufnahmen aus Projekten kommen nicht ins Repo.

## Abnahme

- [ ] Test: frontales Gesicht ergibt einen hohen Gesichtswert, Profil einen niedrigen, ein Bild ohne Gesicht 0.
