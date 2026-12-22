# Betriebsmodus, Diagnose und externe Laufzeitdateien

Wiederholungen ohne Fortschritt werden durch den [Schleifenwächter](schleifenwaechter.md)
abgesichert. Seine PC-weiten Vorgaben stehen unter Einstellungen → Sicherheit;
Gruppen können eine Ausnahme festlegen. Er gilt auch für freigegebene Programme.

Die [Ereignispumpe](ereignispumpe.md) hält bei hoher Ereignislast Eingaben bedienbar.
Werkerabbruch wird direkt an die Engine gesendet und sofort sichtbar bestätigt.
Bei Rückstau werden Live-Anzeigen und identische Protokollzeilen zusammengefasst;
die Ergebnisaufzeichnung bleibt vollständig.

Die Anwendung startet standardmäßig im Produktivmodus. Eine fehlende oder beschädigte `%ProgramData%/Testumgebung/zugang.json` gewährt keine automatischen Entwicklungs- oder Freigaberechte. Produktive erweiterte Rechte erfordern bestätigte Entra-Anmeldung. Ohne Zugangsdatei kann die lokale Entwicklung ausdrücklich im Anmeldepanel über **Lokal anmelden (Entwicklungsmodus)** aktiviert werden; alternativ mit `Testumgebung.Desktop.exe --development` starten. Bei vorhandener oder beschädigter Zugangskonfiguration steht dieser Einstieg nicht zur Verfügung. Fehlgeschlagene Anmeldungen lassen das Panel geöffnet, damit die Ursache sichtbar bleibt.

Für den lokalen Auftragsablauf `Start-Programme.cmd` im Projektordner öffnen (`Start-A123.cmd` funktioniert weiterhin). Der gesonderte Start `--development --example-order` lädt die Beispielprogramme A, B, C und D sowie den C#-Auswahlablauf ohne zusätzliche Einrichtung, verwendet ausschließlich simulierte Geräte und zeigt A123 im Auftragsfeld. A123, B123, C123 und D123 wählen das entsprechende Programm (entscheidend ist der erste Buchstabe). **Start** oder **Enter** führt die Auswahl aus; pro Loop wird eine neue Seriennummer erfasst. Nach Abbruch erneut einen FA scannen; damit kann auch das Programm gewechselt werden. C und D verwenden zunächst dieselbe simulierte Stromprüfung wie B. Die gespeicherte Produktionskonfiguration und bestehende Freigabepakete werden dabei nicht ersetzt. Ältere eigene Freigaben müssen nach Anpassung an den Auftragsvertrag erneut geprüft und freigegeben werden.

Unerwartete Dispatcher-Fehler werden unter `%LOCALAPPDATA%/Testumgebung/diagnose/fehler-*.json` mit Zeitpunkt, Anwendungsversion und vollständiger Ausnahme protokolliert. Maximal 50 Protokolle bleiben erhalten. Die Anwendung fordert Abbruch an und beendet sich über denselben zeitlich begrenzten Abschaltpfad wie beim normalen Beenden. Ein fehlgeschlagener Abschluss wird angezeigt und protokolliert, hält das Fenster aber nicht dauerhaft offen. Fehlerprotokolle können Dateipfade und technische Fehlermeldungen enthalten.

Die Freigabeaufnahme erfasst zusätzlich vorhandene NI-DAQmx-/VISA-/CAN-Treiberdateien in System32 und LabVIEW-Runtime-DLLs unter den üblichen NI-Verzeichnissen. Weitere erforderliche Herstellerdateien werden administrativ unter `%ProgramData%/Testumgebung/laufzeitdateien.json` eingetragen:

```json
[
  { "name": "LabVIEW-Prüfmodul", "path": "C:\\Pruefung\\Spannung.dll" },
  { "name": "Herstellertreiber", "path": "C:\\Hersteller\\Treiber.dll" }
]
```

Jede Datei erhält eine feste Version und SHA-256-Bindung im Freigabepaket. Fehlende konfigurierte Dateien blockieren die Aufnahme/Prüfung; geänderte Inhalte erfordern neue Entwicklungsprüfung und Freigabe. Gleiche logische Namen können auf anderen Stationen auf andere absolute Pfade zeigen, sofern Inhalt und Version identisch sind. Die Liste muss alle für den konkreten Prüfablauf benötigten externen Binärdateien enthalten. Die Inventarisierung ersetzt keine Funktionsprüfung am Gerät oder eine tatsächliche LabVIEW-VI-Abnahme.

Integrationstests für externe Datenbankserver werden bei fehlendem Verbindungsstring ausdrücklich als übersprungen gemeldet. Ein grüner Testlauf mit übersprungenen Tests ist kein Server-Abnahmenachweis.


## Start ohne FA-Abfrage (festes Prüfprogramm)

Unter **Auswahl & Auftrag** kann je Prüfplatz „FA-Abfrage überspringen“ aktiviert und ein Prüfprogramm gewählt
werden. Der erste Klick auf **Start** führt dieses Programm direkt aus; Scan und Zuordnung entfallen. Ist der
Auftragsmodus aktiv, läuft es als durchgehende Prüfsitzung mit neuer Seriennummer je Loop-Runde. Die Variable
`Auftrag` behält dabei den im Prüfprogramm hinterlegten Vorgabewert. Im Produktivmodus gilt weiterhin: Nur
freigegebene Versionen werden ausgeführt. Ohne Auftragsmodus gilt der programmierte Ablauf einschließlich seiner
Wiederholungen; es wird kein zusätzliches Prüflingslimit gesetzt. In der Ansicht „Zwei Prüfplätze“ bleibt
der gemeinsame FA Pflicht; ein festes Prüfprogramm am ersten Platz ersetzt nur die Zuordnung nach dem
FA-Scan (auch wenn alle anderen Auswahlmethoden deaktiviert sind). Beide Seiten prüfen dasselbe Programm
mit dem eingegebenen gemeinsamen Auftrag und erfassen ihre Seriennummer unabhängig. Gut- und Schlechtmuster werden ebenfalls mit dem fest konfigurierten Prüfprogramm geprüft, jeweils als einzelne Referenzprüfung.


## Release-Meldungen nach einem Softwareupdate

Eine Prüfprogramm-Freigabe hält die Versionen und Prüfsummen ihrer Laufzeitumgebung
fest. Ein Update der Testumgebung kann diese Komponenten ändern. Die zentrale
Release-Liste lädt nur Metadaten. Erst beim Öffnen für einen Prüfstart oder bei
der Übernahme einer neuen Version des laufenden Programms werden das betreffende
Paket und seine Laufzeit geprüft. Ein neuer, von der installierten Testumgebung
nicht unterstützter Baustein oder eine abweichende Laufzeit in einem anderen
Programm verhindert weder die Auswahl noch den Start eines kompatiblen Programms.
Die Fehlermeldung nennt das betroffene Programm und seine Version.

Bei einer bestätigten Laufzeitabweichung den bisherigen Prüfablauf unter der neuen
Software überprüfen, einen Entwurf mit neuer Prüfprogramm-Version anlegen, die
Entwicklungsprüfung durchführen und ausdrücklich freigeben. Bestehende Pakete bleiben
unverändert. Die Laufzeit- und Integritätsprüfung des ausgewählten Pakets bleibt verbindlich.
Globale Ablagefehler wie eine unerreichbare Datenbank werden weiterhin in der Release-Ansicht gemeldet.


## Automatische Anpassung an Monitor und Fenster

Das Hauptfenster passt seine Ansicht automatisch an die verfügbare Fensterfläche
und die Arbeitsfläche seines aktuellen Monitors an. Beim Verschieben zwischen
Monitoren wird der Monitor verwendet, auf dem der größte Teil des Fensters liegt.
Ein fest ausgewähltes „Display 1“ ist dafür nicht maßgeblich. Taskleiste und die
Windows-Skalierung des aktuellen Fenstermonitors werden berücksichtigt.

Bei wenig Platz werden Text, Abstände und Bedienelemente gemeinsam kompakter.
Auf großen Flächen bleibt die normale Schriftgröße erhalten und die Arbeitsbereiche
bekommen mehr Platz. Auch ein manuell kleiner gezogenes Fenster wird berücksichtigt.
Die zusätzliche Layoutskalierung liegt zwischen 65 und 100 Prozent; die persönliche
Windows-DPI-Skalierung kommt unabhängig davon hinzu. Bei noch kleineren Flächen
sind die Inhalte scrollbar, damit Steuerelemente erreichbar bleiben. Beim Start
und beim Wechsel auf eine kleinere Arbeitsfläche wird ein normales Fenster auf
die verfügbare Größe begrenzt. Eine zusätzliche Konfiguration ist nicht erforderlich.


## Lokale Benutzer einrichten und Aussperrung vermeiden

Die lokale Anmeldung ist eine ausdrücklich aktivierte **Entwicklungssimulation ohne
Passwortprüfung**. Für bestätigte Firmenkonten im Produktivbetrieb Microsoft Entra
verwenden. „M. Weber“ ist ein vorausgefüllter Simulationsname, kein festes
Administratorkonto.

Bei der ersten Anmeldung wird das aktuelle Entwicklerkonto für die erste
Zugangskonfiguration vorgeschlagen. Es muss beim Speichern sein Recht **Entwickeln**
behalten. Ein Speicherversuch, der ihm dieses Recht innerhalb derselben Anmeldeart
entzieht, wird vor dem Schreiben abgelehnt; Datei und Sitzung bleiben unverändert.
Zum Entfernen des ursprünglichen Kontos zuerst ein weiteres Entwicklerkonto
speichern, sich damit anmelden und danach das alte Konto entfernen.

Lokale Namen wie `Tester` werden als `tester@simuliert.local` gespeichert.
Ungültige und nach der Normalisierung doppelte Anmeldenamen werden abgelehnt.
Beim Speichern im lokalen Entwicklungsmodus wird die ausdrücklich lokale
Konfiguration festgehalten. Nach einem Neustart im Anmeldefenster den zugeordneten
Namen eingeben und **Lokal anmelden (Entwicklungsmodus)** wählen. Es gelten dann
nur dessen gespeicherte Rechte. Unbekannte Konten erhalten keinen Zugang.

### Bereits ausgesperrte ältere lokale Testinstallation wiederherstellen

Diese Schritte gelten ab der korrigierten Softwareversion und nur für eine lokale
Testinstallation. Die maschinenweite Zugangsdatei liegt unter
`%ProgramData%\Testumgebung\zugang.json`; ein Zurücksetzen der paketbezogenen
App-Daten über Windows setzt diese Datei nicht zuverlässig zurück.

1. Die Software schließen. Ein berechtigter Windows-Administrator erstellt zuerst
   eine separate Sicherung von `zugang.json`; vorhandene Sicherungen beibehalten.
2. Bei einer bewusst lokalen Konfiguration ohne Client-ID und Mandanten-ID,
   mit Rechtequelle `Lokal` und einem vorgesehenen Benutzer mit `develop: true`,
   auf oberster JSON-Ebene `"allowLocalDevelopment": true` ergänzen. Die
   Benutzerliste und die vorgesehenen Rechte beibehalten; den gespeicherten
   Anmeldenamen prüfen. Für lokale Namenseingabe muss er dem normalisierten
   Namen entsprechen, beispielsweise `tester@simuliert.local`.
3. Mit der korrigierten Version starten, genau dieses Konto eingeben und die
   lokale Entwicklung im Anmeldefenster ausdrücklich aktivieren.

Bei einer Entra-Produktivkonfiguration stattdessen die Firmenanmeldung und deren
Rechtezuordnung administrativ korrigieren. Der lokale Schalter wird bei Entra-
Einstellungen, beschädigter Konfiguration oder fehlendem Entwicklerkonto nicht
als Wiederherstellungszugang angeboten. Es gibt keinen automatischen
Administrator-Fallback auf „M. Weber“.


## Sicherer Start und begrenztes Beenden (P0-5)

Vor der Startfreigabe initialisiert die Windows-Anwendung alle konfigurierten realen Geräte, einschließlich bisher unbenutzter Geräte. Sie versucht parallel deren sicheren Zustand herzustellen; Konstruktion und Abschaltung erhalten das konfigurierte Gerätebudget (Standard fünf Sekunden). Simulationen werden dabei nicht als reale Hardware geöffnet. Dies verändert bewusst Ausgänge, anders als „Gerät testen“.

Benutzerdefinierte Geräteprofile werden vorher aus den intakten Freigabepaketen der zugeordneten Produktionsprogramme geladen; ohne eindeutige Programmzuordnung werden die jeweils neuesten freigegebenen Programme berücksichtigt. Dieser vorbereitende Zugriff hat zehn Sekunden Zeit und benötigt weder eine Programmaktivierung noch eine passende Python-Umgebung. Widersprüchliche Profile werden nicht willkürlich ausgewählt. Fehlende oder beschädigte Profile führen beim betroffenen Gerät zu einer nicht bestätigten Startabschaltung; die übrigen Geräte werden trotzdem abgeschaltet.

Jeder Prüfplatz zeigt das Ergebnis. Nicht bestätigte Geräte sperren die betroffenen Plätze. Der Werker muss die Anlage prüfen und eine Begründung zur Quittierung eingeben. Benutzer und Begründung erscheinen im Prüfplatzprotokoll, im Freigabe-Audit (soweit eingerichtet) und als Diagnoseeintrag. Quittierung bedeutet ausdrücklich keine Abschaltbestätigung. Läuft ein abgelaufener Treiberaufruf tatsächlich noch, bleibt zusätzlich die Gerätesperre aus P0-4 bestehen. Unvollständige Läufe aus `RunJournal.FindIncomplete()` werden als Hinweis auf einen vorherigen Abbruch, Absturz oder Stromausfall angezeigt.

Beim normalen Beenden und nach einem Dispatcher-Fehler werden alle Prüfplätze abgebrochen. Die Anwendung wartet höchstens **30 Sekunden** auf Abschluss und Speicherung. „Jetzt abschalten und beenden“ überspringt dieses Warten, nicht den Abschaltversuch. Danach folgt immer der sichere Zustand mit fünf Sekunden je Gerät und einem äußeren Wartebudget von sechs Sekunden. Die anschließend unabhängig gestarteten Bereinigungen erhalten zusammen drei Sekunden. Bei Problemen bleibt die Meldung noch zwei Sekunden sichtbar und wird im Fehlerprotokoll festgehalten. Kein modaler Fehlerdialog verhindert das Beenden. Nach abgeschlossener oder abgelaufener Bereinigung beendet die produktive Anwendung den Prozess ausdrücklich, damit auch fremde Vordergrundthreads das Beenden nicht verhindern. Hängende Schritte dürfen keine weitere Prüfung starten. Die genannten Werte sind Standardwerte; die PC-Einstellungen zur Notabschaltung bestimmen Abbruch-, Geräte- und Prozessbudgets.

Eine unbehandelte Ausnahme auf einem Hintergrundthread löst einen Abschaltversuch mit **drei Sekunden Gesamtbudget** aus. Jedes bereits angelegte Gerät erhält einen eigenen Hintergrundthread; die Geräte teilen ein inneres Budget von 2,5 Sekunden. Native DAQ-/VISA-/Seriell-Aufrufe und die TCP-SCPI-Kommunikation werden in diesem Pfad unmittelbar auf diesen Threads ausgeführt, auch wenn der Threadpool vollständig belegt ist. Die Diagnose wird unabhängig versucht, damit ein langsames Protokollziel nicht die Abschaltung verhindert. Danach darf der Prozess regulär durch die Laufzeit beendet werden. Unbeobachtete Task-Ausnahmen werden nur protokolliert und als beobachtet markiert. Bei Windows-Abmeldung oder Herunterfahren werden Prüfungen abgebrochen und derselbe kurze Abschaltversuch ausgeführt; die Abmeldung wird nicht dauerhaft verhindert.

Prozess-Kill im Task-Manager, Stromverlust oder ein bereits blockierter nativer Treiber können keine erfolgreiche Softwareabschaltung garantieren. Ein spätes Treiberergebnis ersetzt keine Bestätigung innerhalb des Budgets. Beim nächsten Programmstart wird daher erneut abgeschaltet. Hardwareseitige Not-Halt- und sichere Ausgangszustände bleiben erforderlich. Ergebnisdateien und Datenbankbewertungen werden nicht nachträglich als erfolgreicher Abschluss umgeschrieben; unvollständige Journale bleiben zur Wiederherstellung erhalten.

## PC-weite Notabschaltung und Zeitvorgaben (P1-1)

Unter Einstellungen → Sicherheit werden mit Recht **Verwalten** die PC-weiten
Zeiten bearbeitet. Gespeichert wird wie beim Schleifenwächter über die geschützte
Prüfplatzkonfiguration, nur im Leerlauf. Vorhandene PC-Dateien ohne diesen Abschnitt
erhalten sichere Standardwerte. Prüfprogrammdateien und Freigabe-Prüfsummen ändern
sich dadurch nicht. Jeder Lauf behält einen unveränderlichen Snapshot seiner
Startwerte; laufende Prüfungen übernehmen keine nachträgliche Änderung.

| JSON unter `sicherheit.notabschaltung` | Standard in Sekunden | Verwendung |
| --- | ---: | --- |
| `oberflaecheOhneAntwort` | 5 | Vorbereitet für die automatische Oberflächenüberwachung |
| `karenzNachAbbruch` | 3 | Vorbereitet für die automatische Abbruch-Eskalation |
| `abbruchHoechstdauer` | 30 | Warten auf normalen Abbruch und Speicherung beim Beenden |
| `gesamtbudget` | 15 | Äußeres Budget der PC-weiten Notabschaltung |
| `jeGeraet` | 5 | Gerätebudget für Abschaltversuche und Startprüfung |
| `gnadenfristProzesse` | 2 | Wartefrist nach dem Anstoßen der Prozessbeendigung vor dem zweiten Abschaltversuch |

Die Werte müssen ganze Sekunden von 1 bis 3600 sein; Karenz und Prozess-Gnadenfrist
erlauben 0 bis 300. Karenz darf die Abbruchhöchstdauer nicht übersteigen. Das
Gesamtbudget muss mindestens zwei Gerätebudgets plus Prozess-Gnadenfrist und eine
Sekunde Reserve umfassen. Beim normalen Beenden beträgt die äußere Gerätewartezeit
Gerätebudget plus eine Sekunde, die Bereinigungswartezeit Prozess-Gnadenfrist plus
eine Sekunde. Die kurzen Absturz-/Abmeldeversuche aus P0-5 behalten ihre äußere
Drei-Sekunden-Grenze.

Die PC-weite Notabschaltung läuft auf einem eigenen Thread. Sie sperrt sofort
alle Plätze und den Gerätepool, fängt weitere Hardware- und Worker-Aufrufe alter
Laufkontexte ab, gibt alte Ressourcenreservierungen frei und hängt die Läufe mit
ERROR ab. Sie wartet weder auf einen nicht kooperativen Schritt noch auf dessen
Exit-Gruppen. Geräteabschaltung und Beendigung registrierter Code-Worker sowie
laufgebundener Prozesssitzungen werden unabhängig angestoßen; nach der Gnadenfrist
folgt ein zweiter Abschaltversuch. Beide Versuche und unbestätigte Vorgänge werden
protokolliert. Eine blockierende Diagnoseausgabe blockiert die Abschaltung nicht.

Die Auslösung „Notabschaltung auslösen“ ist im Entwicklungsmodus, bei reiner
Simulationskonfiguration und während eines Simulationslaufs verfügbar. Ohne
Rückfrage wirkt sie auf den gesamten PC, einschließlich gemeinsam genutzter
Geräte. Eine begründete Quittierung gibt die PC-Sperre für alle Plätze frei;
weiterhin laufende Geräteaufrufe bleiben zusätzlich gesperrt. Spätere Ergebnisse
abgehängter Läufe werden nicht erneut gespeichert.

Auch ein synchron blockierender Schritt wird auf einer unabhängigen
Ausführungsgrenze gestartet, damit Hauptlauf und gezielte Debug-Ausführung mit
ERROR zurückkehren können, bevor der Schritt reagiert. Beim Beenden wartet die
Anwendung innerhalb des Notabschaltbudgets noch auf den Abschaltabschluss und
bereits angestoßene Ergebnisspeicherungen. Das gilt auch nach einer Quittierung;
der abgehängte Schritt selbst wird dabei nicht abgewartet.

Erweiterungspunkte für Hardware-Herzschlag und Abbruch laufender Gerätezugriffe
sind vorhanden. Automatische Oberflächenüberwachung, ESC-Anbindung und vollständiger
Prozesskatalog folgen in den anschließenden P1-Arbeiten; ein geordneter frei
konfigurierbarer Notabschaltzustand folgt separat. Der aktuelle Notabschaltzustand
ist der sichere Zustand aller bereits angelegten Geräte.
## Geordnete Abschaltsequenz je Prüfplatz

In `pruefplaetze.json` kann jeder Prüfplatz unter `abschaltsequenz` eine eigene Abschaltung festlegen. Diese
Rechnerkonfiguration gehört zum Prüfplatz, nicht zum geöffneten Prüfprogramm. Die Konfiguration wird unter Einstellungen → Sicherheit → Abschaltsequenz je Prüfplatz bearbeitet, validiert und separat getestet. Siehe [Einrichtung und Test](handbuch/abschaltsequenz.md).

`schritte` enthält `art`, `gruppe`, `zeitbudget` (Sekunden) und `beiFehler` (`Weiter` oder `Notabschaltung`).
Alle Schritte derselben ganzzahligen Gruppe starten parallel. Erst nach ihrem Abschluss bzw. Zeitlimit beginnt
die nächste Gruppe, aufsteigend nach Gruppennummer. Ein einzelner Fehler oder ein Treiber, der das Abbruchtoken
ignoriert, verhindert spätere Gruppen nicht. Späte Abschlüsse werden protokolliert und heben keine Sperre auf.

| Art | Zusätzliche Felder | Bestätigung |
|---|---|---|
| `GeraetSicher` | `geraet`: zugeordnete Geräte-ID | Bestehender sicherer Zustand des Treibers, kein Messnachweis. |
| `Setzen` | `ressource`: Zuordnungsname, `wert` | Schreibauftrag erfolgreich; noch kein Messnachweis. |
| `Pruefen` | `ressource`, `bedingung`, `wert`, optional `toleranz` | Ein Messwert muss sofort die Bedingung erfüllen. |
| `WartenBis` | wie `Pruefen`, zusätzlich `intervall` in Sekunden (Standard 0,1) | Zyklische Messung bis zur Bedingung oder zum Schrittzeitlimit. |
| `Warten` | `dauer` in Sekunden | Wartezeit innerhalb des Schrittbudgets verstrichen. |

Bedingungen sind `<`, `<=`, `>`, `>=` und `=`. Bei `=` gilt die absolute `toleranz` (Standard 0);
ungültige oder nicht endliche Messwerte bestätigen keinen Zustand. Messprüfungen und Warteprüfungen melden
den zuletzt gemessenen Wert auch bei einem Fehler oder Zeitlimit.

Beispiel eines Abschnitts eines Prüfplatzes (die Ressourcen und Geräte müssen in dessen Zuordnung existieren):

```json
"abschaltsequenz": {
  "schritte": [
    { "name": "Quelle aus", "art": "GeraetSicher", "geraet": "quelle", "gruppe": 0, "zeitbudget": 2 },
    { "name": "Entladung an", "art": "Setzen", "ressource": "Entladung", "wert": 1, "gruppe": 1, "zeitbudget": 0.5 },
    { "name": "Spannung abwarten", "art": "WartenBis", "ressource": "Prueflingsspannung", "bedingung": "<", "wert": 5, "intervall": 0.1, "gruppe": 2, "zeitbudget": 10, "beiFehler": "Notabschaltung" },
    { "name": "Prüfling trennen", "art": "Setzen", "ressource": "Prueflingsrelais", "wert": 0, "gruppe": 3, "zeitbudget": 0.5 }
  ],
  "abschliessendAlleGeraete": true
}
```

`abschliessendAlleGeraete` ist standardmäßig `true`: nach der geordneten Sequenz folgt der sichere Zustand aller
Geräte des Platzes als Sicherheitsnetz. Bei `false` ist die Sequenz allein verantwortlich; die globale Abschaltung
überschreibt diesen Zustand nicht nachträglich. Geräte ohne Prüfplatzzuordnung erhalten weiterhin den globalen
Abschaltversuch. Ohne `abschaltsequenz` bleibt die bisherige Geräteabschaltung erhalten.
Bei einer globalen Abschaltung überlässt ein Platz ohne eigene Sequenz gemeinsam genutzte Geräte dem Platz mit
konfigurierter Sequenz. Gepoolte Simulationsgeräte werden ebenfalls nur über diesen Geräteabschaltpfad behandelt.

Für die Budgetprüfung zählt die Summe des größten Schrittbudgets jeder Gruppe, zuzüglich `JeGeraet` für das
aktivierte Sicherheitsnetz. Zwei volle Durchläufe müssen einschließlich Vorbereitungs- und Prozessreserven in
`Sicherheit.Notabschaltung.Gesamtbudget` passen. Reserviert werden drei Sekunden für Herzschlag/Abhängen,
Zugriffsabbruch und Preemption sowie 0,1 Sekunden Ablaufreserve pro Durchlauf. Die Prozessbeendigung hat
`GnadenfristProzesse + 3` Sekunden; da sie mit dem ersten Durchlauf parallel läuft, zählt hier der größere der beiden
Zeitansätze. Ein Durchlauf berücksichtigt mindestens `JeGeraet` auch für übrige Adapter. Das erforderliche
Gesamtbudget wird auf volle Sekunden aufgerundet. Andernfalls wird das Speichern abgelehnt und das erforderliche
Mindestbudget genannt. Das Beispiel benötigt bei `JeGeraet = 2` und `GnadenfristProzesse = 2` mindestens 34 Sekunden.

Die Sequenz läuft nach den Exit-Gruppen bei normalem Ende, Fehlerende und Werkerabbruch sowie beim Programmstart
und Beenden. Bei PC-Notabschaltung läuft sie für alle Plätze parallel in beiden Abschaltdurchläufen; Exit-Gruppen
des Prüfprogramms werden dabei weiterhin übersprungen. App-Absturz und Abmeldung versuchen denselben Notfallpfad
innerhalb ihres kurzen Gesamtbudgets. Im normalen Modus werden gemeinsame Geräte ausgelassen, wenn ein anderer
laufender Prüfplatz sie benötigt; im Notfall werden sie immer angesprochen.

Ein fehlgeschlagener Schritt mit `beiFehler: Notabschaltung` löst im normalen Modus die PC-weite Notabschaltung
mit Ursache „Abschaltsequenz … nicht bestätigt“ aus. Im Notfallmodus wird nur weitergemacht. Nicht bestätigte
Abschaltungen sperren den Platz auch ohne eigene Sequenz. Die Sperre wird nur durch einen Werker mit Begründung
quittiert und protokolliert; noch laufende Gerätezugriffe bleiben selbst danach bis zu ihrem tatsächlichen Ende gesperrt.

Jeder Schritt erscheint im Stationsprotokoll. Die Abschaltdiagnostik des Laufendes wird dem letzten Prüflingsergebnis
als `Diagnostic` mit Ergebnis und gegebenenfalls Messwert angehängt, bevor dieses gespeichert wird. Frühere
Prüflingsergebnisse werden spätestens beim Start des nächsten Prüflings weitergegeben. Start-/App-Abschaltungen
ohne zugehörigen Prüflingslauf erzeugen keine künstlichen Prüfergebnisse.

## Maximale Einschaltdauer je Ausgang (P3-2)

Unter **Prüfplatzkonfiguration → Geräte und Signale** kann eine Person mit Recht **Verwalten**
für jeden schreibbaren Kanal die Spalten **Max. Ein [s]** und **Ein wenn >** einstellen.
Leer in der ersten Spalte bedeutet keine Zeitüberwachung. Ein positiver Wert bis 2147483647 s
aktiviert die Überwachung. Ist die zweite Spalte leer, gilt ein erfolgreicher Schreibwert
ungleich 0 als „ein“; andernfalls nur ein Wert strikt größer als der angegebenen Schwelle
(in der Einheit des Kanals). Für Schaltausgänge die tatsächliche Ausgangsfreigabe (z. B.
`CH1:OUT`) überwachen, nicht den Spannungssollwert `CH1`, der auch bei ausgeschaltetem
Netzteil gesetzt bleiben kann. Bei einer Kurvenausgabe zählt ein erfolgreicher Start unabhängig
von der Schwelle; ein erfolgreicher Stopp beendet die Überwachung der Kurvenausgabe.

Beispiel in der rechnerlokalen `pruefplaetze.json`:

```json
{ "name": "PrueflingVersorgung", "device": "netzteil", "channel": "CH1:OUT",
  "requiresLock": true, "maxEinschaltdauer": 3 }
```

Im Prüfplatzbetrieb mit Gerätepool wird die Zeit mit einer monotonen Uhr nach einem erfolgreichen Host-Schreibzugriff erfasst. Reine Projekt- und Bibliotheks-Simulationen ohne Prüfplatz-Gerätesteuerung haben keine realen Ausgänge.
Erneutes Einschalten oder Schreiben eines anderen Ein-Werts startet die Zeit **nicht** neu.
Auch Codebausteine mit Host-Schreibzugriffen, Kurvenstart/-stopp und Abschaltsequenzen
werden berücksichtigt. Gemeinsame Geräte und Namen für denselben konfigurierten Kanal
verwenden dieselbe Zeit; lokale Simulationen bleiben getrennt. Haben mehrere Zuordnungen
auf denselben physischen Kanal ein Limit, müssen diese einschließlich Ein-Bedingung
übereinstimmen. Das Speichern widersprüchlicher Werte wird verweigert. Änderungen sind
im Audit-Log nachvollziehbar. Die Konfiguration kann nicht ausgetauscht werden, solange
ein überwachter Kanal noch als eingeschaltet gilt.

Bei 80 % erscheint (soweit die 250-ms-Abtastung den Bereich erfasst) einmal je
Einschaltvorgang ein Hinweis im Stationsprotokoll. An der Grenze löst der unabhängige
Watchdog die PC-weite Notabschaltung aus, auch bei Pause, Debug-Pause, Werkerdialog,
Abschaltsequenz oder ohne laufende Prüfung. Die Meldung nennt den auslösenden Namen,
Prüfplatz, Dauer und Limit. Erst ein erfolgreicher Aus-Schreibzugriff, Kurvenstopp oder
bestätigter sicherer Zustand setzt die entsprechende Zeit zurück; ein fehlgeschlagener
Abschaltversuch gilt nicht als Bestätigung. Bleibt ein abgelaufenes Limit unbestätigt, löst die Überwachung nach einer Quittierung erneut aus.

**Grenzen:** Das Limit ist eine softwareseitige Überwachung erfolgreicher, über den Host
vermittelter Befehle, keine direkte Strom- oder Spannungsmessung. Ein externer Prozess,
direkte VISA-/Socket-Zugriffe (auch aus Codebausteinen), Gerätebedienung am Frontpanel
und Gerätefehler sind nicht vollständig erfasst. Bei einem nicht bestätigten Einschaltbefehl
kann das Gerät bereits eingeschaltet sein. Ein noch versorgtes Gerät nach einem Kurvenstopp
(z. B. ein DAQ-Ausgang, der seinen letzten Wert hält) muss ausdrücklich in den sicheren
Zustand gebracht werden. Reaktionszeit des Watchdogs und Dauer des Abschaltversuchs sind
nicht gleichbedeutend mit dem tatsächlichen Strom-Abschaltzeitpunkt. Für Schäden oder
Gefahren durch zu lange Energiezufuhr ist eine unabhängige, hardwareseitige Zeit-/Energiegrenze
und sichere Abschaltung erforderlich. Geräteinterne Möglichkeiten siehe [Geräte](geraete.md#einschaltdauer-und-geräteinterner-watchdog-p3-2).
