# Sicherer Gerätezustand nach Laufende und beim Beenden

Nach einem Lauf, Werkerabbruch oder Fehler schaltet die Anwendung die verwendeten Geräte zusätzlich zu den Exit-Gruppen in ihren definierten sicheren Zustand. Gemeinsame Geräte bleiben beim Ende eines einzelnen Prüfplatzes ausgenommen, solange ein anderer Prüfplatz sie noch verwendet. Beim Beenden werden alle angelegten Geräte berücksichtigt.

Jedes Gerät erhält einen eigenen Abschaltauftrag auf einem Hintergrundthread. Alle Aufträge beginnen unabhängig voneinander und erhalten jeweils **5 Sekunden** Zeitbudget sowie ein eigenes Abbruchsignal. Auch ein Treiber, der bereits beim Aufruf synchron blockiert oder das Abbruchsignal ignoriert, hält damit die Abschaltung der übrigen Geräte nicht auf. Die Wartezeit beträgt ungefähr ein Zeitbudget zuzüglich der Aufgabenverwaltung, statt fünf Sekunden je Gerät. Die drei Phasen einer zusammengesetzten AC-Quelle werden ebenfalls unabhängig angestoßen.

Jede nicht bestätigte Abschaltung nennt das Gerät und den Fehler beziehungsweise „Zeitlimit (5 s)“. Die Prüfplatzansicht übernimmt diese Probleme in ihre Meldung und das Protokoll; beim Beenden verhindert eine unbestätigte Abschaltung den erfolgreichen Abschluss und erscheint in der Fehlermeldung. Die bisherigen Ergebnisdateien und Datenbankbewertungen werden dadurch nicht umgeschrieben.

Ein blockierter nativer Geräteaufruf lässt sich nicht zwangsweise beenden. Läuft ein solcher Auftrag später weiter, wird sein späterer Erfolg oder Fehler nur noch über die Diagnoseausgabe (`System.Diagnostics.Trace`) protokolliert. Die zuvor gemeldete unbestätigte Abschaltung bleibt bestehen. Eine Zeitüberschreitung ist deshalb keine Bestätigung, dass der Ausgang tatsächlich abgeschaltet wurde.

SCPI-Treiber für Chroma 61602, ET EAQ und eigene Textgeräte begrenzen auch das Warten auf die Kommunikationssperre. Die beiden Abschaltbefehle von Chroma und ET erhalten jeweils ein frisches, maximal fünf Sekunden gültiges Signal; ein bereits abgebrochenes äußeres Signal bleibt wirksam. DAQmx versucht alle Analogausgänge und konfigurierten sicheren Digitalausgänge auch nach einzelnen Kanalfehlern. LabJack/RedLab begrenzen das Warten auf die gemeinsame Gerätesperre ebenfalls auf fünf Sekunden und beachten das Abbruchsignal.

Die Softwareabschaltung ersetzt keine hardwareseitige Sicherheitsabschaltung. Das Zeitbudget ist vorerst eine Konstante; eine spätere Einstellung ist separat vorgesehen.
