# 27 · Kamerawechsel bei neuer Synchronisation erhalten

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)

Nach einer neuen Synchronisation (Synchronpunkt, Tonquelle, Tonstream, „Neu synchronisieren“) plante `ConcertDraftEngine.CarryOver` das Bild komplett neu. Alle Kamerawechsel gingen verloren, von Hand gemachte ebenso wie die aus Smart-Schnitt und KI-Regie, dazu alle Teilungen.

## Abnahme

- [x] Die gewählte Kamera bleibt für jeden Moment erhalten, an dem sie in der neuen Synchronisation noch sicheres Bild hat. Clipgrenzen und Teilungen bleiben.
- [x] Wo die Kamera kein sicheres Bild mehr hat, und wo vorher kein Bild war, gilt die neue Planung. Der Benutzer erfährt in der Liste der verworfenen Punkte, welche Kamera wo betroffen ist.
- [x] Test: unveränderte Abdeckung ergibt denselben Bildplan; verkürzte Abdeckung plant nur den fehlenden Teil neu und meldet ihn. Der Test schlägt ohne die Korrektur fehl.

## Ergebnis (2026-12-20)

`CarryVideo` in `ConcertDraftEngine` übernimmt die bisherigen Clips. Bevorzugt wird dieselbe Quelldatei, sonst eine andere Datei derselben Kamera. Nur Lücken füllt `PlanVideo`. Test: `Resync_KeepsCameraSwitches_AndReplansOnlyWherePictureIsGone`.
