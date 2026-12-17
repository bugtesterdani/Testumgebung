# HTML-Werkeransicht – Laufzeit und Ablaufbrücke (H2/H3)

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

- Ein gemeinsam genutztes Browser-Environment, bis zu zwei Composition-Controls pro
  Platz (Programm- und Schrittansicht) und ein neuer privater Profilname sowie virtueller HTTPS-Ursprung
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
wieder die Standardansicht. Eine Schrittansicht überlagert die Programmansicht, ohne deren Controller zu schließen.
Die bestehende globale EscapeKeyHook- und SafetyWatchdog-Logik bleibt unverändert.
Der Composition-Host behandelt kurze geroutete ESC-Ereignisse des Platzes.
Bei einem gemeldeten Rendererfehler wird der Controller geschlossen, ein
Protokolleintrag geschrieben und die native Ansicht mit einem Neulade-Hinweis
angeboten. Der Laufzustand bleibt unverändert. Nach dem Neuladen liefert `getState()` den aktuellen Zustand.

## H3: Ansichten im Ablauf

Die Programmansicht bleibt über Prüflinge hinweg bis Laufende offen. Eine
Schrittansicht ersetzt eine bestehende Schrittansicht; nach dem Schließen wird
die Programmansicht oder die Standardansicht sichtbar.

- **Werkeransicht anzeigen (HTML):** eingebettete Ansicht auswählen, Daten
  zeilenweise als `name = Ausdruck`, Lebensdauer (Gruppenende, Laufende oder
  explizites Schließen) und Live-Daten einstellen.
- **Werkeransicht aktualisieren:** Schritt- oder Programmansicht auswählen;
  Daten ersetzen oder auf oberster Objektebene zusammenführen.
- **Auf Werkeransicht warten:** Nachrichtentypen durch Semikolon trennen;
  Zuordnungen als `Variable = Feld`, Zeitlimit in Millisekunden (0 = nur
  abholen), optional Boolvariable und ERROR/weiter bei Zeitlimit.
- **Werkeransicht schließen:** Schrittansicht oder alle Ansichten schließen.

## JavaScript-Brücke

Die Version-1-Brücke wird vor den Seitenskripten eingebunden.

```js
const api = window.testumgebung;
api.onUpdate(data => { console.log(data); });
api.onLive(live => { console.log(live.state, live.measurements); });
api.onPrompt(prompts => { console.log(prompts); });
api.ready({ prompts: true, traces: false });

async function restore() {
    const state = await api.getState();
    console.log(state.data, state.live, state.prompts);
}
api.send("bestaetigt", { seriennummer: "12345" });
// Bei einem offenen Dialog: await api.answer(id, wert)
// Bei Abbruch: api.requestAbort()
```

Die Seite hat keinen direkten Gerätezugriff. Der Ablauf entscheidet, welche
Nachrichten übernommen werden. Dialogantworten werden wie native Antworten
validiert. Ohne rechtzeitiges `ready({prompts:true})` (2 Sekunden) bleibt die
native Dialoganzeige aktiv. Bilddialoge mit einem unterstützten lokalen Rasterbild
(PNG, JPEG, GIF, WebP, maximal 5 MiB) erhalten im Dialogobjekt `hasImage: true`
und `image` als Data-URL, die als Bildquelle verwendet werden kann. Lokale Dateipfade
werden nicht übermittelt. Nicht lesbare, nicht unterstützte oder zu große Bilder
bleiben in der nativen Dialoganzeige bedienbar.

Nachrichtentypen bestehen aus ASCII-Buchstaben, Ziffern, Bindestrich oder
Unterstrich (maximal 64 Zeichen). Eingehende Nachrichten sind auf 256 KiB
und 50 pro Sekunde je Ansicht begrenzt; der Puffer enthält maximal 1000
Nachrichten. Übernommene Nachrichten werden im Ergebnis protokolliert.
Live-Daten werden höchstens zehnmal pro Sekunde veröffentlicht. Kurven sind
nur mit `traces:true` enthalten und werden höchstens viermal pro Sekunde
aktualisiert (reduzierte Anzeige, volle Ergebnisaufzeichnung unverändert).
Bei Live-Nachrichten zwischen zwei Kurvenaktualisierungen ist `traces` null;
dabei soll die Seite ihre zuletzt dargestellte Kurve beibehalten. `getState()`
liefert den letzten Kurvenstand nach einem Neuladen.
Nach Notabschaltung werden Seitennachrichten nicht mehr verarbeitet.

## Prüfgrenzen

Auf WPF-Rendering-Tier 0 wechselt der Host vorsorglich zur nativen Ansicht.
Die tatsächliche Browser-, Grafik- und Fokusprüfung benötigt eine Windows-Umgebung
mit nutzbarer Direct3D-Unterstützung. Die Windows-Build-, Coverage- und Lizenz-Gates
bleiben Freigabevoraussetzungen.
