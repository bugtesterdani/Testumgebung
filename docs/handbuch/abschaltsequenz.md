# Abschaltsequenz am Prüfplatz einrichten

Mit dem Recht **Verwalten** öffnen Sie **Einstellungen → Sicherheit · Abschaltsequenz je Prüfplatz**.
Wählen Sie den Prüfplatz aus und setzen Sie „Eigene Abschaltsequenz aktivieren“. Ohne eigene Sequenz gilt der bisherige sichere Zustand aller Geräte.

## Schritte bearbeiten

Hinzufügen, Entfernen, Duplizieren und Nach oben/unten bearbeiten die Liste. Die Gruppennummer bestimmt die Ausführung: Schritte derselben Gruppe laufen parallel, die Gruppen nacheinander in aufsteigender Reihenfolge. „Nach Gruppe sortieren“ ordnet die Liste entsprechend.

| Art | Eingabe |
|---|---|
| Gerät sicher | Zugeordnetes Gerät, Zeitbudget |
| Setzen | Ressource, Sollwert und Zeitbudget |
| Prüfen | Lesbare Ressource, Vergleich, Schwelle, Toleranz und Zeitbudget |
| Warten bis | Wie Prüfen, zusätzlich Messintervall |
| Warten | Dauer und Zeitbudget |

Bei Fehler kann die Sequenz fortgesetzt oder im normalen Produktionsbetrieb eine Notabschaltung angefordert werden. Beim Probelauf wird die Anforderung **nur angezeigt**, nicht ausgelöst.
„Abschließend alle Geräte des Platzes sicher“ behält den zusätzlichen Sicherheitsdurchlauf bei.
Die Budgetanzeige berücksichtigt parallele Schritte, aufeinanderfolgende Gruppen, das Abschlussbudget und die PC-weite Notabschaltung. Fehler erscheinen je Zeile; bei ungültiger Konfiguration ist Speichern nicht möglich.

## Beispiel

Die Vorlage „Quellen aus → Entladen → Prüfen → Trennen“ sucht passende zugeordnete Ressourcen anhand ihrer Namen und erzeugt folgende Gruppen:

1. Gruppe 0: Quellen in den sicheren Zustand bringen.
2. Gruppe 1: Entladeausgang setzen.
3. Gruppe 2: Auf eine Spannung unter der eingestellten Schwelle warten.
4. Gruppe 3: Trennrelais setzen.

**Die Vorlage ist kein universeller sicherer Schaltplan.** Kontrollieren Sie alle Zuordnungen, Werte, Polaritäten, Schwellwerte und Zeitbudgets am konkreten Aufbau; fehlende Zuordnungen müssen ergänzt werden. Speichern Sie über die Schaltfläche für die Prüfplatzkonfiguration.

## Probelauf

Der Test verwendet die gespeicherte Konfiguration. Er ist nur möglich, wenn der Platz und seine gemeinsam verwendeten Geräte frei sind und keine Sicherheits- oder Abschaltsperre besteht. Bei realen Geräten verlangt er eine ausdrückliche Bestätigung: „Die Sequenz schaltet reale Ausgänge. Fortfahren?“ Bei ausschließlich simulierten Geräten entfällt diese Nachfrage.

Optional „Im Notfallmodus testen“ aktivieren, um den Notfallpfad mit eigenen Threads und Zeitbudgets zu erproben. Es wird dabei keine echte PC-weite Notabschaltung ausgelöst. Prüfen Sie für jeden Schritt Bestätigung, Dauer und gegebenenfalls Messwert; ein Test mit einem nicht bestätigten Schritt zählt nicht als erfolgreich.

Auch Änderungen an zugeordneten projektbezogenen Geräteprofilen (zum Beispiel Abschalt- oder Schreibbefehle) machen einen neuen Test erforderlich. Nach Änderungen erscheint am Platz „Abschaltsequenz geändert, noch nicht getestet“. Dieser Hinweis ist kein Startverbot. Erst ein erfolgreicher Test der gespeicherten Konfiguration entfernt ihn. Änderungen und Tests werden mit Prüfplatz und Ergebnis ins Audit-Log geschrieben.

**Screenshot-Beschreibung:** Im Einstellungsbereich steht unter der Prüfplatzauswahl die Aktivierung und das Abschluss-Sicherheitsnetz, darunter die Bearbeitungsschaltflächen und Schritttabelle. Unter der Tabelle stehen Budget, Änderungshinweis, der Notfallmodus-Schalter, Testschaltfläche und Ergebnisliste.
