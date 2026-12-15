# Optionaler Hardware-Watchdog (P4-1)

Standardmäßig ist die Funktion deaktiviert. Ein aktivierter PC-weiter Hardware-Watchdog benutzt ausschließlich konfigurierte digitale Ausgänge; diese dürfen nicht in Prüfprogrammen, Ressourcen oder sicheren Ausgangszuordnungen verwendet werden. Das gilt auch für andere Geräte-IDs desselben physischen Kanals. Ein externer, unabhängig ausgelegter Sicherheitskreis ist Voraussetzung. Die Anwendung ist keine zertifizierte Sicherheitssteuerung und ersetzt weder eine Risikobeurteilung noch eine normgerechte, fachlich geprüfte Sicherheitsfunktion.

## Einrichtung

Unter **Einstellungen → Sicherheit · Hardware-Watchdog** (Recht Verwalten) aktivieren. Unterstützt werden NI-DAQmx (auch Nachbildung) sowie LabJack/RedLab-DAQ und deren Nachbildung. Geräte-ID und digitalen Kanal je Zeile als `Gerät=Kanal` angeben. Die Halbperiode beträgt standardmäßig 250 ms (20–5000). Optional einen digitalen Rückmeldekanal und seinen Bereit-Pegel konfigurieren. Mit Rückmeldung ist der Start-Selbsttest standardmäßig aktiv; die Abfallzeit beträgt standardmäßig 1000 ms (20–60000).

Die Schaltung muss ausbleibende Flanken selbst erkennen und unabhängig vom PC Energie trennen. Die Software setzt keine hardwaregetakteten Zähler ein. Ein stehengebliebener statischer Ausgang ist kein Nachweis einer intakten Kette.

## Betrieb und Selbsttest

Nach der normalen Startabschaltung (und gegebenenfalls Quittierung aller nicht bestätigten Abschaltzustände) wartet der Herzschlag auf gesunde Eingabe-Prüfsignale des Software-Watchdogs. Der Selbsttest wartet auf Bereit, stoppt die Flanken, prüft den Abfall innerhalb der konfigurierten Zeit und wartet erneut auf Bereit. Ergebnis und Änderungen werden auditiert. Ausfälle bzw. unbestätigte Zustände sperren den Start; ein unerwarteter Rückmeldeabfall löst die PC-weite Notabschaltung aus. Nach Quittierung wird der Herzschlag nur bei gesunder Software neu gestartet und der Selbsttest wiederholt.

Ein eigener Thread schaltet die Ausgänge. Der Treiberlog für NI-DAQmx und LabJack/RedLab bewahrt nur die letzten 300 Einträge je Geräteinstanz auf; kontinuierliche Herzschlagzugriffe vergrößern ihn nicht unbegrenzt. Bei Fehler, fehlender Software-Reaktion, Notabschaltung oder Beenden werden keine weiteren Flanken angefordert; Nullpegel werden bestmöglich gesetzt. Ein blockierender nativer Treiber kann die Nullpegel-Bestätigung verhindern. Ein vorheriger blockierter Zugriff verhindert den Wiederanlauf. Der unabhängige Software-Watchdog meldet auch einen ausgebliebenen Herzschlag-Zyklus, wenn der Herzschlag-Thread selbst im Treiber blockiert. Bei Konfigurationsänderungen wird der alte Herzschlag beendet, bevor Geräteinstanzen ersetzt werden. Scheitert das Speichern oder der Gerätewechsel, bleibt die bisherige Konfiguration erhalten und der Herzschlag wird mit ihr erneut gestartet, sofern keine Sicherheitssperre aktiv ist.

Ohne Konfiguration gibt es keinen Herzschlag-Thread; bei Prozessabsturz oder Kill kann die Software erst beim nächsten Start erneut abschalten. Die reale Kette einschließlich Abfallzeit und Verhalten bei Ausfall muss vor Einsatz von qualifiziertem Personal geprüft werden. Simulationstests sind kein realer Sicherheitsnachweis.
