# Release R13: 1.4.4

Planung: [Issue #293](https://github.com/bugtesterdani/Testumgebung/issues/293),
Meilenstein **Release R13**. Zielversion: **1.4.4**.
Die vierte Paketversionsstelle vergibt der MSIX-Workflow fortlaufend.

## Lieferumfang

- #294 / #295: Wiederholte Messpunktabfragen nach Aufnahmeende können mit ERROR
  und Prüflings-Exit beendet werden, statt ohne weitere Messung weiterzulaufen.
  Die Auswahl „Aufruf nach Aufnahmeende“ erhält die bisherigen Projektformate.
- #296 / #297: Ein Schleifenwächter erkennt Wiederholungen ohne Fortschritt.
  Sichere Standardwerte, Vorgaben je Rechner und Gruppenoptionen gelten auch
  für bestehende freigegebene Prüfprogramme.
- #298 / #299: Gebündelte Engine-Anzeigen mit niedriger UI-Priorität halten
  den Werkerabbruch bei hoher Ereignisrate bedienbar. Ergebnisaufzeichnung,
  Journal und Datenbank erhalten weiterhin den unveränderten Ereignisstrom.
- #300 / #301: Geräte werden unabhängig und mit eigenem Zeitbudget sicher
  abgeschaltet. Fehler oder Hänger eines Geräts verhindern die übrigen
  Abschaltversuche nicht. Noch laufende Abschaltaufrufe sperren die betroffenen
  Geräte bis zu ihrem tatsächlichen Ende.
- #302 / #303: Die Prüflingsbewertung zeigt in der Werkerkarte ein neutrales
  „+“ bei PASS und sonst „-“. Fachliche Bewertungen und gespeicherte Ergebnisse
  bleiben PASS, FAIL, ERROR beziehungsweise NRESULT.
- #304 / #305: Sicherer Zustand vor der Startfreigabe, begrenztes Beenden und
  Abschaltversuche bei Hintergrundabsturz und Windows-Abmeldung. Produktions-
  Geräteprofile werden vor der Startabschaltung geladen. Fehler erfordern eine
  begründete Quittierung je Prüfplatz, auch in der geteilten Werkeransicht.
  Die Notabschaltung arbeitet unabhängig vom Threadpool. Die Sofort-Abschaltung
  bleibt beim Beenden mit Enter, Leertaste und Tab erreichbar.

## Prüfungen und Betriebsgrenzen

Vor dem Merge müssen Windows-Build, Engine- und UI-Tests sowie die unveränderten
Coverage- und Wartbarkeitsgrenzen erfolgreich sein. Simulatoren prüfen die
Softwareabläufe; sie ersetzen keine Abnahme an der jeweiligen realen Anlage.
Ein blockierter nativer Treiber, Prozess-Kill oder Stromverlust kann weiterhin
eine erfolgreiche Softwareabschaltung verhindern. Hardwareseitige sichere
Zustände und Not-Halt bleiben erforderlich.

Details: [Schleifenwächter](schleifenwaechter.md),
[Ereignispumpe](ereignispumpe.md),
[sicherer Gerätezustand](sicherer-geraetezustand.md),
[Betriebsmodus und Laufzeit](betriebsmodus-und-laufzeit.md) und
[Werkerhandbuch](handbuch/werker.md).

## Abschluss und Veröffentlichung

Der Abschluss-PR schließt #293 und bestätigt 1.4.4. Nach erfolgreicher Prüfung
und Merge erzeugt der Main-Workflow am exakten Merge-Commit den Tag **v1.4.4**,
signierte Pakete und einen **unveröffentlichten Release-Entwurf** mit Notes,
Dokumentation, Quellen und Lizenznachweisen.

Daniel prüft die Anlagen und veröffentlicht den Entwurf anschließend selbst.
Dieser Abschluss veröffentlicht weder ein reguläres Release noch ein Pre-Release.
Maßgeblich sind der [Release-Ablauf](release-ablauf.md) und die
[Veröffentlichungsunterlagen](oeffentliche-veroeffentlichung.md).
