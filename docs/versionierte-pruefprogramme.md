# Versionierte Prüfprogramme mit Git und SVN

## Einrichtung und Datenbank-Upgrade

Unter **Releases → Programmquellen & Versionen …** öffnet sich ein eigenes Fenster innerhalb der Testumgebung. Das Fenster ist für Entwickler und Freigabeberechtigte verfügbar. Werker können Zuordnungen nicht ändern.

Die Funktion verwendet einen **separat versionierten Programmkatalog (Schema v1)**. Das vorhandene Ergebnisschema v3 und vorhandene Releases werden nicht umgebaut. Bei SQL-Datenbanken wird die zusätzliche Tabelle `tu_program_catalog` mit einer Versionszeile, einem Änderungszähler und den zentralen Einstellungen angelegt. Ohne SQL-Verbindung wird ein entsprechender Katalog neben der Release-Ordnerablage geführt.

1. Die Datenbank mit dem üblichen Werkzeug des Datenbankbetreibers sichern (SQL Server Backup, PostgreSQL pg_dump, MySQL-Dump oder SQLite-Sicherung bei ruhenden Schreibern). Die Konfigurationssicherung der Testumgebung ersetzt keine Datenbanksicherung.
2. Alle verbundenen Plätze in Wartung nehmen und eine kompatible Softwareversion ausrollen. Dieses Fenster kennt die lokal laufenden Prüfungen; es kann fremde Rechner oder ältere Clients nicht zuverlässig auf laufende Prüfungen prüfen. Die Bestätigung gilt deshalb ausdrücklich für die gesamte Installation.
3. Beide Bestätigungen für Wartung und Sicherung setzen.
4. **Datenbank auf Programmkatalog v1 aktualisieren** betätigen. Dafür ist das Recht Freigeben erforderlich. Lokale laufende Prüfungen verhindern die Aktualisierung zusätzlich.

Die Migration ergänzt ausschließlich den Katalog. Sie verändert keine Prüfergebnisse oder Paketbytes. Ein erneuter Aufruf ist möglich; konkurrierende Katalogänderungen werden anhand des Änderungszählers abgewiesen statt überschrieben. SQL-Migrationen verwenden eine Transaktion. MySQL führt DDL providerbedingt implizit aus; eine Wiederholung kann eine bereits vorhandene leere Katalogtabelle vervollständigen. Eine nicht unterstützte/inkonsistente Katalogstruktur wird nicht stillschweigend als leerer Katalog verwendet.

Nach Aktivierung des Katalogs benötigt jede neue endgültige Freigabe einen Remote-Quellnachweis. Vorhandene Freigaben bleiben auswählbar. Neue Quellpakete benötigen die neue Software auch an den Produktivplätzen; ältere Paketleser können den zusätzlichen Nachweis nicht prüfen.

![Programmquellen und Remote-Entwurf](handbuch/bilder/20-programmquellen.png)

## Git-/SVN-Client und Anmeldung

Für neue versionierte SQL-Releases benötigen auch Produktivplätze beim ersten Laden `git.exe` bzw. `svn.exe` und Lesezugriff auf das Repository, sofern noch kein gültiger lokaler Cache vorhanden ist. Die Software ruft diese Werkzeuge direkt mit getrennten Argumenten auf. Sie werden nicht mit dem MSIX ausgeliefert. Unter **Lokale Git-/SVN-Clients** können vorhandene ausführbare Dateien ausgewählt werden, indem ihr vollständiger Pfad eingegeben wird. Diese Einstellung bleibt im lokalen Windows-Benutzerprofil (`versionsverwaltungsclients.json`).

Bei **Vorhandene Client-Anmeldung / SSH** muss der Zugriff zuvor mit dem jeweiligen Client eingerichtet sein. Verwendet dessen Credential Helper, Windows-Anmeldespeicher beziehungsweise SSH-Konfiguration. Zugangsdaten gehören weder in die Repository-URL noch in das Projekt oder den zentralen Katalog. Alternative Zugangsdaten werden ausschließlich im Bereich **Lokale Repository-Anmeldung** eingegeben. Die Clientprozesse laufen nicht interaktiv, brechen nach einem Zeitlimit ab und umgehen keine TLS-/SSH-Hostprüfung.

Repositorys werden als HTTPS-, SSH-, SVN-/SVN+SSH-URL oder zentrale UNC-file-URL angegeben. Lokale file-Repositorys sind in der Anwendung als Produktionsquelle gesperrt: Ein nur lokaler Commit soll keine zentrale Freigabe ermöglichen. SSH ohne Benutzer im URI kann den Benutzer über die SSH-Konfiguration bestimmen.

## Lokale Repository-Anmeldung

Eine Quelle zuerst speichern und auswählen. Unter **Lokale Repository-Anmeldung → Anmeldung einstellen …** lässt sich die Zugangsmethode wählen:

| Provider | Zugangsmethode | Voraussetzung |
|---|---|---|
| Git | Vorhandene Client-Anmeldung / SSH | Credential Helper, SSH-Agent oder SSH-Konfiguration außerhalb der Testumgebung eingerichtet |
| Git | Access Token oder Deploy Token | HTTPS und ein Server, der Benutzername/Token über HTTP Basic unterstützt |
| SVN | Vorhandene Client-Anmeldung | Extern eingerichteter SVN-Client |
| SVN | Angemeldeter Windows-Benutzer | HTTPS-Server und SVN-Client mit Negotiate/SSPI-Unterstützung |
| SVN | Benutzername und Passwort | HTTPS und ein Client mit `--password-from-stdin` |

Den vom Server vorgeschriebenen Benutzernamen eintragen; bei Deploy Tokens ist das häufig ein eigener Token-Benutzername. Access Tokens sind keine beliebig austauschbaren Bearer Tokens: Die Implementierung unterstützt Benutzername/Token mit HTTP Basic. Für andere Verfahren weiterhin den Client/Credential Helper verwenden. Bei ausdrücklich gewählten Token-Verfahren werden HTTP-Weiterleitungen und ein unbemerkter Rückfall auf andere Zugangsdaten unterbunden; die endgültige HTTPS-Repository-URL verwenden.

Ohne **Für dieses Windows-Konto geschützt speichern** gilt das Profil nur für die laufende Sitzung. Mit dieser Auswahl wird es benutzergebunden per Windows-DPAPI in `%LOCALAPPDATA%/Testumgebung/quellen-zugang.json` abgelegt. Ein Profil ist an Quellen-ID, Provider und Repository-Adresse gebunden. Es wird nicht in den zentralen Katalog oder das Freigabepaket übernommen. Tokens/Passwörter stehen nicht in Prozessargumenten oder Repository-URLs. Git erhält den HTTP-Header nur über die Umgebung seines Kindprozesses; SVN liest das Passwort über die Standardeingabe. SVN darf ausdrücklich eingegebene Zugangsdaten nicht zusätzlich in seinem Auth-Cache speichern. Die lokale Einstellung ersetzt keine zentrale Benutzerverwaltung.

Ein leeres Geheimnisfeld übernimmt beim Speichern das vorhandene Geheimnis nur bei unveränderter Methode und unverändertem Benutzernamen. Zum Ersetzen einen neuen Wert eingeben. **Lokale Anmeldung entfernen** entfernt das Profil dieser Quelle aus Sitzung und geschütztem Speicher und stellt auf die externe Client-Anmeldung zurück.

### Anmeldung an weiteren Prüfplätzen übernehmen

1. Auf dem Rechner mit eingerichteter Anmeldung dieselbe gespeicherte Quelle auswählen und **Anmeldedaten exportieren …** wählen.
2. Eine Datei mit Endung .tusourceauth speichern und ein starkes Transportpasswort (mindestens 14 Zeichen) eingeben und bestätigen. Die Datei enthält die Quellen-ID, Provider, Repository-Adresse, Zugangsmethode, Benutzername und Token/Passwort in authentifiziert verschlüsselter Form (AES-256-GCM, Schlüssel aus PBKDF2-SHA256 mit individuellem Zufallssalz).
3. Am Zielrechner die gleiche zentrale Quelle auswählen, **Anmeldedaten importieren …** wählen, Datei öffnen und das Transportpasswort eingeben. Nur wenn ID, Provider und URL exakt übereinstimmen und die Datei unverändert ist, ersetzt der Import die lokale Anmeldung und speichert sie geschützt für das dortige Windows-Konto.
4. Optional anschließend **Verbindung prüfen**. Die Datei kann an weiteren Plätzen importiert werden. Externe Client-Anmeldung/SSH und die integrierte Windows-Anmeldung sind nicht übertragbar.

Datei und Passwort getrennt weitergeben; nach der Einrichtung die Transportdatei sicher verwahren oder nicht mehr benötigte Kopien löschen. Ein nur lesender Deploy Token ist für Produktivplätze empfehlenswert. Ein Export ist kein Freigabepaket und wird weder in SQL noch im zentralen Katalog gespeichert.

**Verbindung prüfen** ruft die konfigurierte Remote-Linie beziehungsweise Revision ab und prüft, ob sich die angegebene Projektdatei laden lässt. Dabei wird keine Freigabe erstellt. **Abruf abbrechen** beendet den laufenden Abruf; zusätzlich gilt je Clientprozess ein Zeitlimit. Meldet der Client einen erkennbaren Anmeldefehler, öffnet die Anwendung die Anmeldemaske und bietet nach ausdrücklichem Übernehmen genau einen erneuten Versuch an. Abbrechen startet keinen weiteren Versuch. Fehlende Branches, Projektdateien oder Netzverbindungen werden als Abruffehler gemeldet; Git-Server können fehlende Berechtigung aus Sicherheitsgründen auch als „Repository nicht gefunden“ melden.

Die ausdrücklich gewählten SVN-Modi verwenden eine temporäre, isolierte Clientkonfiguration. Dadurch können vorhandene serverbezogene Anmelderegeln oder gespeicherte Konten die gewählte Methode nicht überschreiben. Individuelle SVN-Proxy- oder Zertifikatskonfigurationen werden in diesen Modi nicht aus dem bisherigen Clientprofil übernommen; falls diese erforderlich sind, die vorhandene Client-Anmeldung verwenden. Es werden keine Zertifikatsfehler übergangen.

Die Windows-Anmeldung ist kein automatischer Wechsel zu einem anderen SVN-Benutzerkonto. Falls der Server keine integrierte Anmeldung akzeptiert, muss **SVN-Benutzername und Passwort** ausdrücklich ausgewählt werden. TLS- und SSH-Hostprüfungen bleiben aktiv. Vorhandene eingebettete Pakete sind weiterhin ohne Repository-Zugriff lesbar. Für neue SQL-Quellreferenzen muss der Repository-Zugriff im Windows-Konto des Produktivplatzes eingerichtet sein; ein bereits geprüfter lokaler Cache erlaubt das Laden ohne erneuten Repository-Abruf.

Technische Referenzen: [Git: Laufzeitkonfiguration und HTTP-Header](https://git-scm.com/docs/git-config), [Subversion: Runtime-Konfiguration und Authentifizierung](https://subversion.apache.org/docs/api/latest/svn__config_8h.html).

## Quelle konfigurieren

**Neue Quelle** wählen und folgende Angaben speichern:

| Feld | Git | SVN |
|---|---|---|
| Programmname | Name aus der Projektdatei | Name aus der Projektdatei |
| Repository | z. B. `https://git.example.org/pruefprogramme.git` | z. B. `https://svn.example.org/repos/pruefprogramme` |
| Entwicklungslinie | Branch, z. B. `main` | Relativer Pfad, z. B. `trunk` oder `branches/produktion` |
| Projektpfad | Relativ zum Repository, z. B. `programme/pruefung.tproj.json` | Relativ zur Entwicklungslinie, z. B. `programme/pruefung.tproj.json` |

Eine Quelle mit bestehenden Freigaben wird nicht nachträglich umgebogen. Für eine andere Repository-Konfiguration oder Linie eine neue Quelle anlegen.

Mehrere Quellen dürfen denselben Programmnamen haben, beispielsweise verschiedene Entwicklungslinien. Quellen besitzen eigene IDs. Der Provider-Vertrag `IProgramSourceProvider` liefert eine exakte exportierte Version mit Repository-Identität und Prüfsumme. Weitere Provider können über `ProgramSourceProviders` registriert werden; UI, Paketbildung und Platzauflösung verwenden denselben Vertrag.

## Lokal entwickeln, ohne die Produktion zu ändern

Für eine lokale Momentaufnahme kann **Remote-Stand lokal exportieren …** verwendet werden: Die oben angegebene Revision (leer: aktueller Remote-Stand) wird direkt vom Repository abgerufen und mit allen Dateien in einen neuen Unterordner des gewählten Zielordners exportiert. Der Projektpfad wird für die lokale Entwicklung vorausgefüllt. Es werden keine vorhandenen Dateien überschrieben und keine Freigaben geändert. Der Export ist keine Git-/SVN-Arbeitskopie mit Verwaltungsdaten; für Commit und Push eine Arbeitskopie mit dem eigenen Git-/SVN-Client anlegen. Im Quellenfenster den lokalen Pfad zur `.tproj.json` und den lokalen Prüfplatz auswählen und **Lokal im Editor öffnen und an diesem Platz als Entwurf testen** betätigen.

Der Editor arbeitet an dieser Datei. Speichern, Entwicklertests und Simulation nutzen die vorhandenen Funktionen. Nur der gewählte Platz wird auf **Entwurf testen** gestellt; die zentrale Zuordnung und andere Produktivplätze bleiben unverändert. Entwicklungsläufe sind als Entwurf gekennzeichnet. Zum produktiven Betrieb wieder **Entwurf testen** ausschalten. Eine lokale Arbeitskopie, uncommittete Änderungen und ein lokal vorhandener Commit sind kein Freigabenachweis.

Commit und Push erfolgen mit dem eigenen Client. Die Testumgebung führt keinen automatischen Commit oder Push aus.

## Remote-Entwurf und endgültige Freigabe

1. Quelle auswählen und gewünschte Freigabeversion eingeben.
2. Optional den vollständigen Git-Commit bzw. die numerische SVN-Revision angeben. Leer bedeutet aktuellen Remote-Stand.
3. **Entwurf aus Remote-Version erstellen** wählen.
4. Den entstandenen Entwurf in der normalen Release-Liste auswählen, Entwicklungsprüfung durchführen und ausdrücklich freigeben.

Git verwendet einen frischen Bare-Clone des konfigurierten Remote-Branches. Ein ausdrücklich angegebener Commit muss von dessen Spitze aus erreichbar sein. Der Export kommt ausschließlich aus diesem Commit, nicht aus der geöffneten Arbeitskopie. SVN fragt den Server ab und verwendet feste operative und Peg-Revision sowie Repository-UUID und Pfad. `svn:externals` werden nicht nachgeladen; Git-Submodule/LFS-Inhalte werden nicht automatisch aufgelöst. Benötigte Dateien müssen vollständig im exportierten Quellbaum vorhanden sein.

Neue versionierte SQL-Releases verwenden ab R10 das Paketformat `testumgebung.source-reference/1`. In SQL stehen nur das Manifest mit Repository, Projektpfad, vollständigem Commit/Revision, Repository-Identität und Inhaltsprüfsummen sowie gegebenenfalls der Laufzeitnachweis. Projekt-JSON, eingebetteter Quellcode, DLL-Inhalte und `source.zip` werden dabei nicht in SQL gespeichert. Ein Branchname oder Hash allein genügt nicht zur Wiederherstellung. Der Paket-Hash im Ergebnisnachweis bezeichnet das unveränderliche Referenzpaket. Auch die SQL-Schreibgrenze weist neue Remote-Pakete mit eingebetteter Projektdatei, Code oder Quellarchiv grundsätzlich ab. Erwartet werden ausschließlich `manifest.json` und optional `runtime.json` mit übereinstimmendem Quellnachweis und Paket-Hash. Bereits vorhandene eingebettete Altfreigaben bleiben unverändert lesbar.

Beim Laden wird exakt die gespeicherte Revision exportiert. Projekt-Hash, Repository-Identität und alle Manifest-Prüfsummen einschließlich des gesamten Quellarchivs müssen übereinstimmen. Es gibt keinen Rückfall auf den aktuellen Branchstand. Git-Commits müssen im konfigurierten Branch erreichbar bleiben; freigegebene Historie daher nicht durch Force-Push entfernen. SVN-Revisionen und Repository-Identität müssen erhalten bleiben.

Geprüfte Inhalte werden lokal unter `%LOCALAPPDATA%/Testumgebung/SourceReleaseCache` gespeichert. Der Cache enthält das vollständige Material zur Wiederherstellung und wird bei jeder Nutzung erneut gegen das SQL-Manifest geprüft, auch nach einem Anwendungsneustart. Fehlt ein gültiger Cache, muss das Repository erreichbar sein. Beschädigte Cache-Dateien werden nicht verwendet; ein erfolgreicher Remote-Abruf ersetzt sie. Ist der Cache nicht beschreibbar, bleibt das online geprüfte Paket nutzbar, benötigt beim nächsten Laden aber wieder Repository-Zugriff. Der Cache ist keine zentrale Sicherung des Repositorys. Bei einer neuen zentral freigegebenen Version wird der neue, exakt freigegebene Commit bzw. die SVN-Revision beim nächsten Abruf aus Git/SVN (beispielsweise GitLab) geladen, sofern dieser Inhalt nicht bereits geprüft im Cache liegt. Ein fehlgeschlagener Abruf lässt die neue Version sichtbar und verhindert einen stillen Rückfall auf die alte Version für automatisch zugeordnete Plätze. Ein Push allein ist keine neue Freigabe; der laufende Auftrag bleibt unverändert.

Unmittelbar vor der endgültigen Freigabe wird dieselbe Remote-Version unabhängig vom Cache erneut exportiert und mit den geprüften Quellarchiv-Hashes verglichen. Fehlende Remote-Erreichbarkeit, geänderte Repository-Identität oder abweichende Dateien verhindern die Freigabe. Vorhandene eingebettete SQL-Releases werden nicht verändert und bleiben lesbar. Nicht versionierte Releases sowie neue Pakete in der Ordnerablage bleiben vollständig eingebettet. Ältere Software kann das neue Referenzformat nicht laden; alle beteiligten Plätze vor der ersten solchen Freigabe aktualisieren.

Das Archiv dokumentiert auch zusätzliche Dateien. Es schreibt beliebige externe Dateipfade in Skripten nicht um und installiert keine Python-Pakete. Solche Laufzeitpfade/Umgebungen müssen wie bisher bewusst eingerichtet werden.

## Zentraler Standard und Platzzuordnung

Eine freigegebene Version wählen und **Als zentralen Standard festlegen** betätigen. Der Standard bestimmt Programm und Entwicklungslinie. Neuere zentrale Freigaben derselben Quelle werden automatisch verwendet; er ist keine globale Versionsfestsetzung.

Bei erstmaligem Laden übernimmt die Anwendung das Standardprogramm in den Editor, sofern dort noch kein eigenes Projekt geöffnet oder geändert wurde. Beim Produktivstart wird die zentrale Zuordnung unabhängig vom Inhalt des Editors aufgelöst. Ohne passende Freigabe erscheint ein Einrichtungshinweis; ein Demoprogramm wird nicht als Produktionsfreigabe behandelt.

Eine explizite Platzzuordnung hat Vorrang vor dem zentralen Standard:

- Quelle wählen, lokalen Prüfplatz wählen und **automatisch übernehmen** aktivieren: neueste freigegebene Version dieser Quelle.
- Automatische Übernahme ausschalten und eine freigegebene Version wählen: genau dieses Paket und damit dessen Commit bzw. SVN-Revision. Auch eine inzwischen archivierte, früher freigegebene Version bleibt festsetzbar.
- **Platzzuordnung entfernen** stellt den zentralen Standard wieder her.

Die zentrale Platzkennung lautet `Rechnername/Prüfplatzname`. Zwei Rechner mit gleich benanntem Prüfplatz erhalten dadurch getrennte Zuordnungen. Eine Umbenennung des Rechners ist eine neue Zuordnung. Das Fenster zeigt die zentral gespeicherten Zuordnungen; bearbeitet werden die lokal konfigurierten Plätze.

![Platzzuordnung und lokale Entwicklung](handbuch/bilder/21-programmzuordnung.png)

## Übernahme und Versionshinweise

Vor jedem neuen Prüfauftrag werden die zentralen Freigabemetadaten abgefragt. Nur das ausgewählte Paket wird geöffnet und auf Integrität sowie Ausführungskompatibilität geprüft; inkompatible Freigaben anderer Programme blockieren es nicht. Eine erneute Freigabe am Produktivplatz ist nicht erforderlich. Ein laufender Auftrag inklusive seiner Seriennummernschleife behält seine Version bis Ende oder Abbruch; es gibt im Katalogbetrieb keinen automatischen Wechsel zwischen zwei Seriennummern desselben Auftrags.

Eine feste Version bleibt fest. Existiert eine später freigegebene Version derselben Quelle, erscheint ein Hinweis vor und während der Prüfung, auch in der gemeinsamen Zweiplatzansicht. Andere Branches werden nicht allein wegen ihres Datums als neuer bezeichnet. Bei automatischer Zuordnung zeigt ein laufender älterer Auftrag an, dass die neue Freigabe beim nächsten Auftragsstart übernommen wird.

Die Auftragsauswertung kann weiterhin Programme auswählen. Eine explizite Platzfestsetzung beschränkt auch diese Auswahl und kann nicht durch die Wahl einer anderen Release-Version umgangen werden. Beim eigentlichen Auftragsstart wird die Zuordnung erneut geprüft.

Datenbankpakete werden nach erfolgreicher Integritätsprüfung lokal im Benutzerprofil (`%LOCALAPPDATA%\Testumgebung\ReleasePackageCache`) zwischengespeichert. Der Cache kann bei geschlossener Anwendung gelöscht werden; beim nächsten Start eines gewählten Programms wird dessen Paket bei Bedarf erneut geladen. Beim Start wird die aktuelle Freigabezuordnung aus der zentralen Ablage ermittelt. Stimmt der SHA-256 der lokalen Paketbytes genau mit dem zentralen Paket-Hash überein, wird die lokale Kopie verwendet; Dateigröße, Zeitstempel und Versionsname sind keine Prüfkriterien. Fehlt die Kopie oder weicht ihr Hash ab, wird das ausgewählte Paket neu geladen und geprüft. Die Laufzeitprüfung bleibt verbindlich. Entwicklungsprüfung und ausdrückliche Freigabe greifen weiterhin auf die zentrale Ablage zu. Nach einem vollständigen Neustart ist die zentrale Ablage für die erste Zuordnungsprüfung erforderlich.

Release-ID, Paket-SHA256 und Quellrevision werden dem technischen Anwendungsnachweis des Prüfergebnisses hinzugefügt und mit den vorhandenen Ergebnisdatei-/Datenbankwegen gespeichert. Die endgültigen Paketbytes bleiben in der Release-Ablage archiviert.

## Lizenzen und technische Referenzen

Diese Erweiterung fügt keine NuGet-Pakete und keine ausgelieferten Fremdbinärdateien hinzu. Git und SVN werden ausschließlich als separat bereitgestellte Werkzeuge aufgerufen; deren Anbieter-Lizenzen gelten für diese Werkzeuge. Ein für lokale Tests heruntergeladenes SVN-Paket unter `artifacts/tools` ist kein Bestandteil des Repositorys oder MSIX.

- [Git: Prüfung der Commit-Abstammung](https://git-scm.com/docs/git-merge-base)
- [SVN: Export und feste Revision](https://svnbook.red-bean.com/en/1.8/svn.ref.svn.c.export.html)
- [Apache: SVN-Binäranbieter](https://subversion.apache.org/packages)

Reale Datenbankserver und betriebliche Repository-Anmeldung müssen zusätzlich in der Zielinstallation geprüft werden. Lokale Integrationsprüfungen ersetzen keine Freigabe an produktiver Hardware.


## Wiederholbare Qualitätsprüfung

`build/coverage.ps1` richtet bei fehlendem `TESTUMGEBUNG_SVN_TEST_CLIENT` automatisch den Testclient SVN 1.15.0 unter `artifacts/tools/svn-tests/1.15.0` ein. Das Archiv wird vor dem Entpacken gegen die fest hinterlegte SHA-256-Prüfsumme geprüft. Auch bei vorhandenem Cache werden die Programme aus dem verifizierten Archiv neu entpackt und ihre Versionen geprüft. Download- oder Prüffehler brechen den Qualitätslauf ab; der SVN-Test wird dort nicht stillschweigend ausgelassen.

Ein ausdrücklich gesetzter Testclient bleibt verwendbar. Direkte `dotnet test`-Aufrufe ohne Clientvariable überspringen weiterhin den SVN-Integrationstest mit ausgewiesenem Grund. Die Variable wird nach dem Qualitätslauf auf ihren ursprünglichen Wert zurückgesetzt. Das Testwerkzeug ist kein Bestandteil der produktiven Installation; seine Original-Lizenzhinweise sind im [Lizenzverzeichnis](../licenses/third-party/svn-tests/1.15.0/NOTICE.md) hinterlegt.
