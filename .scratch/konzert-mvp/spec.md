# Konzert-MVP

Die maßgebliche Spezifikation steht in [SPEC.md](../../SPEC.md). Die Bedienoberfläche ist seit [ADR 0002](../../docs/adr/0002-windows-desktop-avalonia-libmpv.md) die native Windows-Desktop-App unter `desktop/`. Das Python-CLI-/Browser-Studio war ein Vorläufer und ist mit [Ticket 18](issues/18-python-entfernen.md) entfernt.

## Abgeschlossen im Python-Vorläufer (historisch)

Diese Tickets wurden im inzwischen entfernten Python-CLI-/Browser-Studio umgesetzt. Ihre Verweise auf Python-Dateien, Befehle und Browser-Bedienelemente sind historisch. Die fachlichen Regeln gelten weiter und sind mit den Tickets 15–17 in der Desktop-App umgesetzt.

- [01 · CLI-Prototyp mit synthetischen Aufnahmen](issues/01-cli-prototyp.md)
- [02 · CLI-Abnahme am realen Konzert](issues/02-reale-abnahme.md)
- [03 · Lokales Konzertprojekt im Browser](issues/03-lokales-projekt.md)
- [04 · Synchronisation und Master-Ton prüfen](issues/04-synchronisation-master-ton.md)
- [05 · Schnittentwurf erzeugen und bearbeiten](issues/05-schnittentwurf.md)
- [06 · Geprüfte Schnittfassung offline exportieren](issues/06-export.md)
- [07 · Aufnahmen auf einer visuellen Zeitleiste schneiden](issues/07-visueller-schnitt.md)
- [08 · Helligkeit zwischen Aufnahmen angleichen](issues/08-helligkeitsausgleich.md)
- [09 · Browser-Studio und Windows-Desktop vergleichen](issues/09-technologieentscheidung.md) (abgelöst durch ADR 0002)

## Desktop-App

- [10 · Windows-Desktop-App mit Avalonia UI und `libmpv`](issues/10-windows-desktop-avalonia.md)

- [15 · Exportfreigabe in der Desktop-App](issues/15-exportfreigabe-desktop.md)
- [16 · Vollständiger Konzertprofil-Validator in C#](issues/16-validator-desktop.md)
- [17 · Manuelle Synchronpunkte und Ersatzton in der Desktop-App](issues/17-synchronisation-desktop.md)
- [18 · Python-Vorläufer entfernen](issues/18-python-entfernen.md)
- [12 · Kameraperspektive auf der Zeitleiste schnell tauschen](issues/12-kamerawechsel-zeitleiste.md)
- [13 · Zeitleiste: Bedienung und Leistung](issues/13-zeitleiste-ui-ux.md)
- [19 · Audio-Synchronisation auf das Niveau des Python-Vorläufers bringen](issues/19-audio-sync-qualitaet.md)
- [20 · Signal-Analyse zwischenspeichern](issues/20-signalanalyse-zwischenspeichern.md)
- [21 · Erweiterter Export: Auflösung, Codec, Qualität](issues/21-export-einstellungen.md)
- [22 · Speichern unter, Versionen und gesperrte App beim Export](issues/22-versionen-speichern-unter.md)
- [23 · Textspur mit Titeln und Live-Vorschau](issues/23-textspur-titel.md)
- [24 · Keyframes für Titel und Fenster „Platzieren“](issues/24-keyframes-platzieren.md)
- [25 · Titelkarten am Anfang und Ende, MP4-Vorschaubild](issues/25-titelkarten-cover.md)
- [26 · Übergänge: fünf Standards, Projektregel und Ausnahmen](issues/26-uebergaenge.md)
- [11 · KI-Szenenerkennung als Grundlage für den automatischen Schnitt](issues/11-ki-szenenerkennung.md)
- [14 · Regie-Prompts als Vorlage speichern und Verlauf](issues/14-prompt-vorlagen-verlauf.md)
- [27 · Kamerawechsel bei neuer Synchronisation erhalten](issues/27-kamerawechsel-resync.md)
- [32 · Separate Tonspuren hinzufügen](issues/32-separate-tonspuren.md)
- [28 · Monitor bei kleinem Fenster nicht quetschen](issues/28-monitor-kleines-fenster.md)
- [31 · Kleinigkeiten: Grafikkarten-Hinweis und Testwarnung](issues/31-aufraeumen-export-hinweis.md)
- [33 · Urlaubs-Highlights aus langem Material (ca. 1 h → 5–10 min)](issues/33-urlaub-highlights-langes-material.md)

## Verworfen

- [30 · Gesichtserkennung mit echtem Foto testen](issues/30-gesichtstest-echtes-foto.md) (wontfix)

## Offen, nach Priorität

- [29 · Neue Bedienung in der laufenden App prüfen](issues/29-ui-pruefung-von-hand.md) (ready-for-human)

