# Schleifenwächter gegen Wiederholungen ohne Fortschritt

Der Schleifenwächter überwacht **solange (While)**, **bis (Until)** und **endlos
(Endless)**, einschließlich einer durchgehenden Hauptschleife. Standardmäßig ist
er aktiv und beendet eine Wiederholung nach **1000 aufeinanderfolgenden Runden
ohne Fortschritt** mit **ERROR**. Once, Count und Duration werden nicht überwacht.
Eine einzelne blockierte Aktion wird dadurch nicht zeitlich begrenzt; die
Absicherung des Werkerabbruchs erfolgt zusätzlich durch die [Ereignispumpe](ereignispumpe.md) (P0-3).

## Was als Fortschritt zählt

Mindestens eines dieser Merkmale muss in der Runde vorliegen:

1. Ein Schritt liefert PASS, FAIL oder ERROR. NRESULT beziehungsweise „OK“ zählt
   nicht; eine bloße Diagnose oder nicht wartende Anzeige ebenfalls nicht.
2. Es findet ein Gerätezugriff statt, auch über Codebaustein-Rückrufe, oder eine
   Aufnahme erhält einen neuen Messpunkt.
3. Eine Werkereingabe oder Werkeranzeige wird mit Warten aufgerufen.
4. Die Runde dauert laut Engine-Uhr mindestens **10 ms**. Das berücksichtigt
   Wartebausteine auch mit der virtuellen Uhr in Tests.
5. Mindestens eine vom Wiederholungsausdruck referenzierte Variable hat nach
   der Runde einen anderen Wert als vorher. Eine Rechenschleife wie
   `solange i < 100000` mit `i = i + 1` bleibt damit zulässig. Änderungen an
   anderen Variablen allein zählen nicht.

Fortschritt aus verschachtelten oder parallelen Schritten zählt für alle
umgebenden Wiederholungen. Das gilt auch für Änderungen der Bedingungsvariablen
einer inneren Schleife, deren eigener Wächter ausgeschaltet ist. Jede Runde mit
Fortschritt setzt den Leerzähler auf null. Für eigene Engine-Bausteine ohne Gerätezugriff gibt es
`IStepContext.ReportProgress()`; es soll nach tatsächlich erfassten neuen Daten
aufgerufen werden. Der Standard dieser Schnittstellenmethode ist wirkungslos,
damit bestehende Kontextimplementierungen kompatibel bleiben.

## PC-weite Vorgaben

Unter **Einstellungen → Sicherheit · Schleifenwächter** können Benutzer mit dem
Recht **Verwalten** Aktivierung, Rundengrenze und Reaktion ändern. Die Grenze
muss zwischen **10 und 1.000.000** liegen. **Sicherheit und Prüfplatzkonfiguration
speichern** speichert dieselbe gemeinsame Konfiguration wie die Prüfplatzseite;
auch dort noch offene Änderungen werden übernommen. Alle Prüfungen müssen dafür
beendet sein. Verwerfen lädt die gespeicherte Konfiguration erneut.

Die Datei `%ProgramData%/Testumgebung/pruefplaetze.json` enthält zusätzlich:

```json
{
  "sicherheit": {
    "schleifenwaechter": {
      "aktiv": true,
      "runden": 1000,
      "reaktion": "ERROR"
    }
  }
}
```

Das Beispiel zeigt nur den neuen Abschnitt; Geräte und Prüfplätze bleiben in
derselben Datei. Alte Dateien ohne Abschnitt erhalten die sicheren Standardwerte.
Ungültige Grenzwerte, Reaktionen und ausdrücklich fehlende Sicherheitsobjekte
werden als Konfigurationsfehler gemeldet, nicht stillschweigend ersetzt. Die
Dateirechte unter ProgramData erfordern gegebenenfalls Windows-Administratorrechte.
Gerätevorschläge und Projektwechsel setzen die Sicherheitsvorgaben nicht zurück.

**ERROR:** Die Wiederholung endet mit ERROR und einer Diagnose, die die
Rundengrenze und die beobachteten Bedingungsvariablen nennt. Im regulären
Prüflingsablauf wird zusätzlich der Prüflings-Exit angefordert: reguläre
Folgeschritte dieses Prüflings werden übersprungen und die Exit-Gruppen laufen.
Außerhalb eines Prüflings oder innerhalb einer Exit-Gruppe endet nur die
betroffene Wiederholung; nachfolgende Schritte beziehungsweise Exit-Schritte
können weiterlaufen. Auch eine durch den Wächter erzeugte Diagnose zählt nicht
als echte Arbeit für eine äußere leere Schleife.

**Warnung:** Die Diagnose wird einmal pro Aufruf der Wiederholung ausgegeben.
Jede folgende Runde ohne Fortschritt wird um **10 ms** verzögert, auch wenn
zwischenzeitlich Fortschritt auftrat. Eine Runde mit Fortschritt erhält keine
zusätzliche Warnpause. Diese künstlichen Pausen setzen den eigenen Leerzähler
nicht zurück. Der Werkerabbruch bricht die Pause ab und führt die üblichen
Exit-Abläufe aus.

## Ausnahme je Gruppe

Die Gruppeneigenschaften enthalten **Schleifenwächter**:

- **Standard:** PC-Vorgabe übernehmen.
- **Aus:** Diese Gruppe nicht überwachen.
- **Eigene Rundenzahl:** Mit einer Grenze von 10 bis 1.000.000 überwachen. Die
  PC-Reaktion ERROR oder Warnung gilt weiterhin. Eine eigene Zahl aktiviert die
  Überwachung auch dann, wenn die PC-Vorgabe deaktiviert ist.

In Projektdateien wird nur eine ausdrückliche Ausnahme gespeichert:
`"loopWatchdogRounds": 0` für Aus oder beispielsweise
`"loopWatchdogRounds": 2500` für eine eigene Grenze. Bei Standard fehlt das Feld
vollständig. Bestehende Projektdateien und Freigabe-Prüfsummen bleiben dadurch
unverändert. Ausdrückliche Gruppenänderungen sind dagegen Teil des Projekts und
werden im Versionsvergleich angezeigt.

Die PC-Vorgaben wirken beim Start auch auf bereits freigegebene Prüfprogramme.
Laufende Prüfungen behalten die beim Start übernommenen Werte. CLI und direkte
Engine-Aufrufe verwenden ohne eigene `TestRunOptions.LoopWatchdog` die gleichen
Standardwerte (aktiv, 1000, ERROR).
