# 26 · Übergänge: fünf Standards, Projektregel und Ausnahmen

Status: resolved
Blocked by: [23](23-textspur-titel.md)

## Abnahme

- [x] Übergänge Überblenden, Schwarzblende, Weißblende, Wischen, Schieben (Richtung wählbar); Dauer einstellbar, Standard 0,5 s; kürzer, wenn ein Clip zu kurz ist.
- [x] Kamerawechsel: nur Bild, mittig auf dem Schnitt. Kürzungen: Bild und Ton gemeinsam (Ton als weiche Kreuzblende), Material von den Rändern der Kürzung.
- [x] Projektregel getrennt für Kamerawechsel und Kürzungen, gilt auch für neue Smart-/KI-Schnitte.
- [x] Ausnahmen per Rechtsklick auf eine Schnittstelle; „Auf Auswahl anwenden“ für einen markierten Bereich. Beim Neuerzeugen fallen Ausnahmen an nicht mehr vorhandenen Stellen weg.
- [x] Zeitleiste zeigt Übergänge; Live-Monitor schneidet hart; „Übergang ansehen“ rendert ein kurzes Stück mit ffmpeg.
- [x] Export mit ffmpeg (`xfade`/`acrossfade`), Freigabe hängt am Digest, Tests.

## Ergebnis

- Core: `TransitionSpec` (harter Schnitt, Überblenden, Schwarzblende, Weißblende, Wischen und Schieben mit Richtung; 0,1–5 s, Standard 0,5 s), `TransitionSettings` mit Regel für Kamerawechsel, Regel für Kürzungen und Ausnahmen je Schnittstelle (`DraftDocument.Transitions`, im Digest nur wenn vorhanden). `SetTransitions` prüft die Werte; Ausnahmen an Stellen, die es nicht mehr gibt, fallen bei jeder Änderung weg. Smart- und KI-Schnitt übernehmen die Regel (Kopie des Entwurfs), Neu-Synchronisieren auch. Rückgängig über `DraftSnapshot`.
- `TransitionPlanner`: findet Schnittstellen (Kamerawechsel, Kürzung; gleiche Kamera ohne Lücke ist keine), wählt Ausnahme oder Regel und kürzt den Übergang, wenn ein Clip zu kurz ist oder eine Kamera über den Schnitt hinaus kein Bild (bei Kürzungen: keinen Ton) hat. Zerlegt Bild und Ton in Stücke; der Film bleibt gleich lang.
- Export: Clips und Übergänge werden als Stücke gerechnet; Übergänge mit `xfade` aus zwei Quellen (Kamerawechsel mittig, Kürzung mit Material von den Rändern), bei Kürzungen der Ton mit `acrossfade`. Titel und Karten über dem Film gelten auch in Übergängen.
- „Übergang ansehen“: `RenderTransitionPreviewAsync` rechnet 2 s vor bis 2 s nach der Schnittstelle in 640×360 mit Ton und öffnet die Datei im Videoplayer des Systems. Der Live-Monitor schneidet hart.
- Desktop: Knopf „Übergänge …“ (Regeln, Ausnahmen entfernen). Rechtsklick auf die Zeitleiste: aktueller Übergang der nächsten Schnittstelle (mit Hinweis, wenn gekürzt oder nicht möglich), „Übergang hier“, „Dauer hier“, „Übergang ansehen …“ und „Auf Auswahl anwenden“. Die PGM-Spur zeigt Übergänge (weiß: Regel, gelb: Ausnahme).
- Tests: 6 neue (Planung mit Kürzen und Wegfall alter Ausnahmen, fehlendes Kamerabild, Überblenden/Schwarz/Weiß per Pixelprüfung, Wischen und Schieben an Kürzung und Kamerawechsel mit Ton und Länge, Vorschau). 179 Tests grün, Build ohne Warnungen, App startet. Mit echtem Material im Speicher geprüft (Überblendung zwischen zwei Kameras), Ausgabe gelöscht.
- Nicht geprüft: Bedienung von Dialog und Menü in der laufenden App.
