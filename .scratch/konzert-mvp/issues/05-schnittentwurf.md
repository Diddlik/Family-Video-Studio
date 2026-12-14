# 05 · Schnittentwurf erzeugen und bearbeiten

Status: resolved
Blocked by: [04](./04-synchronisation-master-ton.md)

- [Spezifikation](../spec.md)

Die lokale Regie erzeugt einen bearbeitbaren Konzertentwurf für die Browservorschau.

## Abnahme

- [x] Mit oder ohne Zusatzprompt sichere Perspektiven wählen und einen kontinuierlichen Master-Ton beibehalten.
- [x] Der unabhängige Validator prüft Medienreferenzen, Zeitgrenzen, Ablauf, Vollständigkeit und Master-Ton.
- [x] Vorschau abspielen, Perspektiven ändern und Ansagen, Applaus oder Pausen kürzen.
- [x] Stellen ohne sicher synchronisierte Perspektive und Quelllücken anzeigen.

## Nachweis

- HTTP-Tests prüfen die vollständige geschützte Zeitachse, sichere Perspektivwahl, unabhängigen Master-Ton, abgewiesene Regie- und Schnittwünsche, die Bearbeitung der Originalabschnitte und die Bindung der MP4 an den aktuellen Entwurf.
- FFmpeg prüft schwarz markierte Bildlücken, stumme Tonlücken und die Zeitzuordnung einer Perspektive mit Offset und Drift samt bestätigtem Ersatzton. Der HTTP-Medienpfad unterstützt Byte-Bereiche.
- In Brave unter Windows ein synthetisches Konzert angelegt und synchronisiert, einen deutschsprachigen Regiewunsch angewendet, eine Sekunde Applaus markiert und gekürzt und die viersekündige Vorschau vollständig abgespielt.
- Renderer und Validator für Ticket 06 sind im [README](../../../README.md#schnittfassung-für-den-export) dokumentiert. Die Prüfung dieses Tickets verwendete synthetische Dateien.

Die Review-Tests decken benannte Kamerabeschränkungen mit synchronisierter Ersatzperspektive, Wechselangaben in Minuten und den Erhalt älterer Vorschauen als Quelldateien anderer Projekte ab. Für die Wiedergabe liefert das Studio weiterhin nur die aktuelle Fassung.
