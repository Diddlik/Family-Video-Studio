# 04 · Synchronisation und Master-Ton prüfen

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)

Der Nutzer kann die automatische Audioausrichtung und den Master-Ton im Projekt prüfen und korrigieren.

## Abnahme

- [x] Audio-Offsets und Drift aus mehreren Ankern ermitteln, unsichere Stellen markieren und manuelle Synchronpunkte übernehmen.
- [x] Eine bevorzugte Tonquelle und synchrone Ersatzabschnitte vorschlagen und Tonwechsel ausdrücklich bestätigen lassen.

## Ergebnis

Das lokale Studio speichert die Synchronisation mit Zeitabbildung, Bildabdeckung und Master-Ton. Es schlägt die bevorzugte Tonquelle nach zusammenhängender Abdeckung vor. Die ausgewählte Aufnahme und ihr gewählter Tonstream bleiben maßgeblich. Eine unvollständige Tonabdeckung zeigt offene Lücken und Ersatzkandidaten. Bestätigte Abschnitte werden mit ihrer Stream-Kennung gespeichert.

Sechs zusätzliche HTTP-Tests mit synthetischen FFmpeg-Medien prüfen bekannte Offsets und Drift, unsichere Treffer, gespeicherte manuelle Synchronpunkte, leere Projekte, fehlende Tonspuren, Ersatzfreigabe und ungültig gewordene Vorschläge. In Brave wurden die Auswahl der Zeitbasis, die Tonlücke von 7 bis 10 Sekunden, Bestätigung und Wiederöffnen sowie die manuelle Korrektur mit erneuter Ersatzprüfung am synthetischen Konzert verifiziert.

Die Review-Tests prüfen zusätzlich sicher zugeordnete Überhänge vor und nach der bevorzugten Aufnahme. Die Projektzeit bleibt dabei am bisherigen Nullpunkt und der Ersatzton bleibt bis zur Bestätigung offen. Unveränderte defekte Alternativen ermöglichen den Rückgriff auf verfügbare Perspektiven. Eine geänderte oder neu erschienene Datei erfordert eine neue Synchronisation.
