# Aufrufenden Prüfplatz im Prüfprogramm auslesen

`Pruefplatz` ist eine automatisch gesetzte, schreibgeschützte String-Systemvariable.
Sie enthält den konfigurierten Namen des Prüfplatzes, der das Programm gestartet
hat, beispielsweise `Prüfplatz 02` oder `Endprüfung rechts`. Eine Zahl wird nicht
aus dem frei wählbaren Namen abgeleitet.

Im Prüfprogramm ist keine eigene Variablendeklaration nötig. Beispiele:

- Bedingung: `Pruefplatz == "Prüfplatz 02"`
- Text einer Werkerinteraktion: `Prüfung an {Pruefplatz}`
- C#: `Log(Pruefplatz);` oder `Log(Var<string>("Pruefplatz"));`
- Python: `log(Pruefplatz)` oder `log(var("Pruefplatz"))`
- C++: `Log(Pruefplatz);` oder `Log(VarText("Pruefplatz"));`

Dies gilt auch in Codebibliotheksbausteinen und im Körper grafischer Bausteine.
Ein zusätzlicher Eingang oder eine Bindung ist dafür nicht erforderlich. Die
normalen Grenzen für andere Ordnervariablen bleiben bestehen. Beim Umwandeln
eines freien Codeblocks oder einer Gruppe entsteht für `Pruefplatz` kein Port.
Der feste DLL-Connector externer LabVIEW-Bibliotheksbausteine bleibt unverändert;
bei diesen muss ein benötigter Prüfplatzwert über einen anders benannten
expliziten String-Eingang gebunden werden.

Der Ausdruckseditor bietet die Variable zum Lesen an. Der Debugger zeigt sie als
schreibgeschützt. Zuweisungen im Prüfprogramm, aus Code oder im Debugger werden
abgelehnt. Eigene Variablen und Bibliotheksports mit dem Namen `Pruefplatz` sind
Namenskonflikte und müssen vor der Ausführung umbenannt werden; vorhandene Werte
werden nicht stillschweigend überschrieben.

Der Wert gehört zum jeweiligen Lauf, gilt in Init, Loop und Finalization sowie
in Exit-Gruppen und bleibt über Wiederholungen stabil. Gleichzeitig gestartete
Prüfplätze erhalten ihren jeweils eigenen Namen. Auch Entwurfs-/Simulationsläufe
und Auswahl-/Auftragsprogramme verwenden den von ihrem Aufrufer übergebenen
Platznamen. Ein eigenständiger Bibliothekstest im Editor hat keinen zugeordneten
Prüfplatz und verwendet deshalb den leeren String. Bei direkter Engine-Verwendung
gilt `TestRunOptions.StationName` (bestehender Standard: `Prüfplatz 01`); ein
ausdrücklich leer übergebener Name bleibt leer.

Der Platzname wird erst zur Laufzeit eingesetzt. Er verändert weder die
Projektdefinition noch den Freigabefingerabdruck. Dasselbe freigegebene Programm
kann damit unverändert auf mehreren Plätzen laufen.
