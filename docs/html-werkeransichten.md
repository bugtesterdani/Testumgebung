# HTML-Werkeransichten (H1)

HTML-Werkeransichten sind eingebettete, versionierte Dateien eines Prüfprogramms.
Sie können einer programmweiten Ansicht oder einzelnen Prüfschritten zugeordnet
werden. H1 speichert und prüft die Ansichten; die Anzeige, Vorschau und
Kommunikation mit dem Prüfablauf folgen mit H2–H4. In H1 wird kein HTML ausgeführt.

## Einrichtung im Editor

1. Unter **Eigenschaften: Projekt → Werkeransichten (HTML)** den Namen eingeben
   und **Ordner importieren** wählen. Bleibt der Name leer, wird der Ordnername
   verwendet.
2. Der Ordner muss eine Einstiegsdatei **index.html** enthalten. Unterordner für
   CSS, JavaScript, Bilder und Fonts sind möglich. Die Dateiliste zeigt die
   eingebetteten Dateien mit Größen; Hinweise auf externe Verweise erscheinen
   bei der jeweiligen Datei.
3. Eine Ansicht auswählen und über **Durch Ordner ersetzen** eine neue
   Dateiversion einlesen. Alte Dateien, die im neuen Ordner fehlen, werden damit
   entfernt. Eine ungültige Eingabe ändert die vorhandene Ansicht nicht.
4. **Als Ordner exportieren** schreibt die Dateien in einen leeren Zielordner.
   Bestehende Dateien werden nicht überschrieben.
5. **Umbenennen** bzw. **Löschen** sind nur möglich, wenn die Ansicht nicht
   verwendet wird. Die Meldung listet betroffene Schritte einschließlich
   Gruppenbausteinkörper und die programmweite Verwendung auf.
6. Programmweite Ansicht und LiveData (standardmäßig an) auswählen. Über die
   Schritteigenschaften lässt sich eine andere eingebettete Ansicht zuordnen.
   Eine leere Auswahl bedeutet keine eigene Ansicht.

Die Dateien werden vollständig im Projekt gespeichert, nicht als Pfad zum
Importordner. Git/SVN versioniert damit die HTML-Dateien als Bestandteil der
Projektdatei. Jede Ansicht erhält in der Freigabe einen eigenen SHA-256-Fingerabdruck.
Der Versionsvergleich nennt hinzugefügte, entfernte und geänderte Dateien.

## Regeln

- Namen und Dateipfade sind ohne Berücksichtigung der Groß-/Kleinschreibung
  eindeutig; index.html muss exakt so im Wurzelordner vorliegen.
- Ausschließlich relative Pfade mit /; keine Laufwerksbuchstaben, leeren
  Segmente, Punkt-/Elternpfade oder Verknüpfungen. Keine Windows-reservierten
  Dateinamen und keine potenziell mehrdeutigen URL-Pfade.
- Endungen: .html, .css, .js, .mjs, .json, .svg, .png, .jpg, .jpeg, .webp,
  .gif, .woff2, .woff, .ttf.
- Maximal 5 MiB pro Datei und 20 MiB pro Ansicht; feste Grenzen.
- Externe HTTP(S)- und protokollrelative Verweise werden in HTML/CSS/JS als
  Warnung gemeldet. Der Import lädt keine externen Ressourcen nach. H2 wird
  Netzwerkzugriffe in der HTML-Laufzeit blockieren.
- Die Kommandozeile check prüft dieselben Regeln. Warnungen allein verhindern
  keine Freigabe.

## Gruppenbausteine

In der Baustein-Bibliothek **Gruppenbaustein exportieren** wählen. Das Paket
enthält den ausgewählten Gruppenbaustein, aufgerufene Gruppen-/Codebausteine und
die tatsächlich referenzierten HTML-Ansichten. Beim Import wird eine gleichnamige
Ansicht mit identischem Inhalt wiederverwendet; unterschiedliche Inhalte werden
nur nach ausdrücklicher Bestätigung ersetzt. Ablehnen bricht den Import ab,
ohne das Projekt zu verändern. Kollidierende Baustein- oder Knoten-IDs und
abweichende DLL-Inhalte werden abgelehnt.

Auch Kopieren, Ausschneiden, Einfügen und Duplizieren von Schritten bzw. Gruppen erhalten die direkt referenzierten HTML-Ansichten. Projektübergreifendes Einfügen übernimmt fehlende Ansichten und fragt bei abweichenden gleichnamigen Dateien vor dem Ersetzen nach.

Ressourcen, Grenzwerte und andere projekt- oder prüfplatzspezifische
Abhängigkeiten sind weiterhin am Zielprojekt zu prüfen. Ein exportierter
Baustein ist keine eigenständige produktive Freigabe.
