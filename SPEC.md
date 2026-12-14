# Family Video Studio · Konzert-MVP

## Problemstellung

Ein Konzert wurde aus drei Perspektiven aufgenommen. Eine Aufnahme besteht aus mehreren MPG-Dateien, eine zweite aus vier längeren MOV-Dateien und eine dritte stammt vom Handy. Der Benutzer möchte daraus einen vollständigen, synchronen Konzertfilm erstellen. Dateigrenzen, Aufnahmelücken und abweichende Kamerazeiten erschweren den Schnitt. Ein Perspektivwechsel soll den Master-Ton nicht unterbrechen.

Die Quelldateien liegen auf einer Netzwerkfreigabe. Der Benutzer möchte den gesamten Ablauf auf seinem Windows-Rechner mit RTX 3090 Ti durchführen. Die privaten Aufnahmen und daraus gewonnenen Inhalte bleiben in der lokalen Umgebung.

## Lösung

Der Benutzer ordnet die Quelldateien den drei Aufnahmen zu und prüft ihre Reihenfolge. Die Anwendung richtet die Aufnahmen zeitlich aus, schlägt den Master-Ton vor und kennzeichnet unsichere Stellen. Die lokale Regie erstellt anhand des Konzertprofils und eines optionalen Zusatzprompts einen Schnittentwurf mit automatischen Perspektivwechseln. Der erste Entwurf erhält den vollständigen Ablauf einschließlich Ansagen, Applaus und Pausen.

Der Benutzer prüft die Vorschau, korrigiert Synchronpunkte oder Perspektiven und kann Ansagen, Applaus und Pausen kürzen. Er gibt die geprüfte Fassung für den MP4-Export frei. Der bearbeitbare Schnittentwurf bleibt im Projekt erhalten.

## User Stories

1. Als Benutzer möchte ich ein Konzertprojekt mit dem Konzertprofil anlegen, damit für den Schnitt die Regeln für eine vollständige Darbietung gelten.
2. Als Benutzer möchte ich Quelldateien auf der Netzwerkfreigabe auswählen, damit ich meine Aufnahmen direkt verwenden kann.
3. Als Benutzer möchte ich, dass die Anwendung die Quelldateien ausschließlich liest, damit die Originale unverändert bleiben.
4. Als Benutzer möchte ich mehrere Quelldateien einer Aufnahme zuordnen, damit Dateiteile derselben Kameraperspektive zusammengehören.
5. Als Benutzer möchte ich die vorgeschlagene Reihenfolge der Quelldateien je Aufnahme korrigieren können, damit der zeitliche Ablauf stimmt.
6. Als Benutzer möchte ich erkennen, welche Quelldatei nicht eingelesen werden konnte, damit ich das Problem vor dem Schnitt beheben kann.
7. Als Benutzer möchte ich, dass die Anwendung gemeinsame Audioabschnitte zum Synchronisieren nutzt, damit ich die Kameras nicht für jede Datei von Hand ausrichten muss.
8. Als Benutzer möchte ich, dass bei längeren Aufnahmen Abweichungen zwischen den Kamera-Uhren berücksichtigt werden, damit die Perspektiven im Verlauf synchron bleiben.
9. Als Benutzer möchte ich unsichere Synchronisation im Entwurf erkennen, damit ich kritische Stellen gezielt prüfen kann.
10. Als Benutzer möchte ich manuelle Synchronpunkte setzen können, damit ich eine fehlerhaft oder unsicher zugeordnete Aufnahme korrigieren kann.
11. Als Benutzer möchte ich einen Vorschlag für die bevorzugte Tonquelle sehen, damit der Film einen zusammenhängenden Master-Ton erhält.
12. Als Benutzer möchte ich einen synchronen Ersatzabschnitt vorgeschlagen bekommen, wenn die bevorzugte Tonquelle aussetzt, damit ich einen brauchbaren Tonwechsel prüfen kann.
13. Als Benutzer möchte ich vorgeschlagene Tonwechsel vor dem Export bestätigen können, damit ich die hörbaren Übergänge kontrolliere.
14. Als Benutzer möchte ich den Schnittentwurf in natürlicher Sprache beauftragen, damit ich gewünschte Perspektiven und die Häufigkeit von Wechseln beschreiben kann.
15. Als Benutzer möchte ich auch ohne Zusatzprompt einen Schnittentwurf erhalten, damit das Konzertprofil als Ausgangspunkt genügt.
16. Als Benutzer möchte ich, dass die Regie beim Fehlen einer Perspektive eine verfügbare, sicher synchronisierte Kamera verwendet, damit der Film weiterlaufen kann.
17. Als Benutzer möchte ich Stellen ohne sicher synchronisierte Perspektive vor dem Export prüfen, damit ich über ihren weiteren Umgang entscheiden kann.
18. Als Benutzer möchte ich alle musikalischen Beiträge vollständig und in Originalreihenfolge sehen, damit der Film das Konzert wiedergibt.
19. Als Benutzer möchte ich im ersten Entwurf auch Ansagen, Applaus und Pausen behalten, damit ich selbst über Kürzungen entscheiden kann.
20. Als Benutzer möchte ich, dass bei Bildschnitten der Master-Ton durchläuft, damit Kameraschnitte im Ton keine unbeabsichtigten Sprünge verursachen.
21. Als Benutzer möchte ich, dass der Validator unzulässige Schnittvorschläge zurückweist, damit ein Zusatzprompt die Konzertregeln nicht aushebelt.
22. Als Benutzer möchte ich den Schnittentwurf lokal im Browser abspielen, damit ich Bild, Ton und Wechsel gemeinsam prüfen kann.
23. Als Benutzer möchte ich einen Clip durch eine andere verfügbare Perspektive ersetzen können, damit ich die Bildregie korrigieren kann.
24. Als Benutzer möchte ich Ansagen, Applaus und Pausen bei der Prüfung kürzen können, damit ich die Länge außerhalb der Musik bestimme.
25. Als Benutzer möchte ich Lücken in Bild oder Ton während eines Stücks an der betroffenen Zeitstelle sehen, damit ich den Materialmangel nachvollziehen kann.
26. Als Benutzer möchte ich, dass bei solchen Lücken der Standardexport gesperrt bleibt, damit ich eine unvollständige Fassung nicht versehentlich als vollständig ausgebe.
27. Als Benutzer möchte ich eine Fassung mit dokumentierter Lücke ausdrücklich als unvollständig freigeben können, damit ich das verfügbare Material dennoch exportieren kann.
28. Als Benutzer möchte ich genau die geprüfte Fassung freigeben, damit der Export meinen Entscheidungen entspricht.
29. Als Benutzer möchte ich nach einer Änderung am Schnitt erneut freigeben, damit ein überarbeiteter Entwurf geprüft wird.
30. Als Benutzer möchte ich eine MP4-Datei aus den Quelldateien rendern, damit ich den Konzertfilm als eigenständige Datei verwenden kann.
31. Als Benutzer möchte ich den bearbeitbaren Schnittentwurf nach dem Export wieder öffnen können, damit ich später eine weitere Fassung herstellen kann.
32. Als Benutzer möchte ich den gesamten Ablauf einschließlich Regie ohne Internetverbindung ausführen können, damit Aufnahmen und abgeleitete Inhalte lokal bleiben.

## Implementierungsentscheidungen

- **Erste Etappe.** Ein lokaler Kommandozeilenprototyp mit Python und FFmpeg inventarisiert die tatsächlichen Quelldateien, prüft Zeitbasis und gemeinsame Audioabschnitte und rendert eine kurze Multicam-Vorschau. Der Konzert-MVP folgt nach diesem Nachweis.
- **Betriebsmodell.** Import, Analyse, Regie, Vorschau und Export laufen lokal unter Windows. Die Bedienoberfläche ist eine native Windows-Desktop-App in C# / .NET mit Avalonia UI und `libmpv` ([ADR 0002](docs/adr/0002-windows-desktop-avalonia-libmpv.md)). Das Python-CLI-/Browser-Studio war der Vorläufer und wird abgelöst.
- **Medienzugriff.** Die Quelldateien bleiben unverändert auf der Freigabe. Die Regie arbeitet mit registrierten Medienreferenzen und strukturierten Schnittvorschlägen. Die Anwendung kontrolliert den Dateizugriff und die Renderoperationen.
- **Aufnahmen und Zeitbezug.** Aufnahme und Quelldatei werden getrennt erfasst. Der Import schlägt die Reihenfolge innerhalb der Aufnahme vor und lässt sie korrigieren. Audio-Korrelation liefert Synchronpunkte. Bei langen Aufnahmen wird Drift über mehrere Anker geprüft und bei Bedarf ausgeglichen. Der Benutzer kann Synchronpunkte korrigieren.
- **Master-Ton.** Die Anwendung schlägt eine bevorzugte Tonquelle vor. Ein Aussetzer kann durch einen synchronen, ausdrücklich bestätigten Abschnitt einer anderen Aufnahme überbrückt werden. Ein Wechsel der Bildperspektive löst keinen Tonwechsel aus.
- **Regie und Validierung.** Die lokale Regie wendet das Konzertprofil auf jeden Vorschlag an. Der Zusatzprompt beeinflusst die Bildregie. Der Validator prüft unabhängig davon Medienreferenzen, Zeitgrenzen, Vollständigkeit und Reihenfolge der musikalischen Beiträge sowie die Kontinuität des Master-Tons.
- **Unsichere Stellen und Quelllücken.** Bei unsicherer Zuordnung bevorzugt der Entwurf eine sicher synchronisierte Perspektive. Wo keine verfügbar ist, steht eine Prüfung an. Fehlt während eines Stücks in allen Aufnahmen Bild oder Ton, markiert die Vorschau die Stelle. Der Standardexport bleibt gesperrt. Eine ausdrücklich als unvollständig freigegebene Fassung kann mit dokumentierter Lücke exportiert werden.
- **Versionen und Ausgabe.** Vorschau, Prüfung und Exportfreigabe beziehen sich auf dieselbe Schnittfassung. Eine Schnittänderung erfordert eine neue Freigabe. Der Renderer verwendet für den Finalexport die Quelldateien und erzeugt MP4. Der Schnittentwurf bleibt bearbeitbar.
- **Datenschutz.** Originale, Vorschauen, Keyframes, Transkripte, Szenenbeschreibungen und Regieanfragen bleiben in der lokalen Umgebung.

## Testentscheidungen

- **Gemeinsamer Testansatz.** Tests prüfen beobachtbare Ergebnisse und Entscheidungen an den normalen Einstiegspunkten. Für die automatisierte Prüfung sind synthetische Medien mit bekannten Bild- und Tonmarken vorgesehen. Es gibt im Projekt noch keinen Implementierungs- oder Testbestand.
- **Technikprototyp am CLI-Einstieg.** Alle drei Aufnahmen des realen Konzerts einlesen. Synchronität bei einem Perspektivwechsel sowie über mindestens eine Dateigrenze an der gerenderten Vorschau prüfen. Falls geeignete Überlappung fehlt, die betroffenen Zeiten und die Einschränkung festhalten.
- **MVP am normalen Projektablauf.** Ein synthetisches Konzert lokal importieren, einen Entwurf beauftragen, die Vorschau prüfen, einen Clip ersetzen, gegebenenfalls außerhalb der Musik kürzen, die Fassung freigeben und die MP4 prüfen. An derselben Schnittstelle prüfen, dass ein überarbeiteter Entwurf eine neue Freigabe verlangt, und dass Projektdaten und Quelldateien wieder geöffnet beziehungsweise unverändert gelesen werden können.
- **Fehlerfälle am selben Einstieg.** Falsche Dateireihenfolge, bekannte Audio-Offsets und Drift, eine unsichere Perspektive, einen ersetzbaren Tonaussetzer und eine Lücke in sämtlichen Aufnahmen jeweils anhand der sichtbaren Markierung und Exportentscheidung prüfen. Ein kollidierender Regiewunsch darf keinen unzulässigen Schnitt exportierbar machen.
- **Vollständiger Export.** An mehreren Kontrollpunkten prüfen, dass alle Stücke vollständig und in Originalreihenfolge enthalten sind, der Master-Ton keine unbeabsichtigten Sprünge aufweist und Bild und Ton synchron bleiben. Vorläufiges Ziel ist höchstens ein Ausgabeframe A/V-Abweichung an diesen Punkten, soweit das Quellmaterial dies ermöglicht. Den lokalen Ablauf zusätzlich bei deaktiviertem Internetzugang prüfen.
- **Reales Material.** Private Konzertdateien dienen der lokalen Abnahme. Für versionierte Testdaten sind synthetische Medien vorgesehen.

## Außerhalb des Umfangs

- Urlaubsprofil, Archivsuche sowie automatische Kürzung von Ansagen, Applaus und Pausen beim Konzert.
- Öffentlicher oder separater Serverbetrieb sowie Cloud-Regie und externe Medienanalyse.
- OTIO-, Resolve-, FCPXML- und EDL-Austausch, komplexe Effekte, Gesichtserkennung, generative Videos und automatische Musiksuche.

## Weitere Hinweise

- Noch zu ermitteln sind Zahl und Format der Handydateien, die zeitliche Abdeckung der drei Aufnahmen, die Eignung der Tonquellen und die Qualität über Dateigrenzen.
- Offen bleiben unter anderem HDR-Verhalten, Speicherorte für Arbeitsdaten und Exporte.
- Der frühere Server- und Worker-Entwurf dient als Projekthistorie. Für diese Spezifikation gilt der bestätigte lokale Windows-Betrieb.
