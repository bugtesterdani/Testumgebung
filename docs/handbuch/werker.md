# Handbuch für Werker

## Überblick

Die Werkeransicht zeigt je Prüfplatz: links die **Ablaufübersicht** (Schritte des aktuellen Prüflings mit Zustand),
in der Mitte den **aktiven Inhalt** (Anweisungen, Bilder, Eingaben), rechts **Bewertung, Kurven und Messwerte**, unten
das **Protokoll**. Die Anordnung kann je Prüfablauf abweichen (z. B. Fortschritt oben, ohne Protokoll).

Oben wählen Sie den **Prüfplatz** (Kachel mit Zustand: Bereit, Läuft, Wartet, Abbruch). Jeder Prüfplatz hat eigenen
Start, eigenen Werkerabbruch und eine eigene Anzeige. Geprüft wird nur mit **freigegebenen** Prüfabläufen
(Kopfzeile „Freigegebene Prüfvorschrift“).

## Prüfen

1. Prüfplatz wählen, **Start** (unten rechts).
2. Ist der **Auswahl-/Auftragsablauf** aktiv, erscheint „Prüfling erfassen“:
   * **Kennung** scannen oder eingeben, **Enter** (oder „Zuordnen“).
   * **Auftrag** eintragen, falls nicht vorbelegt – er bleibt für die folgenden Prüflinge stehen.
   * Grün „Zuordnung eindeutig“: **Start** prüft genau diesen Prüfling.
   * Rot „Keine eindeutige Testzuordnung“: falls angeboten, über die Liste (z. B. „Manuell auswählen“) den passenden Test
     wählen; sonst den Vorgesetzten informieren. Ohne eindeutige Zuordnung startet keine Prüfung.
   * Nach dem Prüfling erscheint die Erfassung wieder für den nächsten Prüfling.
3. Anweisungen in der Mitte befolgen: bestätigen, Auswahl treffen (z. B. „i. O.“/„n. i. O.“) oder Wert eingeben.
   Pflichtfelder sind markiert; Werte außerhalb des erlaubten Bereichs werden abgelehnt.
   Falls im Prüfprogramm Wartemusik hinterlegt ist, endet sie mit einer gültigen Antwort oder einem Abbruch.
   Ein Audiohinweis wegen einer fehlenden Datei verhindert die Eingabe nicht.
4. Ergebnis: **PASS** (grün), **FAIL** (rot), **ERROR** (Fehler im Ablauf/Gerät). **WERROR** bedeutet: Werkerabbruch
   während des Prüflings.

Bei Endlosschleifen zeigt der Fortschritt den aktuellen Prüfling und die Durchlaufzahl, keinen Gesamtprozentsatz.

## Messkurven ansehen

Die native Live-Kurve wird regulär ungefähr zweimal pro Sekunde aktualisiert; der Administrator kann das Intervall ändern. Die erste Kurve, erste Grenzverletzung und der Endstand erscheinen ohne diese zusätzliche Wartezeit. **FAIL festgestellt** bedeutet eine erkannte Grenzverletzung, auch wenn die Aufnahme weiterläuft. Beim nächsten Prüfling wird die vorherige Kurve geleert.

Mit den Haken einzelne Kanäle ausblenden, mit dem Mausrad oder durch Aufziehen in die Kurve hineinzoomen und per Klick den Cursor setzen. Bei vielen eng liegenden Messpunkten sind nur die Linien sichtbar; einzelne Punktmarker erscheinen beim Vergrößern. Das verändert weder die aufgenommenen Daten noch die Bewertung. In der Doppelplatzansicht hat jeder Platz seine eigene Live-Kurve. Eigene HTML-Werkeransichten können eine andere Darstellung verwenden.

## Werkerabbruch

### ESC-Taste

ESC wirkt nur, solange ein Fenster der Testumgebung im Vordergrund ist:

- **Kurz drücken:** Werkerabbruch des gewählten laufenden Prüfplatzes, wie die
  Schaltfläche „Werkerabbruch“. Dies gilt in der Werkeransicht, im Protokoll und
  im Debugger. Im Editor, auf anderen Einstellungsseiten und ohne laufende Prüfung
  wird kein Lauf abgebrochen.
- **Dialog oder Popup offen:** Ein kurzer Druck dient zuerst dessen normaler
  ESC-Funktion und bricht keinen Lauf ab. Auch bestehende Funktionen wie das
  Verlassen der Vollbildübersicht oder das Abbrechen einer Kurvenbearbeitung
  behalten Vorrang.
- **Mindestens 2 Sekunden halten:** sofortige **PC-weite Notabschaltung**, auch im
  Leerlauf oder in einer Debug-Pause. Alle Prüfplätze werden gemeinsam abgeschaltet.
- **ESC bei blockierter Oberfläche:** Ist das Eingabe-Prüfsignal bereits länger
  als eine Sekunde unbeantwortet, löst ESC die PC-weite Notabschaltung aus, ohne
  auf die Oberfläche zu warten.

Die Notabschaltung über ESC zählt als Werkerabbruch. Das Banner nennt den Grund;
die anschließende begründete Quittierung gilt PC-weit. Die Tastenerfassung läuft
auf einem eigenen Thread und benötigt keine zusätzlichen Windows-Rechte.

### PC-weite Notabschaltung

Bei einer PC-weiten Notabschaltung werden alle Prüfplätze gleichzeitig gestoppt.
Die Software wartet nicht auf einen hängenden Schritt und führt keine weiteren
Exit-Gruppen aus. Sie versucht die Geräte abzuschalten und zeigt an jedem Platz
ein rotes Banner mit Ursache und nicht bestätigten Vorgängen. Die Plätze sind
danach gesperrt.

Anlage und gemeinsame Geräte prüfen. Erst danach mit einer nachvollziehbaren
Begründung quittieren. Der Benutzer wird aus der Anmeldung oder dem Windows-Konto
übernommen. Die Schaltfläche nennt ausdrücklich
**PC-weite Notabschaltung**: Eine Quittierung gibt die Sperre aller Plätze frei
und wird protokolliert. Sie ist keine Abschaltbestätigung. Noch tatsächlich
laufende Geräteaufrufe bleiben zusätzlich gesperrt. In der geteilten Ansicht
steht die Quittierung in beiden Prüfplätzen bereit; Verwaltungsrechte sind dafür
nicht erforderlich.

Die manuelle Schaltfläche „Notabschaltung auslösen“ ist zunächst für Entwicklung
und Simulation vorgesehen. Der normale Werkerabbruch bleibt davon getrennt
und behält seine Exit-/Aufräumfolge. Bei Gefahr den hardwareseitigen Not-Halt
der Anlage verwenden.

### Normaler Werkerabbruch und Beenden

Beim Programmstart werden zuerst alle realen Geräte in ihren sicheren Zustand gebracht. Erst danach wird Start freigegeben. Meldet ein Prüfplatz eine nicht bestätigte Startabschaltung, Anlage und Geräte prüfen und die Abweichung mit einer Begründung quittieren. Die Quittierung wird mit Benutzer und Grund protokolliert; sie ist keine Bestätigung, dass der Ausgang tatsächlich sicher ist. Bei noch laufendem Treiberaufruf bleibt das betroffene Gerät trotz Quittierung gesperrt. Hinweise auf unvollständige Läufe aus einer früheren Sitzung beachten.

In der geteilten Werkeransicht stehen Meldung, Begründungsfeld und Quittierung jeweils oben im betroffenen Prüfplatz. Beide Plätze werden getrennt quittiert. Dafür sind keine Entwickler- oder Einstellungsrechte erforderlich.

Beim Beenden wartet das Programm höchstens 30 Sekunden auf Abbruch und Speicherung. Die Schaltfläche **Jetzt abschalten und beenden** verkürzt diese Wartezeit. Anschließend wird immer die Geräteabschaltung versucht. Abschaltfehler werden angezeigt und protokolliert; das Programm bleibt deswegen nicht dauerhaft offen. Nach einem Absturz oder bei Windows-Abmeldung wird ebenfalls ein kurzer Abschaltversuch ausgeführt. Bei einem erzwungenen Prozess-Kill oder Stromausfall kann das Programm selbst nicht mehr abschalten; beim nächsten Start erfolgt die Startabschaltung erneut.


**Werkerabbruch** ist immer sichtbar. Er stoppt die regulären Schritte; danach laufen die Abschlussschritte
(Exit-Gruppen, z. B. Quelle abschalten) von innen nach außen – ihre Liste erscheint in der Mitte. Warten Sie, bis
„Bereit“ angezeigt wird. Bei aktivem Auswahl-/Auftragsablauf beendet der Werkerabbruch auch die Erfassung.

> Der Werkerabbruch ist ein **Software-Abbruch, kein Not-Halt**. Bei Gefahr den Not-Halt der Anlage betätigen.

Nach jedem Lauf werden die Geräte des Prüfplatzes zusätzlich in den sicheren Zustand gebracht (Ausgänge aus).

## Meldungen

| Meldung | Bedeutung / Vorgehen |
|---|---|
| „Wartet auf Ressource …“ | Ein gemeinsames Gerät wird gerade von einem anderen Prüfplatz benutzt – die Prüfung läuft automatisch weiter. |
| „Ergebnis lokal gesichert, Datenbank nicht erreichbar“ | Ergebnis liegt in der Outbox und wird automatisch nachgesendet. Weiterprüfen möglich. |
| „Ergebnisdatei im Wiederherstellungsordner“ | Ergebnisordner (z. B. Netzlaufwerk) nicht erreichbar – Vorgesetzten informieren. |
| „Unvollständige Prüfläufe aus einer früheren Sitzung“ | Nach Absturz/Stromausfall. Betroffene Prüflinge neu prüfen; Entwickler/Administrator entscheidet über die Aufzeichnung. |
| „Start verweigert: Zyklusrisiko …“ | Konfiguration der Prüfplätze passt nicht zusammen – Administrator informieren. |

## Anmelden

Werker müssen sich nicht anmelden. **Anmelden** (oben rechts) ist für Entwickler und Freigeber; laufende Prüfungen
laufen beim Abmelden weiter.

## Sprache der Werkeransicht

Oben im Hauptfenster zwischen **Deutsch** und **English** wechseln. Die Auswahl
gilt für das aktuelle Fenster. Bedienelemente der Werkeransicht und die Start-
und Abbruchleiste ändern ihre Sprache direkt. Prüfprogrammtexte und
Laufmeldungen werden in ihrer vorhandenen Sprache angezeigt.

## Eigene HTML-Werkeransichten

Die Oberfläche kann je Prüfprogramm oder Prüfschritt anders aussehen. Die native Abbruch-Leiste bleibt stets sichtbar. ESC löst wie gewohnt den Werkerabbruch aus; Sicherheitsbanner und Quittierung bleiben nativ. Nach einer Notabschaltung wird die HTML-Ansicht ausgeblendet. Wenn eine Seite ausfällt, erscheint eine native Ersatzansicht. Die Seite steuert keine Geräte direkt; das Prüfprogramm entscheidet, wie Eingaben verarbeitet werden.


Die native Statusanzeige **● Aufzeichnung** bedeutet, dass der Entwickler für diesen Lauf die diagnostische Ablaufaufzeichnung aktiviert hat. Prüfergebnis und Bedienung ändern sich nicht – auch bei HTML-Werkeransichten.
