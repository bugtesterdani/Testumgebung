# HTML-Werkeransicht – Laufzeit (H2)

Der Import und die Projektzuordnung sind in [HTML-Werkeransichten (H1)](html-werkeransichten.md) beschrieben.

## Laufzeit und MSIX

Die Desktop-Anwendung verwendet Microsoft.Web.WebView2 1.0.4402.50 und den
Windows-SDK-Projektionspack 10.0.19041.57. Das Desktop-Target entspricht der
bereits bestehenden MSIX-Mindestversion Windows 10 2004 (10.0.19041.0).
Die separat installierte Microsoft Edge WebView2 Evergreen Runtime wird beim
Anwendungsstart geprüft. Fehlt sie, werden Prüfprogramme mit referenzierter
HTML-Ansicht vor der Engine-Erstellung abgelehnt. Prüfprogramme ohne HTML-Ansicht
bleiben startbar; eine nur importierte, unbenutzte Ansicht ist kein Startgrund.

## Ressourcen und Browser

- Ein gemeinsam genutztes Browser-Environment, ein Composition-Control pro
  sichtbarem Platz und ein neuer privater Profilname sowie virtueller HTTPS-Ursprung
  je Öffnung. Die HTML-Dateien werden niemals auf die Festplatte entpackt.
  Browserinterne temporäre Profil- und Runtime-Dateien sind hiervon zu unterscheiden.
- Nur die eingebetteten Ressourcen werden per WebResourceRequested ausgeliefert.
  Fremde Ursprünge erhalten 403, fehlende lokale Dateien 404, schreibende
  HTTP-Methoden 405. Die Antworten enthalten MIME-Typ, CSP, no-store und nosniff.
- Fremde Navigationen, Frames, Popups, Downloads, externe URI-Schemata und
  Berechtigungen sind gesperrt. Kontextmenü, Browser-Tastenkürzel, Zoom, Autofill,
  Passwortspeicherung und Host-Objekte sind deaktiviert; DevTools nur bei
  --development. Der Filter ersetzt keine systemweite Netzwerkisolation.
  Browser-eigene Hintergrundverbindungen und Non-HTTP-Protokolle müssen
  getrennt von Seitenanfragen bewertet werden.

## Native Bedienung und Fehlerverhalten

Die programmweite HTML-Ansicht wird erst nach tatsächlichem Start des
Prüflaufs im Einzel- oder Doppelplatz angezeigt. Die native Kopfleiste zeigt
Platz, Status und Werkerabbruch. Native Werkerinteraktionen werden bei aktiver HTML-Ansicht
als WPF-Overlay mit den vorhandenen Eingabe- und Bestätigungsbefehlen dargestellt.
Bei Sperre oder Notabschaltung wird der Browser geschlossen und ausschließlich das
native Sicherheits-/Quittierungspanel angezeigt; beim Werkerabbruch erscheint
wieder die Standardansicht. H3 ergänzt die Schrittansicht und dialogbezogene Datenbrücke.
Die bestehende globale EscapeKeyHook- und SafetyWatchdog-Logik bleibt unverändert.
Der Composition-Host behandelt kurze geroutete ESC-Ereignisse des Platzes.
Bei einem gemeldeten Rendererfehler wird der Controller geschlossen, ein
Protokolleintrag geschrieben und die native Ansicht mit einem Neulade-Hinweis
angeboten. Der Laufzustand bleibt unverändert. Die Zustandskommunikation mit
dem laufenden Test folgt in H3.

## Freigabestatus und Prüfgrenzen

H2 befindet sich im Draft-PR. Der isolierte Host kompiliert; eine fehlende
Windows-SDK-Projektion wurde im lokalen Lauf identifiziert und korrigiert.
Der lokale Grafiktest scheitert danach an fehlender Direct3D-Unterstützung der
Testumgebung. Auf WPF-Rendering-Tier 0 wechselt der Host vorsorglich ohne Browser zur
nativen Ansicht. Der vollständige Desktop-/UI-Testprojekt-Build, der Runtime- und Ressourcen-Testlauf
sowie die deterministischen WPF-Tests für Rückfall, Reload, Prompt-Layer, Sperre und geroutetes ESC
waren in einer separaten lokalen Quellcodekopie erfolgreich (SDK 10.0.403, Runtime 10.0.15; Release-Pins unverändert). Eine echte Browser- und Fokusprüfung auf Windows mit nutzbarem
Grafikgerät sowie die vollständigen Windows-Coverage- und Lizenz-Gates bleiben
Freigabevoraussetzungen. Die Integration behandelt gemeldete Browserprozessfehler;
ein Fehler im WPF-/Direct3D-Host selbst ist hiervon zu unterscheiden.

Die mitgelieferten SDK-Lizenztexte und die originalen Paket-Lockhashes sind
gepinnt; der Windows SDK Projection Pack wird mit zwei konkreten
Binärdatei-Hashes geprüft. Keine pauschale Zulassung anderer SDK-Versionen.
