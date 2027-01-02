# Release R18: 1.5.4

Planung: [Issue #380](https://github.com/bugtesterdani/Testumgebung/issues/380),
Meilenstein **Release R18**, Zielversion **1.5.4**. Die vierte Paketversionsstelle
vergibt der bestehende MSIX-Workflow fortlaufend.

## Änderungen gegenüber v1.5.3

### Optionale Aura-Oberfläche

- #394 (M1): Aura als sitzungsbezogene alternative Oberfläche. Fünf Klicks auf das
  App-Logo innerhalb von drei Sekunden schalten um; „Aura beenden“ stellt die
  Normalansicht wieder her. Dunkle, kontrastreiche Darstellung, adaptive Navigation.
- #396 (M2): Werker-Dashboard mit tatsächlichen Messwerten, Grenzbändern,
  Bewertung, Prüfablauf und Doppelplatzansicht.
- #398 (M3): synchronisierte Messwert- und Steigungsdiagramme, optional überlagert;
  die zusätzliche Anzeige-Steigung beeinflusst weder Bewertung noch gespeicherte Ergebnisse.
- #400 (M4): Ablaufeditor mit einklappbaren Bereichen, Bausteinsuche (Strg+K),
  Debugger und CodeBlocks. Liste, Block- und Knotenansicht bleiben verfügbar.
- #402 (M5): Aura auch für Releases, Programmquellen, Ergebnisse, Statistik,
  Prüfplatz-, Auswahl- und Auftragskonfiguration sowie Verwaltung.

Die Normalansicht bleibt der Standard. Bestehende Berechtigungen, Befehle,
Notabschaltung und Ausführungslogik sind von Aura unabhängig.
Siehe [Werkerhandbuch](handbuch/werker.md) und [Entwicklerhandbuch](handbuch/entwickler.md).

### Messungen und Kurven

- #392: optionaler Start der Steigungsauswertung ab einem absoluten Messwert
  pro Kanal; frühere Rohmesspunkte bleiben erhalten, der initiale Sprung in
  die Startbasis zählt nicht zur Steigung.
- #404: gemeinsame oder kanalweise Softwaretrigger, steigende oder fallende
  Schwellen, optionale Hysterese; kein zusätzliches Trigger-Wartezeitlimit.
  Harte Sicherheitsgrenzen, Abbruch, Messlücken und Punktlimit bleiben wirksam.
- Optional kanalgenaue monotone Software-Empfangszeit bei zeitgesteuerter
  Geräteaufnahme mit Steigungsauswertung. Eindeutig unabhängige COM-/ASRL-Ports
  können parallel abgefragt werden; gemeinsame oder nicht eindeutig identifizierte
  Schnittstellen werden weiterhin seriell abgefragt. Keine hardwareseitige
  Synchronisation; Steigungsfenster bleiben punktbasiert.

**Kompatibilität:** Aktive einfache Startschwellen benötigen Projektformat 2,
erweiterte Triggeroptionen bzw. kanalgenaue Messzeit Projektformat 3. Ältere
Projekte behalten ihre bisherigen Formate. Für neue kanalgenaue Ergebnisse
(`TraceRaw:2:`) speichert jeder Rohkanal seine eigene Zeitachse in TRES/SQL;
bestehende `TraceRaw:1:`-Ergebnisse behalten die gemeinsame Zeitachse.
Ältere Testumgebung-Versionen sollen nicht mit nicht unterstützten Projekten
arbeiten. Details einschließlich SQL-Auswertung und Punktlimit:
[Messwertverläufe](messwertverlaeufe.md).

### Datenbank, Stabilität und Bedienung

- #381: Integritäts- und Kompatibilitätsprüfung nur für die gewählte Freigabe.
  Wiederverwendung des lokalen Pakets anhand SHA-256, ohne Zeitstempel- oder
  Größenvergleich. Die Laufzeitprüfung der ausgewählten Freigabe bleibt erhalten.
- #382: begrenzte SQL-Mehrzeilen-INSERTs beschleunigen die Ergebnisübertragung
  für viele Messpunkte; Transaktion, Idempotenz und Zeitlimit bleiben erhalten.
- #383: Fokus auf die nächste native Werkerbestätigung bei aufeinanderfolgenden Abfragen.
- #384: monotone Zeitbasis für Aufnahmen trotz Uhrzeitkorrekturen; präzisere
  Maskierung von PIN-Namen unter Beibehaltung des Geheimnisschutzes.
- #385: kein altes PASS bei verweigertem Start, kein falsches PASS für NaN,
  kontrollierter Abschluss bei nichtendlichen Grenzwerten, exakte Int64-Vergleiche.
- #386: temporäre Dateisperren und Zugriffsfehler in der Outbox führen zu
  Wiederholungsversuchen; tatsächlich beschädigte Dateien bleiben zur
  Wiederherstellung erhalten.
- #387: exakte Int64-Übertragung und definierter Umgang mit NaN/±∞ zwischen
  C#-, Python- und C++-Workern. Ungültige numerische Geräte-Schreibwerte werden
  abgewiesen; keine ungültigen JSON-Zahlen oder stillen Rundungsverluste.
- #388: normale, vom Entwickler vorgesehene Werkerbestätigungen im Exit-Ablauf
  können warten, ohne die aktive Abbruchfrist zu verbrauchen. Not-Aus bleibt
  unmittelbar wirksam; die Sicherheitsabschaltung wird nicht verzögert.
- #406: neue SQL-Freigaben aus Git/SVN werden an der SQL-Schreibgrenze auf
  geprüfte Quellreferenzen und optionalen Laufzeitnachweis beschränkt.
  Vollständige Projektdateien und Quellarchive werden dort abgewiesen.
  Bereits gespeicherte Freigaben bleiben unverändert und lesbar.
- #389: Link zur Projektvorstellung in der README.

### Sicherheit und Abhängigkeiten

- #390: MySqlConnector 3.0.0 → 3.1.0 schließt drei Sicherheitslücken bei
  TLS-/Zertifikats- und Windows-Authentifizierung.
- #408: MySqlConnector 3.1.0 → 3.1.1 korrigiert zusätzlich die Hostnamenprüfung
  unter Windows bei `SslMode=VerifyFull` mit `SslCa`
  ([GHSA-cwmm-6395-fr7q](https://github.com/mysql-net/MySqlConnector/security/advisories/GHSA-cwmm-6395-fr7q),
  CVSS 6,8). Desktop und Fernverwaltung verwenden die korrigierte Version;
  SQL Server ist von diesem MySQL-Befund nicht betroffen.
  TLS-Verbindungsparameter bleiben unverändert.
  [Hersteller-Changelog](https://mysqlconnector.net/overview/version-history/#311).

## Prüfungen und Betriebsgrenzen

Der bereits gemergte Lieferumfang wurde in
[Main-CI #1084](https://github.com/bugtesterdani/Testumgebung/actions/runs/53058338174)
mit 16.334 bestandenen Tests und fünf übersprungenen Tests geprüft; CRAP,
NuGet-Sicherheitsprüfung einschließlich transitiver Abhängigkeiten und technische
Lizenzprüfung waren erfolgreich. Der Abschluss-PR benötigt seine eigene
vollständige CI-Prüfung. Ein neuer offizieller Paket-Build ist erst nach dem
Merge nachgewiesen. Die automatisierten Simulationen ersetzen keine realen COM-Prüfplatzmessungen,
keine Messung der SQL-Übertragungsdauer und keine Prüfplatzabnahme. Diese
Praxistests bleiben separat zu prüfen.

## Abschluss und Veröffentlichung

Der Release-PR beendet Planung #380 mit der Zielversion 1.5.4.
Nach erfolgreicher CI und dem Merge durch den Entwickler setzt der
Main-Workflow den Tag **v1.5.4** am exakten Merge-Commit und erstellt die
signierten Pakete und einen unveröffentlichten GitHub-Release-Entwurf.
Die Automatik erzeugt die langfristigen Release Notes direkt auf GitHub
seit dem vorherigen regulär veröffentlichten Release; diese Übersicht
beschreibt zusätzlich gezielt die Änderungen seit v1.5.3.

Veröffentlichung, Installation und Rollout sind nicht Teil dieses
Vorbereitungs-PRs. Der Entwickler prüft den Entwurf, Pakete, Dokumentation,
Quellen, SHA-256-Prüfsummen und Lizenzunterlagen und veröffentlicht bewusst.
Maßgeblich sind [Release-Ablauf](release-ablauf.md) und
[Veröffentlichungsunterlagen](oeffentliche-veroeffentlichung.md).
