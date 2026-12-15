# HTML-Werkeransicht – Laufzeit (H2)

Der Import und die Projektzuordnung sind in [HTML-Werkeransichten (H1)](html-werkeransichten.md) beschrieben.

## Implementierungsstand

H2 ist im Entwurf. Der Ressourcenhost stellt unveränderliche Speicher-Snapshots
mit separaten virtuellen HTTPS-Ursprüngen zur Verfügung. Fremde Ursprünge erhalten
403, fehlende lokale Dateien 404 und schreibende HTTP-Methoden 405. Antworten
enthalten MIME-Typ, Content-Security-Policy, Cache-Control und nosniff. Das ist
noch kein Nachweis einer vollständigen Browser-Netzwerkisolation.

## Anforderungen an die Desktop-Anbindung

- Microsoft Edge WebView2 Evergreen Runtime; die Anwendung prüft ihre Verfügbarkeit.
  Ohne Runtime bleiben Prüfprogramme ohne HTML-Ansicht nutzbar.
- Ein gemeinsames Environment, getrennte Composition-Controller und isolierte
  InPrivate-Sitzungen. Ein Controller darf ausschließlich die eingebetteten
  Dateien seines Ressourcen-Snapshots ausliefern. Die Projektdateien werden
  nicht auf die Festplatte entpackt. Browserinterne temporäre Profil- und
  Runtime-Dateien sind hiervon zu unterscheiden.
- Der Ressourcenfilter muss alle Anfragequellen umfassen. Navigation außerhalb
  des eigenen Ursprungs, Popups, Downloads und Berechtigungen sind zu unterbinden.
  Die CSP allein ersetzt den Ressourcenfilter nicht.
- Startbildschirm, Werkerabbruch, Sicherheitsbanner und Quittierung bleiben
  native WPF-Bedienelemente. HTML darf keine Sicherheitsentscheidung treffen.
  Bei blockiertem Platz ist die HTML-Anzeige zu verbergen.
- Bei Renderer-Ausfall bleibt der Prüflauf unabhängig; die native Ansicht
  bleibt verfügbar. Manuelles Neuladen erstellt eine neue Browserinstanz.
  Die Zustandskommunikation mit dem laufenden Test ist Teil von H3.

## Freigabeprüfung

Die tatsächliche Windows-Browserintegration, der Laufzeit-/Fehlerpfad, die
Fokus- und Overlaytests im Einzel- und Doppelplatz sowie die Lizenz- und
Paketprüfung sind vor Freigabe erforderlich. Die vorhandenen SafetyWatchdog-
und EscapeKeyHook-Mechanismen dürfen nicht vom Browser abhängig werden.

Die SDK-Abhängigkeit muss exakt gepinnt und mit allen betroffenen NuGet-
Lockfiles sowie dem geprüften Lizenzinventar eingecheckt werden. Solange der
Windows-Integrationsnachweis fehlt, darf dieser Entwurf nicht als fertige
HTML-Laufzeit freigegeben werden.
