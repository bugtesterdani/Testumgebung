# Ablaufaufzeichnung (A1)

Diagnostische JSON-Lines-Datei in UTF-8. Die Ablaufaufzeichnung ist optional und gehört nicht zum freigegebenen Ergebnis. Der Entwickler-Haken wird in A2 ergänzt.

```powershell
testumgebung-cli simulate Beispiel.tsim.json --aufzeichnung diagnose.jsonl
testumgebung-cli test . --aufzeichnung aufzeichnungen
```

Der Recorder übernimmt Ereignisreferenzen direkt aus dem Lauf, ohne EngineEventPump, sowie Variablenänderungen, Bedingungen und Gerätezugriffe aus dem Laufkontext. Ein Hintergrundthread schreibt; bei voller Queue werden Einträge verworfen. Unveränderte Zuweisungen und berechnete Variablen werden nicht aufgezeichnet. Kurven werden ohne Rohdaten zusammengefasst. Geräteaktivität ohne Laufkontext wird nicht aufgezeichnet.

Beispiel (gekürzt):

```jsonl
{"k":"header","format":1,"metadata":{"Station":"Simulation"},"t":"2026-12-17T10:00:00+01:00"}
{"t":"2026-12-17T10:00:01+01:00","seq":1,"k":"variable","node":"s1","path":"Messung","it":1,"data":{"Group":"Messung","GroupId":"g1","Name":"Spannung","Old":0,"New":230}}
{"k":"footer","result":"PASS","entries":1,"discarded":0,"reason":"abgeschlossen"}
```

Der exakte Variablenverlauf verwendet die stabile ID der definierenden Gruppe (`GroupId`) und den Variablennamen mit exakter Groß-/Kleinschreibung. Ältere Dateien ohne Gruppen-ID bleiben lesbar, können gleichnamige Gruppen aber nicht eindeutig trennen.

Geheimnisnamen (passwort, password, kennwort, token, secret, apikey, pin) werden unabhängig von Groß-/Kleinschreibung maskiert. Die Aufzeichnung ist dennoch vertraulich zu behandeln. Strings über 2000 Zeichen werden begrenzt. Diagnoseeinstellungen in StationSetup: MaxDateiMB 500, AufbewahrungTage 14, MaxGesamtGB 5. Standardablage für die spätere Desktop-Aktivierung: %LOCALAPPDATA%/Testumgebung/aufzeichnung.

Die CLI wartet nach dem Szenario höchstens zwei Sekunden auf das Schließen der Aufzeichnung. Falls der Writer dann noch arbeitet (etwa bei einem blockierten Dateisystem), gibt die CLI eine Warnung auf stderr mit dem Dateipfad und dem Hinweis auf eventuell fehlende Einträge oder die Fußzeile aus. Das Szenarioergebnis beziehungsweise der Exitcode wird nicht verändert. Eine Datei ohne Fußzeile ist als unvollständig zu behandeln.


## Flugschreiber (A3)

Je Prüfplatzlauf hält der Flugschreiber standardmäßig die letzten 20.000 unformatierten Ereignisse im Arbeitsspeicher. In `pruefplaetze.json` kann `Diagnose.Flugschreiber.Eintraege` angepasst werden (0 = deaktiviert; maximal 1.000.000). Bei aktivierter vollständiger Aufzeichnung wird kein zweiter Puffer angelegt.

Nur ERROR-Prüflinge (nicht FAIL), Werkerabbruch, Sicherheitsvorfälle (z. B. Schrittlimit oder Schleifenwächter), unbehandelte Laufausnahmen und Notabschaltungen lösen einen Export aus. Bei der Notabschaltung wird die Datei erst nach einem abgeschlossenen sicheren Abschaltversuch auf einem unabhängigen Hintergrundthread geschrieben. Das Schreiben wird nicht abgewartet. Die Sicherheitsdiagnose enthält den vorgesehenen Dateipfad, sofern ein Export reserviert werden konnte.

Ablage: `%LOCALAPPDATA%/Testumgebung/diagnose/flugschreiber-*.jsonl`. Die Datei hat das A1-Format mit `Art: Flugschreiber` und dem Auslöser in den Metadaten. Maximal 20 Exporte pro rollender Stunde je Platz; die nächste zugelassene Datei enthält `UnterdrueckteDateien`. Retention, Dateigrößenbegrenzung und Geheimnismaskierung entsprechen der vollständigen Aufzeichnung. Der Betrachter kann die Dateien öffnen; Ergebnisdetails suchen anhand der Stationslauf-ID nach einer vorhandenen lokalen Datei. Eine Störung kann mehrere Auslöser erzeugen; die Ratenbegrenzung gilt über alle Auslöser.

Messung: `dotnet test tests/Engine.Tests/Engine.Tests.csproj -c Release --filter FullyQualifiedName~Simulated_variable_changes_measure_100000_updates --logger "console;verbosity=detailed"` (Aufwärmen, 100.000 Variablenänderungen mit und ohne Ringpuffer, keine Datei-I/O). Die Messwerte hängen von Rechner und Instrumentierung ab.
