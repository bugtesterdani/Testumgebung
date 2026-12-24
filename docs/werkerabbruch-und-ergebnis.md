# Werkerabbruch und Gesamtstatus ABORT

Bricht der Werker einen begonnenen Prüflingstest ab, lautet dessen Gesamtstatus **ABORT**. Das gilt auch dann, wenn einzelne bereits ausgeführte Schritte PASS, FAIL oder ERROR geliefert haben. Exit-/Aufräumfolgen laufen weiterhin nach den vorhandenen Abbruchregeln.

Die Werkeransicht, Ergebnisansicht, das Abschlussprotokoll und Einzelberichte/CSV zeigen ABORT. Bereits abgeschlossene Prüflinge eines laufenden Fertigungsauftrags werden nicht rückwirkend geändert. Noch nicht begonnene Prüflingstests erhalten dadurch kein erfundenes Ergebnis.

Abgebrochene Läufe zählen in der Auswertung ausschließlich zur Kategorie ABORT, nicht zusätzlich zu PASS/FAIL/ERROR/NRESULT. Die Ausbeute bleibt der Anteil der PASS-Läufe an allen ausgewählten Läufen. Vorhandene Messwerte und Schrittfehler bleiben zur Diagnose und Messwertauswertung erhalten.

## PC-weite Notabschaltung

Die Notabschaltung ist ein eigener Ablauf: Sie betrifft alle Prüfplätze dieses PCs
und gemeinsame Geräte, wartet nicht auf den laufenden Schritt und überspringt
alle noch nicht gestarteten Exit-Gruppen. Bereits laufende Exit-Phasen werden
abgebrochen. Alte Laufkontexte verlieren dauerhaft ihren Gerätezugriff, auch wenn
ein hängender Schritt später wiederkehrt. Ein späteres Ergebnis wird protokolliert
und nicht ein zweites Mal gespeichert.

Aktive Prüflingstests werden einmalig mit Bewertung **ERROR** und einer Diagnose
„Notabschaltung: …“ abgeschlossen. Bei System-/Testauslösung bleibt das
Werkerabbruchkennzeichen aus. Bei manueller Auslösung oder künftig ESC ist es
gesetzt; der bestehende Gesamtstatus ist dann **ABORT**, mit Bewertung ERROR.
Neue Datenbankfelder sind dafür nicht erforderlich. Bereits abgeschlossene
Prüflinge werden nicht rückwirkend geändert.

Die Abschaltversuche und die Beendigung registrierter Code-Worker beziehungsweise
laufgebundener Prozesssitzungen laufen auf eigenen Threads. Nach der
Prozess-Gnadenfrist erfolgt ein zweiter Abschaltversuch. Nicht bestätigte Geräte
und Vorgänge erscheinen im Banner und Fehlerprotokoll.

Alle Plätze und der Gerätepool bleiben bis zur begründeten Quittierung gesperrt.
**Eine Quittierung gilt PC-weit**; Benutzer, Grund und Ursache werden protokolliert
und auditiert. Sie bestätigt keinen unbekannten Geräteausgang. Tatsächlich noch
laufende Abschaltaufrufe behalten zusätzlich ihre Gerätesperre.

Im Entwicklungsmodus (`--development`) und bei einer Simulationskonfiguration
steht „Notabschaltung auslösen“ bereit. Der CLI-Szenarioschlüssel
`emergencyAfterSeconds` löst denselben Ablauf nach verstrichener Echtzeit aus.
Die Desktop-Anwendung überwacht während aktiver Prüfungen automatisch, ob Eingaben
noch verarbeitet werden und ein Werkerabbruch wirkt (siehe unten). Über ESC ist
zusätzlich ein Werkerabbruch beziehungsweise eine unabhängige Notabschaltung möglich;
die Bedienung ist im [Werkerhandbuch](handbuch/werker.md#esc-taste) beschrieben.

## Automatischer Sicherheits-Watchdog

Ein eigener Hintergrundthread überwacht alle laufenden Prüfplätze einschließlich
gezielter Debug-Ausführungen. Er benötigt weder die Oberfläche noch einen freien
Threadpool-Thread. Etwa alle 500 ms fordert er eine Antwort mit derselben Priorität
wie Maus- und Tastatureingaben an. Bleibt diese Antwort länger als
`Sicherheit.Notabschaltung.OberflaecheOhneAntwort` aus (Standard: 5 s), löst er sofort
und ohne Rückfrage die PC-weite Notabschaltung aus.

Ein Werkerabbruch wird unmittelbar am Lauf erfasst, bevor die Abbruchanzeige
aktualisiert wird. Startet nach `KarenzNachAbbruch` (Standard: 3 s) noch ein regulärer
Schritt, wird ebenfalls notabgeschaltet. Exit-Schritte zählen dabei nicht mit.
Ist der Lauf nach `AbbruchHoechstdauer` (Standard: 30 s) weiterhin aktiv, wird auch
ohne weitere Schrittstarts abgeschaltet. Ein tatsächlich geöffneter nativer Werkerdialog
mit Antwortpflicht in einer seriellen Exit-Gruppe darf jedoch nach einem normalen
Werkerabbruch länger auf die Antwort warten. Nur die bestätigte Wartezeit wird aus der
Abbruchhöchstdauer herausgerechnet; nach Antwort oder Abbruch läuft die verbleibende
Frist weiter. Beim Werkerabbruch wird eine vorhandene HTML-Werkeransicht für die normale
native Exit-Bedienung ausgeblendet; auch diese Bestätigungen können warten. Parallele
Zweige, offene Gerätezugriffe und tatsächliche HTML-Nachrichten werden dadurch nicht ausgenommen. Die Werte stammen aus den beim Laufstart übernommenen
Sicherheitseinstellungen; erneute Klicks verlängern die Frist nicht. Die PC-weite
Notabschaltung (auch Not-Aus), die Überwachung der Oberfläche, Ausgangszeitlimits und
Schrittzeitlimits bleiben unverändert aktiv. Der Dialog ist kein Nachweis eines sicheren
Gerätezustands; die Verantwortung für die Reihenfolge der normalen Exit-Schritte bleibt
beim freigegebenen Prüfprogramm.

Im Leerlauf und während Debug-Pausen erfolgt keine Auslösung. Debug-Pausen zählen
nicht zur Abbruchfrist. Andere gleichzeitig laufende Plätze bleiben überwacht.
Normale Werkerdialoge und modale Fenster beantworten die Prüfsignale über ihre
Nachrichtenschleife und gelten deshalb nicht als blockierte Oberfläche.

Nach den Abschaltversuchen wird unter `%LOCALAPPDATA%\Testumgebung\diagnose` eine
Datei `notabschaltung-{Zeit}-{Kennung}.json` geschrieben. Sie enthält Ursache,
Wartezeit des Eingabe-Prüfsignals, Anwendungs- und Programmversion, Rückstau der
Anzeige je Platz, Ausführungsstack samt aktuellem Schritt und die zum Auslösezeitpunkt
offenen Gerätezugriffe mit Gerät, Operation und Beginn. Das Schreiben hat ein eigenes
Zeitbudget von 1 s; ein Schreibfehler wird protokolliert und verhindert die
Notabschaltung nicht. Sobald die Oberfläche wieder reagiert, zeigt das bestehende
Notabschaltungsbanner die Ursache. Die begründete Quittierung bleibt PC-weit nötig.

## Schritt-Zeitlimit

Jeder Baustein besitzt unter „Ende und Exit“ die allgemeine Eigenschaft **Maximale Dauer [s]**.
Ein leerer Wert übernimmt den PC-weiten Standard unter Einstellungen → Sicherheit · Schrittlimit;
ein explizites 0 deaktiviert das Limit für diesen Schritt. Der Standard ist 0. Die Einstellungen
werden mit Verwalten-Recht gespeichert; laufende Prüfungen behalten ihren Startwert.
Ohne eigenen Wert bleibt die Projektdatei unverändert.

Nur aktive Schrittzeit zählt. Werkerdialoge mit Antwortpflicht und Debug-Pausen unterbrechen die
Zeitmessung. Anzeige ohne Antwortpflicht zählt weiterhin zur Arbeitszeit. Bei grafischen Gruppenbausteinen
gilt das Zeitlimit auch für die aufgerufenen Schritte; ein Werkerdialog pausiert die gesamte aufrufende
Kette, nicht jedoch unabhängige parallele Schritte.
Nach Ablauf des Limits fordert die Engine nur den Abbruch dieses Schritts an. Der Schritt erhält
ERROR mit der Zeitlimit-Meldung; im Prüfling werden reguläre Folgeschritte übersprungen und
die Prüflings-Exit-Gruppe ausgeführt. Das ist kein Werkerabbruch und erzeugt kein WERROR.
Wenn der Schritt nach der konfigurierten Karenz nicht zurückkehrt, löst der Sicherheits-Watchdog
die PC-weite Notabschaltung aus. Der normale Exit-Pfad darf dabei nicht mehr auf einen hängenden
Schritt warten.

Schrittlimit und Schleifenwächter schreiben zusätzlich unter
`%LOCALAPPDATA%\Testumgebung\diagnose` die Dateien `schrittlimit-*.json` bzw.
`schleifenwaechter-*.json`. Sie enthalten Auslöser, Programm, Version, Schritt bzw. Gruppe,
Ausführungsstack und offene Gerätezugriffe. Die Schreibaufträge laufen außerhalb des Laufs
mit eigenem Zeitbudget. Schreibfehler werden protokolliert und beeinflussen den Lauf nicht.

Maximale Einschaltdauern werden separat ergänzt. Weitere Auslöser können über
`ISafetyWatchdogRule` ergänzt werden; diese Regeln lesen veröffentlichte Zustände ohne blockierende Zugriffe.

## Speicherung und ältere Ergebnisse

Die bestehende Trennung zwischen fachlicher Bewertung und Werkerabbruch bleibt erhalten. In Ergebnisdateien steht zusätzlich der explizite Gesamtstatus `status: ABORT`; die bisherige `rating`-Bewertung und das Abbruchkennzeichen `werror` werden nicht gelöscht. JSON-Serialisierungen des Laufstatus enthalten `Outcome: ABORT`.

In der Datenbank wird weiterhin das vorhandene Abbruchkennzeichen `tu_runs.werror` gespeichert. Beim Laden bildet die Anwendung daraus den Gesamtstatus ABORT. Es ist kein Schema-Upgrade erforderlich. Direkte SQL-Auswertungen können den Gesamtstatus so bilden:

```sql
SELECT run_id,
       CASE WHEN werror <> 0 THEN 'ABORT' ELSE rating END AS status,
       rating AS bewertung_vor_abbruch
FROM tu_runs;
```

Auch ältere Ergebnisdateien und Datenbankeinträge mit `werror` werden als ABORT angezeigt. Ihre vorhandenen Messwerte und Dateiprüfsummen werden dadurch nicht umgeschrieben. Ein wiederhergestellter Lauf nach Software-/Rechnerabsturz wird weiterhin als ERROR behandelt, wenn kein Werkerabbruch nachgewiesen ist.

## Kommandozeilenszenarien

Für den Lauf und die erwarteten Prüflingsergebnisse kann `ABORT` angegeben werden. Bestehende Erwartungen wie `PASS + WERROR` bleiben als zusätzliche Prüfung der Bewertung vor dem Abbruch unterstützt. ABORT ist ein Gesamtstatus, keine neue Schrittbewertung; die Rangfolge NRESULT < PASS < FAIL < ERROR bleibt erhalten.
## Abschaltsequenz und nicht bestätigter Zustand

Nach den Abschluss-/Exit-Gruppen läuft die am Prüfplatz konfigurierte Abschaltsequenz, beispielsweise Quelle aus,
Entladung zuschalten, Spannung unter 5 V messen und Prüfling trennen. Bei einer PC-weiten Notabschaltung werden
die Exit-Gruppen übersprungen und nur die Prüfplatzabschaltung ausgeführt, in beiden Abschaltversuchen.
Ein Fehler oder Zeitlimit eines Schritts hält spätere Gruppen nicht auf. Das Protokoll nennt Schritt, Ergebnis
und gemessenen Wert; im Ergebnis erscheint dies als Diagnose, ohne die PASS-/FAIL-/ERROR-Bewertung umzudeuten.

Ist die Abschaltung nicht bestätigt, bleibt der Start gesperrt. Anlage und Ausgänge prüfen, eine aussagekräftige
Begründung in der vorhandenen Sicherheitsquittierung eingeben und quittieren. Die Quittierung dokumentiert die
Abweichung und den Werker; sie ersetzt keine Messbestätigung. Ein tatsächlich noch laufender Geräteaufruf kann
weiterhin sperren. Bei PC-Notabschaltung ist außerdem die PC-weite Quittierung erforderlich.
