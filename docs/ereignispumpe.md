# Bedienbare Oberfläche bei hoher Engine-Ereignislast

Engine-Ereignisse jeder Prüfplatzanzeige und jeder gezielten Debug-Ausführung
werden durch eine eigene Ereignispumpe geführt. Auf dem Engine-Thread werden
sie nur eingereiht. Es gibt höchstens einen ausstehenden Anzeigeauftrag.
Der Desktop führt ihn mit WPF-Priorität `Background` aus, unterhalb von `Input`.
Ein Auftrag übernimmt höchstens 2000 Ereignisse und gibt den UI-Thread nach
etwa 15 ms wieder frei. Auch die Anwendung eines bereits übernommenen Stapels
wird unterbrochen, wenn das Zeitbudget aufgebraucht ist. Eine einzelne laufende
UI-Aktion kann nicht unterbrochen werden.

Ist nichts ausstehend, wird sofort ein Hintergrundauftrag angefordert. Bei
Rückstau folgt der nächste Auftrag nach ungefähr 100 ms. Eingaben können
zwischen den Aufträgen verarbeitet werden. Die Warteschlange verwirft bei hoher
Last keine Ereignisse; entsprechend kann die Anzeige der Engine nachlaufen.

## Zusammenfassung der Anzeige

- Live-Ausgabe wird je Schritt und Kanal zusammengefasst. Wie bisher bleiben
  die letzten 20.000 Zeichen sichtbar. Der letzte gesetzte Status beziehungsweise
  Prozentwert gilt; ein Reset entfernt zuvor ausstehende Inhalte dieser Karte.
- Von Zustands- und Kurvenaktualisierungen innerhalb eines Abschnitts wird nur
  der letzte Stand angezeigt.
- Bei mehr als 1000 ausstehenden Ereignissen werden unmittelbar aufeinanderfolgende
  gleiche Diagnosen derselben Node-ID gezählt, etwa `Hinweis (1.234×)`.
  Identische aufeinanderfolgende Schritt-Protokollzeilen bekommen ebenfalls einen
  Zähler in der Statusspalte. Node-ID, Meldung, Bewertung, Wert, Einheit und Grenzen
  müssen übereinstimmen. Andere Werte oder Quellen bleiben getrennt.
- Alle übrigen Ereignisse bilden Reihenfolgegrenzen. Insbesondere Dialoge,
  Werkerantworten, DUT-Starts/-Abschlüsse, Abbruch, Pause/Fortsetzung,
  Gruppenstarts/-Abschlüsse und Versionswechsel werden einzeln und in ihrer
  ursprünglichen Reihenfolge verarbeitet. Schrittbewertungen bleiben erhalten.

Die bestehenden Anzeigegrenzen (acht Live-Karten, 2000 Protokollzeilen) gelten
weiterhin. Die Zusammenfassung betrifft ausschließlich die Anzeige.
`ResultRecorder`, Journal-/Datei-/Datenbankaufzeichnung und
`RecordReferenceProgress` empfangen weiterhin die ursprünglichen Ereignisse
direkt im Engine-Kontext. An Datenformaten und Freigabeidentitäten ändert sich nichts.

## Native Live-Kurve und Zeichenaufwand

Die Vorschau aus dem Aufnahmebaustein, das Zusammenfassen von `TraceUpdated` innerhalb des Pumpenstapels und das Neuzeichnen der nativen Kurve sind verschiedene Ebenen. Die Engine bewertet weiterhin sämtliche Messpunkte. `StationViewModel` merkt sich den letzten empfangenen Vorschau-Datensatz je Prüfplatz. Regulär gilt `Anzeige.KurveAktualisierungMs` (500 ms, 100–5000); ein ausstehender Termin wird über `IUiDispatcher.PostBackground(action, delay)` mit der vorhandenen Uhr geplant. Erstes Snapshot, erste Grenzverletzung, Aufnahme-/Laufende und Abbruch umgehen das Intervall. Beim DUT-Start werden geplante alte Daten verworfen. Manuelle Einzelpunkt-Schrittabschlüsse allein umgehen den Takt nicht. `LastHtmlTrace` bleibt von der nativen Drosselung unabhängig.

`WaveformPlotViewModel` verwendet bei gleicher Kanal-/Einheitenstruktur dieselben Teilansichten, Legenden- und Linienserien. Die Zeitachse wird bei identischen Zeitrastern einmal aufgebaut; unterschiedliche Raster werden sortiert zusammengeführt. Metadaten werden je Kanal einmal dekodiert und für Resampling sowie Teilansichten gemeinsam verwendet. Linien werden für große sichtbare Bereiche mit Min-/Max-Spitzen je Plotspalte gezeichnet. Messpunktmarker erscheinen nur bis etwa ein Marker je sechs logische Pixel, interpolierte Punkte bleiben Linien. Die WPF-Ebene `WaveformMarkerLayer` bündelt Messpunkt-, Verletzungs- und Ausnahme-Marker in Geometrien; die Ausnahme-Tooltip-Suche nutzt die Mauskoordinate. Ein einmal registrierter verborgener oder minimierter View hält nur den letzten Datenstand; mehrere tatsächlich sichtbare Bindings desselben Modells werden berücksichtigt. Headless-Verbraucher berechnen die Kurve weiterhin unmittelbar.

Reproduzierbarer lokaler Benchmark (Release, 4000 Punkte, fünf Kanäle, zwei Einheiten, 15 Aktualisierungen nach Initialaufbau):

```powershell
dotnet test tests/Engine.Tests/Engine.Tests.csproj -c Release --filter FullyQualifiedName~Benchmark_4000_points_two_units_reports_median_and_reuses_all_objects --logger "console;verbosity=detailed"
```

Die Messung in [PR #361](https://github.com/bugtesterdani/Testumgebung/pull/361) ergab lokal 5,84 ms Median, 12,79 ms Maximum und keine neuen Pane-, Kanal- oder Linieninstanzen bei unveränderter Struktur. Rechner, Build und Instrumentierung beeinflussen die Zeiten; dies ist keine Echtzeitgarantie. Windows-UI-Tests prüfen die Wiederverwendung tatsächlicher WPF-Elemente, Zoommarker und Ausnahme-Tooltip.

## Werkerabbruch und Laufabschluss

Der Klick fordert den Abbruch direkt bei der Engine an und zeigt die Anforderung
sofort an. Das wartet nicht auf ältere Protokoll- oder Live-Ereignisse. Die
nummerierte Engine-Bestätigung und Exit-Folge folgen geordnet über die Pumpe.
Auch ein erneuter Abbruch geht direkt zur Engine.

Bei wartenden Werkerdialogen wird auch die Antwortregistrierung in dieselbe
Warteschlange eingereiht. Sie kann die Anzeige nicht mit höherer Priorität
überholen; Anzeige und Antwort verwenden dieselbe Karte.

Code-Haltepunkte werden ebenfalls über die Pumpe ihres normalen oder gezielten
Laufs angezeigt. Ein zuvor eingereihtes Schrittereignis kann den Pausenmarker
dadurch nicht nachträglich als laufend markieren.

Eine Abschlussanzeige wird erst nach den vorher eingereihten Ereignissen
angewendet. Erst danach wird der nächste Start freigegeben. Damit werden auch
bei einem schnellen Neustart alle Dialog-, Gruppen- und Abschlusssignale des
vorherigen Laufs verarbeitet, bevor die Anzeige zurückgesetzt wird.
Gezielte Debug-Ausführungen teilen sich die Pumpe ihrer Debug-Ansicht. Auch wenn
mehrere Aufrufe vor dem nächsten Anzeigeauftrag enden, bleiben ihre Ereignisse
und Abschlussanzeigen in der Warteschlange erhalten.
Normale Starts und Simulationen warten zusätzlich auf das Ende aktiver gezielter
Debug-Ausführungen und deren ausstehende Anzeigen. Sobald die Debug-Pumpe leer
ist, werden die Startknöpfe automatisch aktualisiert. Weitere gezielte Aufrufe
können weiterhin vor dem nächsten Anzeigeauftrag eingereiht werden.

Tests prüfen unter anderem ein 100.000-Ereignisse/s-Szenario auf einem echten
WPF-STA-Dispatcher: Klick, Engine-Abbruchsignal und sichtbares Werkerbanner
müssen innerhalb einer Sekunde angenommen beziehungsweise sichtbar werden.
Tests ohne UI-Ereignisschleife und CLI-Aufrufe verwenden weiterhin einen sofort
ausführenden Dispatcher; dessen Hintergrundaufträge werden ohne Rekursion abgearbeitet.
