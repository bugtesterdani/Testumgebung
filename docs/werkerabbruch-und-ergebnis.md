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
Automatische Oberflächenüberwachung und ESC-Anbindung sind nachfolgende
Erweiterungen; dieser Stand stellt deren zentrale Notabschaltung bereit.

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
