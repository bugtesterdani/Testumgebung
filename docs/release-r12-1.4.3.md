# Release R12: 1.4.3

Planung: [Issue #288](https://github.com/bugtesterdani/Testumgebung/issues/288),
Meilenstein **Release R12**. Zielversion: **1.4.3**.
Die vierte Paketversionsstelle vergibt der MSIX-Workflow fortlaufend.

## Lieferumfang

- #289 / #290: Schreibgeschützte Systemvariable `Pruefplatz` mit dem Namen des
  aufrufenden Prüfplatzes, verfügbar in Bedingungen, Texten, C#-/Python-/C++-Code
  und Bibliotheksbausteinen. Auch die Kommandozeilenprüfung berücksichtigt den
  Kontext. Projektinhalt und Freigabe-Prüfsummen bleiben platzunabhängig.
- #291: Vor dem Start der Python-Konsole und des Python-Workers werden bei
  MSIX-Installationen vorhandene physische Interpreterpfade im privaten
  Paket-AppData-Verzeichnis aufgelöst. Umgebungs-IDs und gespeicherte Auswahl
  bleiben kompatibel.

Die Änderungen sind in `main` enthalten. Details zur neuen Systemvariable und
zu Namenskonflikten: [Prüfplatz auslesen](pruefplatzvariable.md).

## Abschluss und Prüfungen

Der Abschluss-PR schließt #288 und bestätigt 1.4.3. Vor dem Merge müssen die
vorgesehenen CI-Prüfungen erfolgreich sein. Der anschließende Main-Workflow
erzeugt am Merge-Commit den Tag **v1.4.3**, Pakete und einen Release-Entwurf.

Der Entwurf bleibt auf ausdrücklichen Wunsch unveröffentlicht. Dieser Abschluss
veröffentlicht weder ein reguläres Release noch ein Pre-Release.
Der Start der Python-Konsole und des Workers aus einem tatsächlich installierten
MSIX-Paket benötigt weiterhin eine Prüfung unter Windows; automatisierte
Pfadauflösungstests ersetzen diese Installationsprüfung nicht.

Maßgeblich sind der [Release-Ablauf](release-ablauf.md) und die
[Veröffentlichungsunterlagen](oeffentliche-veroeffentlichung.md).
