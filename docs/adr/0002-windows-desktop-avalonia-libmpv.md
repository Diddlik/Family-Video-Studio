# ADR 0002: Native Windows-Desktop-App mit C# / .NET, Avalonia UI und `libmpv`

- **Status:** Akzeptiert (löst [ADR 0001](0001-lokales-browser-studio.md) ab; umgesetzt ab [Ticket 10](../../.scratch/konzert-mvp/issues/10-windows-desktop-avalonia.md))
- **Datum:** 2026-12-13
- **Kontext:** Praxistest des lokalen Browser-Studios mit realem Konzertmaterial zeigte unzureichende Reaktionsgeschwindigkeit bei Wiedergabe, Scrubbing und visuellem Schnitt.

## Kontext

In [ADR 0001](0001-lokales-browser-studio.md) wurde das lokale Browser-Studio gewählt und ausdrücklich festgelegt, die Entscheidung neu zu bewerten, sobald der Browser-Medienstack im Alltag nicht ausreicht.

Im realen Einsatz traten genau diese Grenzen ein:

- Der Browser kann originale **Quelldateien** (MOV, MP4, HEVC, MPG, PCM) auf der lokalen Festplatte oder UNC-Freigabe nicht direkt frame-genau über **Schnittentwürfe** hinweg dekodieren.
- Vorschau, Einzelbilder und Ausschnitte mussten daher fortlaufend über FFmpeg-Subprozesse transkodiert werden, was bei realem Konzertmaterial zu spürbaren Wartezeiten und träger Bedienung führte.
- Gewünscht ist eine schlanke, moderne native Windows-App ohne Python-Paketverwaltung im Betrieb.

## Entscheidung

**Family Video Studio wechselt für die Bedienoberfläche und den lokalen Schnitt-Workflow auf eine native Windows-Desktop-App in C# / .NET mit Avalonia UI und eingebettetem `libmpv`.**

Leitplanken:

1. **Direkte GPU-Wiedergabe ohne Vorab-Rendern:** `libmpv` wird über `NativeControlHost` (Windows-`HWND`) direkt ins Avalonia-Fenster eingebettet und nutzt Hardware-Dekodierung auf der lokalen GPU (`d3d11va` / RTX 3090 Ti). Der **Schnittentwurf** (Kameraschnitte, Kürzungen und durchgehender **Master-Ton**) wird über virtuelle `mpv`-EDL-Dateien (`# mpv EDL v0`) direkt aus den unveränderten **Quelldateien** abgespielt.
2. **Echtzeit-Helligkeitsausgleich auf der GPU:** Pro **Aufnahme** gespeicherte Helligkeitswerte werden bei der Wiedergabe direkt über `libmpv` angepasst, ohne Clips neu zu rendern; der **Finalexport** übernimmt dieselbe Korrektur reproduzierbar per FFmpeg (`colorchannelmixer`).
3. **Moderne Studio-UI & 60-fps-Zeitleiste:** Avalonia UI bietet ein dunkles, modernes Studio-Interface (Premiere-orientiert) mit einer eigenen GPU-gezeichneten Zeitleiste (Skia), nativen Windows-Dateidialogen (inkl. UNC/Netzwerkumgebung) und direkter Tastaturbedienung (`Leertaste`, `←`/`→`, `Entf`, `Strg+Z`).
4. **Kompatibles Projektformat & schrittweise Ablösung von Python:** Die Desktop-App liest und schreibt exakt dasselbe lokale JSON-Projektformat unter `%LOCALAPPDATA%\Family Video Studio\Projekte` (inkl. **Konzertprofil**-Validator, `draft["digest"]`, **Exportfreigabe** und unveränderter **Quelldateien**). Bestehende Projekte bleiben direkt weiter nutzbar; Analyse/Synchronisation und Finalexport werden schrittweise vollständig nativ in C# / FFmpeg bereitgestellt, sodass im Regelbetrieb keine Python-Laufzeit mehr erforderlich ist.

## Betrachtete Alternativen

- **Python + PySide6 + `libmpv`:** Sehr hohe direkte Code-Wiederverwendung, aber abgelehnt wegen Python-Paket-/Laufzeit-Overhead im Desktop-Betrieb.
- **WinUI 3 (Windows App SDK) + `libmpv`:** Natives Windows-11-Fluent-Design, aber schwerfälligeres SDK-/Packaging-Setup gegenüber Avalonia + Skia.
- **Rust (Slint / iced / egui) + `libmpv`:** Sehr kleine Binary, aber deutlich höherer UI/UX-Aufwand für komplexe Editor-Oberflächen.
- **WebView2 / Tauri:** Löst den Browser-Medienengpass nicht, weil weiterhin keine direkte native GPU-EDL-Dekodierung stattfindet.

## Folgen

- [ADR 0001](0001-lokales-browser-studio.md) wird auf **Abgelöst durch ADR 0002** gesetzt.
- Die Desktop-App entsteht unter `desktop/` als eigenständige .NET-8-Solution (`FamilyVideoStudio.Desktop` + `FamilyVideoStudio.Core` + Unit-Tests).
- [Ticket 10](../../.scratch/konzert-mvp/issues/10-windows-desktop-avalonia.md) setzt zunächst den nativen Schnitt-Monitor mit `libmpv`-EDL-Wiedergabe, Skia-Zeitleiste (Anfang/Ende/Mitte schneiden, Undo, Musikschutz), Live-Helligkeitsausgleich und FFmpeg-Finalexport für bestehende Projekte um.
- ~~Das bisherige Python-CLI-/Browser-Studio bleibt vorerst im Repository erhalten, bis auch Projektanlage und Audio-Synchronisation vollständig nativ in der Desktop-App abgedeckt sind.~~ Erledigt: Mit dem Abschluss (siehe unten, Ticket 18) ist das Python-Studio entfernt.

## Abschluss (2026-12-14)

Die Desktop-App deckt die fachlichen Regeln des Vorläufers ab: Exportfreigabe ([Ticket 15](../../.scratch/konzert-mvp/issues/15-exportfreigabe-desktop.md)), Konzertprofil-Validator ([Ticket 16](../../.scratch/konzert-mvp/issues/16-validator-desktop.md)) sowie manuelle Synchronpunkte und Ersatzton ([Ticket 17](../../.scratch/konzert-mvp/issues/17-synchronisation-desktop.md)). Mit [Ticket 18](../../.scratch/konzert-mvp/issues/18-python-entfernen.md) sind das Python-CLI-/Browser-Studio, seine Tests und `requirements.txt` aus dem Repository entfernt. Zur Laufzeit ist keine Python-Umgebung mehr nötig.

Mit Python angelegte Projekte öffnen sich weiter, und beim Speichern bleiben alle Felder erhalten. Ihre Digests und Dateikennungen sind anders berechnet. Deshalb melden Vorschau, Freigabe und Export „Projekt aus älterer Version: bitte neu synchronisieren.“ Nach einer Synchronisation in der Desktop-App ist das Projekt voll nutzbar. Ein Test mit einer vom Python-Code erzeugten Projektdatei (`desktop/FamilyVideoStudio.Tests/Fixtures/python-konzertprojekt.json`) sichert das ab.
