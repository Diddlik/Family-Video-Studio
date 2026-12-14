# 03 · Lokales Konzertprojekt im Browser

Status: resolved
Blocked by: Keine

- [Spezifikation](../spec.md)

Ein Konzertprojekt kann lokal angelegt und später erneut geöffnet werden.

## Abnahme

- [x] Quelldateien der drei Aufnahmen zuordnen und die vorgeschlagene Reihenfolge ändern.
- [x] Lesefehler an der betroffenen Datei anzeigen und Originale ausschließlich lesen.
- [x] Projekt und Aufnahmereihenfolge lokal speichern und wieder öffnen.

## Ergebnis

`python -m family_video_studio studio` startet das Konzertprofil im Browser über Loopback. Das Studio speichert Projektname, Aufnahmen, Dateireihenfolge und die optionale bevorzugte Tonquelle atomar als lokale Projektdaten. Quelldateien werden über vollständige Pfade registriert. Die Dateiprüfung zeigt FFprobe-Metadaten oder den konkreten Fehler am betroffenen Pfad.

Der Browser-Ablauf in Brave wurde mit synthetischen Testdateien geprüft. Dabei blieben die korrigierte Reihenfolge und die Tonquellenauswahl nach Neuladen und Wiederöffnen erhalten. Die fünf HTTP-Tests prüfen zusätzlich unter anderem einen Neustart, UNC-Pfade als gespeicherte Referenzen, unveränderte Originaldateien und konkurrierende Browser-Tabs. Die vollständige Testsuite war mit elf Tests grün. Ein Zugriff auf die reale Netzwerkfreigabe war für diese Abnahme nicht erforderlich.

Im Review wurde eine Betriebssystemsperre pro Projektordner ergänzt. Ein CLI-Test prüft die Ablehnung eines zweiten Studios für denselben Ordner sowie den unabhängigen Start in einem anderen Ordner und das Wiederöffnen nach Prozessende.
