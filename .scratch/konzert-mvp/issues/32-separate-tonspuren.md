# 32 · Separate Tonspuren hinzufügen

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)
- [Ticket 17](17-synchronisation-desktop.md) (Master-Ton und Ersatzton)

Der Benutzer möchte zusätzliche Tonspuren ins Projekt holen, zum Beispiel einen externen Rekorder, ein Ansteckmikrofon, Hintergrundmusik oder einen gesprochenen Kommentar.

## Entscheidungen (2026-12-20)

1. Beide Arten: synchroner Ton (Rekorder, Mikrofon) und freie Spuren (Musik, Kommentar).
2. Synchroner Ton wird automatisch über den Ton ausgerichtet, mit Synchronpunkten als Korrektur.
3. Synchroner Ton kann als Master-Ton gewählt werden.
4. Keine künstlichen Änderungen: keine automatische Lautstärke, kein Absenken unter Sprache.
5. Synchroner Ton wird mitgekürzt. Freie Musik läuft durch Kürzungen hindurch und wird am Filmende ausgeblendet.
6. Export: alles in eine Stereospur gemischt.
7. Höchstens 2 freie Spuren.

## Umsetzung

- Die Punkte 1 bis 3 für synchronen Ton gab es schon: Eine Tondatei (WAV, M4A, MP3) lässt sich als eigene Aufnahme anlegen, wird automatisch ausgerichtet, nimmt Synchronpunkte an und kann im Feld „Master“ gewählt werden. Sie wird wie der Master-Ton mitgekürzt.
- Neu sind die freien Spuren (`AudioTrack`, `draft.audio_tracks`, `AudioTrackPlanner`):
  - Eine Spur beginnt an einem Konzert-Bild, wie ein Titel. Wird davor etwas gekürzt, wandert sie mit. Beginnt sie in einer Kürzung, setzt sie dort ein, wo der Film weitergeht.
  - Ab dort läuft sie ungeschnitten. Ist der Film vorher zu Ende, wird sie über die letzten 3 s ausgeblendet. Eine Titelkarte, die allein steht, verschiebt sie mit.
  - Gemischt wird in Originallautstärke (`amix` mit `normalize=0`).
  - Jede Änderung zieht die Freigabe zurück und lässt sich rückgängig machen. Bei neuer Synchronisation bleiben die Spuren erhalten.
- Bedienung: Knopf „Tonspuren …“ (hinzufügen, Name, Beginn in Sekunden oder an der Abspielposition, Stumm, Entfernen). In der Zeitleiste hat jede Spur eine eigene Zeile M1 oder M2 unter A1.
- Vorschau: Die Spuren sind in der Vorschau mit Kürzungen zu hören (mpv `lavfi-complex`), ohne die Ausblendung am Ende. In der Ansicht des ganzen Konzerts sind sie nicht zu hören.

## Abnahme

- [x] Eine Tondatei (WAV, MP3, M4A, FLAC) oder die Tonspur einer Videodatei lässt sich als eigene Spur hinzufügen und wieder entfernen.
- [x] Jede Spur erscheint als eigene Zeile auf der Zeitleiste, mit Name und Stumm. Eine Wellenform gibt es nicht; eine Lautstärke gibt es nach Entscheidung 4 nicht.
- [x] Vorschau und Export geben die Spuren gemischt mit dem Master-Ton wieder, ohne Versatz. Geprüft: Export per Test, Vorschau mit derselben libmpv auch nach einem Sprung im Film.
- [x] Ältere Projekte ohne zusätzliche Spuren öffnen sich unverändert, und ihr Digest bleibt gleich. Originaldateien werden nur gelesen.
- [x] Tests mit synthetischen Tondateien prüfen Platzierung, Mischung im Export und das Öffnen älterer Projekte (`AudioTrackTests`).
- [ ] Von Hand in der laufenden App durchklicken (Ticket 29).
