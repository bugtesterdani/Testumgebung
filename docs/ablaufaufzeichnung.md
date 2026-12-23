# Ablaufaufzeichnung (A1–A3)

Diagnostische JSON-Lines-Datei in UTF-8. Die Ablaufaufzeichnung ist optional und gehört nicht zum freigegebenen Ergebnis. Mit Entwicklerrecht lässt sich die vollständige Aufzeichnung für den nächsten Lauf in der Desktop-Anwendung aktivieren (A2). Der Flugschreiber (A3) hält zusätzlich die Vorgeschichte bei Störungen vor, wenn keine vollständige Aufzeichnung aktiv ist.

```powershell
testumgebung-cli simulate Beispiel.tsim.json --aufzeichnung diagnose.jsonl
testumgebung-cli test . --aufzeichnung aufzeichnungen
```

Der Recorder übernimmt Ereignisreferenzen direkt aus dem Lauf, ohne EngineEventPump, sowie Variablenänderungen, Bedingungen und Gerätezugriffe aus dem Laufkontext. Ein Hintergrundthread schreibt; bei voller Queue werden Einträge verworfen. Unveränderte Zuweisungen und berechnete Variablen werden nicht aufgezeichnet. Kurven werden ohne Rohdaten zusammengefasst. Geräteaktivität ohne Laufkontext wird nicht aufgezeichnet.

Beispiel (gekürzt):

```jsonl
{"k":"header","format":1,"metadata":{"Station":"Simulation","Program":"Beispiel","Version":"1.0"},"t":"2026-12-17T10:00:00+01:00"}
{"t":"2026-12-17T10:00:01+01:00","seq":1,"k":"variable","node":"s1","path":"Messung","it":1,"data":{"Group":"Messung","GroupId":"g1","Name":"Spannung","Old":0,"New":230}}
{"k":"footer","result":"PASS","entries":1,"discarded":0,"reason":"abgeschlossen"}
```

Der exakte Variablenverlauf verwendet die stabile ID der definierenden Gruppe (`GroupId`) und den Variablennamen mit exakter Groß-/Kleinschreibung. Ältere Dateien ohne Gruppen-ID bleiben lesbar, können gleichnamige Gruppen aber nicht eindeutig trennen.

Geheimnisnamen (passwort, password, kennwort, token, secret, apikey) werden unabhängig von Groß-/Kleinschreibung maskiert. PIN wird als eigenständiges Namenssegment oder in typischen Anmeldewortbildungen (z. B. PIN, userPin, PINCode) erkannt; Messnamen wie Pin3_Spannung oder Spindel bleiben lesbar. Für Werte aus Geräteoptionen bleibt die konservative Erkennung jedes Namens mit „pin“ unverändert, auch bei unbekannten Zugangsdatenbezeichnungen. Die Aufzeichnung ist dennoch vertraulich zu behandeln. Strings über 2000 Zeichen werden begrenzt. Diagnoseeinstellungen in StationSetup: MaxDateiMB 500, AufbewahrungTage 14, MaxGesamtGB 5. Standardablage der vollständigen Desktop-Aufzeichnung: %LOCALAPPDATA%/Testumgebung/aufzeichnung.

Die CLI wartet nach dem Szenario höchstens zwei Sekunden auf das Schließen der Aufzeichnung. Falls der Writer dann noch arbeitet (etwa bei einem blockierten Dateisystem), gibt die CLI eine Warnung auf stderr mit dem Dateipfad und dem Hinweis auf eventuell fehlende Einträge oder die Fußzeile aus. Das Szenarioergebnis beziehungsweise der Exitcode wird nicht verändert. Eine Datei ohne Fußzeile ist als unvollständig zu behandeln.


## Desktop-Betrachter (A2) und Editor-Navigation

Mit Entwicklerrecht **Nächsten Lauf aufzeichnen** aktivieren. Der Haken wird beim tatsächlich gestarteten Lauf verbraucht; ein Startfehler verbraucht ihn nicht. Die native Statusanzeige nennt die aktive Aufzeichnung. Nach dem Schließen ist die Datei aus dem Status, Entwicklerbereich oder einem Ergebnis mit lokal verfügbarer Datei erreichbar. Der Betrachter lädt einen Zeilenindex im Hintergrund, filtert nach Ereignisart, Text, Pfad, Variable, Ressource oder Knoten, zeigt JSON-Details und unterstützt Fehlernavigation, Variablenverlauf, Kopieren und ZIP-Export.

Eine Zeile mit konkreter Knoten-ID und bekannter Herkunft bietet **Im Ablaufeditor anzeigen** per Kontextmenü und Doppelklick; Zeile und Ablaufpfad lassen sich kopieren. Die zentrale Navigation prüft Entwicklerrecht, geladenes Projekt und Version. Bei einem fehlenden Knoten nennt sie die Herkunft und bietet eine verfügbare Freigabe zur expliziten Übernahme an. Allgemeine Ereignisse ohne Knoten-ID (auch JSON-`null`) bieten keinen Sprung an. 

Die Metadaten `Program` und `Version` nennen das Prüfprogramm (Definitionsname, nicht Dateipfad) und dessen Version. Neu erzeugte CLI-Aufzeichnungen nutzen dieselbe Programminformation; alte CLI-Dateien mit einem Dateipfad statt Programmnamen bleiben lesbar, können jedoch nicht zuverlässig zum Projekt springen. Bei einem dokumentierten Versionswechsel (`VersionActivated`) verwendet der Betrachter für nachfolgende Zeilen die neue Version.

## Flugschreiber (A3)

Je Prüfplatzlauf hält der Flugschreiber standardmäßig die letzten 20.000 unformatierten Ereignisse im Arbeitsspeicher. In `pruefplaetze.json` kann `Diagnose.Flugschreiber.Eintraege` angepasst werden (0 = deaktiviert; maximal 1.000.000). Bei aktivierter vollständiger Aufzeichnung wird kein zweiter Puffer angelegt.

Nur ERROR-Prüflinge (nicht FAIL), Werkerabbruch, Sicherheitsvorfälle (z. B. Schrittlimit oder Schleifenwächter), unbehandelte Laufausnahmen und Notabschaltungen lösen einen Export aus. Bei der Notabschaltung wird die Datei erst nach einem abgeschlossenen sicheren Abschaltversuch auf einem unabhängigen Hintergrundthread geschrieben. Das Schreiben wird nicht abgewartet. Die Sicherheitsdiagnose enthält den vorgesehenen Dateipfad, sofern ein Export reserviert werden konnte.

Ablage: `%LOCALAPPDATA%/Testumgebung/diagnose/flugschreiber-*.jsonl`. Die Datei hat das A1-Format mit `Art: Flugschreiber` und dem Auslöser in den Metadaten. Die Laufherkunft steht im verschachtelten Feld `Lauf`. Wurde ein Versionswechsel schon aus dem Ringpuffer verdrängt, hält `VersionBeforeSnapshot` die vor dem ältesten enthaltenen Eintrag geltende Version fest; weitere Versionswechsel in der Datei werden beim Sprung berücksichtigt. Maximal 20 Exporte pro rollender Stunde je Platz; die nächste zugelassene Datei enthält `UnterdrueckteDateien`. Retention, Dateigrößenbegrenzung und Geheimnismaskierung entsprechen der vollständigen Aufzeichnung. Der Betrachter kann die Dateien öffnen; Ergebnisdetails suchen anhand der Stationslauf-ID nach einer vorhandenen lokalen Datei. Eine Störung kann mehrere Auslöser erzeugen; die Ratenbegrenzung gilt über alle Auslöser.

Messung: `dotnet test tests/Engine.Tests/Engine.Tests.csproj -c Release --filter FullyQualifiedName~Simulated_variable_changes_measure_100000_updates --logger "console;verbosity=detailed"` (Aufwärmen, 100.000 Variablenänderungen mit und ohne Ringpuffer, keine Datei-I/O). Die Messwerte hängen von Rechner und Instrumentierung ab.
