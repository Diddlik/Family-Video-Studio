# 09 · Browser-Studio und Windows-Desktop vergleichen

Status: resolved
Blocked by: Keine

Entscheiden, ob das lokale Browser-Studio für die nächste Ausbaustufe geeignet ist oder eine Windows-Desktop-Oberfläche den Workflow besser unterstützt.

## Abnahme

- [x] Browser und Desktop anhand der visuellen Zeitleiste, flüssiger Multicam-Vorschau, Live-Helligkeitskorrektur, Dateiauswahl und UNC-Zugriff vergleichen.
- [x] Aufwand für Umsetzung, Betrieb und Updates sowie die Wiederverwendung des bestehenden Python-/FFmpeg-Backends bewerten.
- [x] Die Entscheidung und ihre Folgen für die nächsten Tickets in einem ADR dokumentieren.

## Ergebnis

Die Bewertung und Architekturentscheidung sind in [ADR 0001](../../../docs/adr/0001-lokales-browser-studio.md) festgehalten.

Family Video Studio bleibt für die nächste Ausbaustufe beim lokalen Browser-Studio auf Basis des bestehenden Python-/FFmpeg-Backends. Visuelle Zeitleiste (Canvas/DOM + lokale Thumbnails/Proxies) und Live-Helligkeitskorrektur (Browser-Filter kalibriert auf FFmpeg) sind im Browser mit deutlich geringerem Aufwand und voller Wiederverwendung aller Module und Tests umsetzbar. Der Hauptengpass für flüssige Vorschauen liegt nicht in der Browser-UI, sondern im vollständigen Neurendern aus den Originalen, was über lokale Proxies gelöst wird. Der einzige klare Desktop-Vorteil (Windows-Dateidialog/UNC-Komfort) lässt sich im Bestand gezielt abmildern, ohne die UI-Plattform zu wechseln.

## Comments

**2026-12-14.** Die Entscheidung für das Browser-Studio ist durch [ADR 0002](../../../docs/adr/0002-windows-desktop-avalonia-libmpv.md) abgelöst. Die Bedienoberfläche ist die native Desktop-App ([Ticket 10](10-windows-desktop-avalonia.md)).
