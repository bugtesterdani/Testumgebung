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
{"t":"2026-12-17T10:00:01+01:00","seq":1,"k":"variable","node":"s1","path":"Messung","it":1,"data":{"Name":"Spannung","Old":0,"New":230}}
{"k":"footer","result":"PASS","entries":1,"discarded":0,"reason":"abgeschlossen"}
```

Geheimnisnamen (passwort, password, kennwort, token, secret, apikey, pin) werden unabhängig von Groß-/Kleinschreibung maskiert. Die Aufzeichnung ist dennoch vertraulich zu behandeln. Strings über 2000 Zeichen werden begrenzt. Diagnoseeinstellungen in StationSetup: MaxDateiMB 500, AufbewahrungTage 14, MaxGesamtGB 5. Standardablage für die spätere Desktop-Aktivierung: %LOCALAPPDATA%/Testumgebung/aufzeichnung.
