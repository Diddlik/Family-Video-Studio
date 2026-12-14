# 06 · Geprüfte Schnittfassung offline exportieren

Status: resolved
Blocked by: [05](./05-schnittentwurf.md)

- [Spezifikation](../spec.md)

Die freigegebene Schnittfassung kann lokal als MP4 ausgegeben und später weiterbearbeitet werden.

## Abnahme

- [x] Freigabe an die konkrete Schnittfassung binden und nach jeder Änderung erneut verlangen.
- [x] Standardexport bei Quelllücken während der Musik sperren und eine ausdrücklich unvollständige Fassung mit dokumentierter Lücke erlauben.
- [x] MP4 aus den Originalen rendern und den vollständigen Ablauf mit synthetischem Konzert offline prüfen.

## Nachweis

- Die HTTP-Tests prüfen die Freigabe zur aktuellen Vorschau, die neue Freigabe nach Schnittänderungen, die Ablehnung geänderter Originale, separate Ausgabedateien, Wiederöffnen und bearbeitbare Projektzustände. Der Standardexport lehnt verbleibende Quelllücken ab. Der ausdrücklich unvollständige Export speichert bekannte Lücken mit Original- und Ausgabezeit. Bei unbekanntem Timeline-Ende bleiben beide Exportarten gesperrt.
- Im synthetischen Testkonzert bleiben beide Musikstücke nach dem Kürzen des getrennten Applausabschnitts in Originalreihenfolge vollständig erhalten. FFmpeg dekodiert und prüft Bildfarbe und Master-Ton in jedem der 125 Ausgabeframes, einschließlich Kameraschnitten und Tonmarken. SHA-256 bestätigt unveränderte Originale.
- Im vollständigen synthetischen Ablauf lässt der Test nur Loopback-Verbindungen aus dem Python-Studioprozess zu. FFmpeg liest lokale Dateien und verwendet für die Medieninputs die Dateiprotokoll-Whitelist. Der Windows-Netzwerkadapter blieb aktiv. Die zusätzliche Sichtprüfung im Browser scheiterte am isolierten Brave-Start und am fehlenden Browserzugang. Die automatische Freigabeprüfung lehnte die Übernahme des privaten Brave-Fensters ab.
- Die vollständige Testsuite war mit 25 Tests grün. Schnitt, Rendering und Speicherverhalten sind im [README](../../../README.md#finalexport) dokumentiert.

Im Review wurde am HTTP-Einstieg geprüft, dass bekannte Überhänge im Entwurf und im Export bleiben. Ausgabelücken beginnen bei Frame 0 der MP4. Solange Ersatzton aussteht, ist nur die ausdrücklich unvollständig freigegebene Fassung exportierbar. Nach Bestätigung beider Ersatzabschnitte hat die vollständige synthetische MP4 alle 200 Frames.
