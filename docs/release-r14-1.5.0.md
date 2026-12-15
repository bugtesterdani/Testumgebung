# Release R14: 1.5.0

Planung: [Issue #307](https://github.com/bugtesterdani/Testumgebung/issues/307),
Meilenstein **Release R14**. Zielversion: **1.5.0**.
Die vierte Paketversionsstelle vergibt der MSIX-Workflow fortlaufend.

## Lieferumfang

### Hänger-Absicherung und sichere Abschaltung

- #308 / #309 (P1-1): PC-weite Notabschaltung mit Abkopplung laufender Prüfungen,
  Zugriffssperre für alte Läufe, unabhängigem Abschaltversuch und begründeter
  Quittierung. Zeitbudgets und erneuter Abschaltdurchlauf sind konfigurierbar.
- #310 / #311 (P1-2): Bei einer Notabschaltung werden auch unabhängig gestartete
  Prozesse beendet. Verfügbare Unterbrechungssignale und Gnadenfrist gehen dem
  harten Beenden voraus; normales Laufende bleibt unverändert.
- #312 / #313 (P1-3): Ein eigener Watchdog überwacht die Eingabereaktion der
  Oberfläche und die Wirkung eines Werkerabbruchs. Auslösungen werden diagnostiziert.
- #314 / #315 (P1-4): ESC kurz als Werkerabbruch; lang gehalten oder bei
  blockierter Oberfläche als Notabschaltung. Dialoge und bestehende
  ESC-Bedienung behalten ihren vorgesehenen Vorrang.
- #316 / #317 (P1-5): Unterstützte Gerätetreiber versuchen bei Notabschaltung,
  blockierte Zugriffe zu unterbrechen, bevor der sichere Zustand angefahren wird.
  Die tatsächlich erreichbare Wirkung hängt von Transport und Treiber ab.
- #318 / #319 (P2-1): Je Prüfplatz geordnete Abschaltsequenzen mit Zeitbudgets,
  Rückmeldung und Fehlerbehandlung; nicht bestätigte Zustände erfordern Quittierung.
- #321 / #322 (P2-2): Abschaltsequenzen in den Einstellungen bearbeiten,
  validieren, im regulären oder Notfallmodus testen und nachvollziehbar auditieren.
- #323 / #324 (P3-1): Optionale maximale aktive Schrittdauer mit Schritt-Abbruch
  und Eskalation zur Notabschaltung. Werkerdialoge und Pausen zählen nicht mit.
- #327 / #328 (P3-2): Optionale maximale Einschaltdauer je physischem Ausgang,
  gemeinsame Zeitüberwachung von Alias-Zuordnungen, Vorwarnung und Notabschaltung.
  Bestätigte Abschaltungen setzen die betroffenen Zeitüberwachungen zurück;
  nicht bestätigte Ausgänge bleiben überwacht.
- #331 / #332 (P4-1): Optionaler, standardmäßig deaktivierter Hardware-Watchdog
  mit exklusiven digitalen Herzschlag-Ausgängen, Rückmeldung, Selbsttest und
  Startfreigabe. Notabschaltung, ungesunde Software und blockierte Zugriffe
  unterbrechen die Flanken; ein Wiederanlauf setzt die Sicherheitsbedingungen
  voraus. Eine unabhängig ausgelegte externe Sicherheitskette ist erforderlich.

### Weitere Änderungen

- #325 / #326: Sicherheitsupdates für .NET, Python und NuGet-Abhängigkeiten;
  aktualisierte Lizenznachweise und Prüfungen für die Paketierung.
- #329 / #330: Optional festes Prüfprogramm je Prüfplatz, direkter Start ohne
  FA-Abfrage, passende Referenzprüfung und weiterhin gemeinsamer FA in der
  Zwei-Prüfplätze-Ansicht. Ohne aktivierte Option bleibt das bisherige Verhalten.

## Prüfungen und Betriebsgrenzen

Vor dem Merge müssen Windows-Build, Engine- und UI-Tests sowie die unveränderten
Coverage- und Wartbarkeitsgrenzen erfolgreich sein. Die Nachbildungen prüfen
Softwareabläufe; sie ersetzen keine Prüfung der realen Anlage. Bei direkten
Gerätezugriffen außerhalb der Testumgebung, nativen Treiberhängern, Prozess-Kill
oder Stromverlust ist eine bestätigte Softwareabschaltung nicht garantiert.
Hardwareseitige Sicherheitsfunktionen bleiben erforderlich. Die optionalen
Hardware-Watchdog-Ausgänge müssen vor produktiver Nutzung mit der tatsächlichen
Sicherheitskette geprüft werden.

Details: [Werkerabbruch und Ergebnis](werkerabbruch-und-ergebnis.md),
[externe Prozesse](externe-prozesse.md), [Geräte](geraete.md),
[Betriebsmodus und Laufzeit](betriebsmodus-und-laufzeit.md),
[Hardware-Watchdog](hardware-watchdog.md) und [Werkerhandbuch](handbuch/werker.md).

## Abschluss und Veröffentlichung

Der Abschluss-PR schließt #307 und bestätigt 1.5.0. Nach erfolgreicher Prüfung
und Merge erzeugt der Main-Workflow am exakten Merge-Commit den Tag **v1.5.0**,
signierte Pakete und einen **unveröffentlichten Release-Entwurf** mit Notes,
Dokumentation, Quellen und Lizenznachweisen.

Daniel prüft und veröffentlicht den Entwurf selbst. Dieser Abschluss
veröffentlicht weder ein reguläres Release noch ein Pre-Release.
Maßgeblich sind der [Release-Ablauf](release-ablauf.md) und die
[Veröffentlichungsunterlagen](oeffentliche-veroeffentlichung.md).
