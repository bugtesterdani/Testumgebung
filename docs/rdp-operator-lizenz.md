# HTML-Werkeransicht über RDP: Offline-Freischaltung

Die Option `operator.html.rdp` gilt pro Windows-Installation und konfiguriertem
Prüfplatz. Lokal und für Abläufe ohne HTML-Werkeransicht wird keine Zusatzlizenz
benötigt. Ein vorhandener Lizenzschlüssel ist keine Voraussetzung zum Bauen.
Ohne eingebettetes öffentliches Prüfzertifikat bleibt nur HTML über RDP gesperrt.

## Erstes Schlüsselpaar und Build

1. **Nur auf dem Rechner des Lizenzausstellers**, im dafür vorgesehenen Windows-Konto,
   den separaten Signierer starten:
   `dotnet build Testumgebung.LicenseSigner.slnx -c Release`.
   Die Anwendung befindet sich danach unter
   `src/Testumgebung.LicenseSigner/bin/Release/net10.0-windows/`.
   Auf dem Ausstellerrechner muss für diesen Build die .NET-10-Desktop-Runtime
   verfügbar sein. Der Signierer wird nicht mit dem Prüfplatz-MSIX ausgeliefert.
2. **Öffentliches Zertifikat exportieren** wählen. Dabei wird der benutzerbezogene
   RSA-Schlüssel im Windows-CNG-Schlüsselspeicher nur angelegt, wenn er noch nicht
   existiert. Wer mit dem bisherigen Signierer schon einen Schlüssel exportiert hat,
   verwendet dasselbe Windows-Konto und damit denselben Schlüssel. Der private
   Schlüssel ist nicht exportierbar und wird nicht an GitHub, CI oder Prüfplätze übertragen.
3. **Nur** `operator-license-public.cer` nach
   `src/Testumgebung.Desktop/Licensing/operator-license-public.cer` legen.
   Die Datei ist ein echtes öffentliches X.509-Zertifikat (DER), kein Schlüsselcontainer.
   Alternativ kann ein einzelnes öffentliches X.509-Zertifikat (`.crt` oder `.cer`) für
   denselben RSA-Schlüssel über die MSBuild-Eigenschaft `OperatorLicenseCertificatePath`
   explizit vorgegeben werden. Kein PKCS#12/PFX und keine PEM-Schlüsseldatei ins Repository legen.
4. Desktop-App bzw. MSIX mit der bestehenden Pipeline neu bauen. Vertraut wird
   ausschließlich dem im Build eingebetteten Zertifikatsschlüssel, nicht einem vom
   Import mitgelieferten Zertifikat. Keine Installation in den Windows-Zertifikatsspeicher
   nötig. Die Lizenzsignatur ist unabhängig vom MSIX-Paketsignaturzertifikat.
   Bestehende `.tulic`-Dateien bleiben bei derselben RSA-Schlüsselpaarung gültig.

Der CNG-Schlüssel ist an das Windows-Konto gebunden. Geht das Konto mit seinem
Schlüsselspeicher verloren, lässt sich der Schlüssel mit diesem Tool nicht
wiederherstellen. Dann ein neues Schlüsselpaar anlegen, das öffentliche
Prüfzertifikat im Build ersetzen und die benötigten Lizenzen neu ausstellen.
Vor einem Austausch auch die bereits installierten Prüfplatz-Versionen
einplanen; sie kennen nur ihren eingebetteten Schlüssel.

## Lizenz für einen Prüfplatz ausstellen

1. Ein Windows-Administrator richtet den gemeinsamen Ordner einmalig in einer
   **erhöhten** PowerShell 7 auf dem Prüfplatzrechner ein. Ein bestimmtes Windows-Konto
   oder eine eigene Gruppe erhält Schreibzugriff, übrige Benutzer nur Lesezugriff:
   `pwsh -File build/initialize-operator-licensing.ps1 -LicenseAdminAccount 'RECHNER\Benutzer'`.
2. In Testumgebung den Prüfplatz auswählen. Unter **Verwaltung → System & Sicherung**
   die Prüfplatzanforderung (`.tureq`) exportieren. Nur diese Anforderung zum
   Aussteller übertragen.
3. Dort im Signierer **Anforderung signieren** wählen, Ziel prüfen und die signierte
   `.tulic` speichern. Die kleine GUI stellt unbefristete Lizenzen aus.
4. Die `.tulic` am passenden Prüfplatz unter **Verwaltung → System & Sicherung**
   importieren. App-Verwaltungsrecht und Schreibzugriff auf den Lizenzordner sind
   erforderlich. Testumgebung muss dafür nicht erhöht gestartet werden, wenn das
   Konto im ersten Schritt berechtigt wurde.

Die Bindung verwendet eine abgeleitete ID der Windows-Installation und den
normalisierten Prüfplatznamen. Den Namen nicht ändern, wenn die Lizenz
weiter gelten soll. Eine Neuinstallation oder Umbenennung erfordert ggf. eine
neue Lizenz. Die Dateien unter `%ProgramData%\Testumgebung.OperatorLicensing`
enthalten keine privaten Schlüssel. Es gibt keinen Online-Lizenzserver und
keinen sofortigen Offline-Widerruf. Die Freischaltung gilt im ausgelieferten
Build; sie ist keine Kontrolle über selbst veränderte Versionen des Quellcodes.

## Abnahme auf Windows

- Lokal ohne Lizenz: derselbe HTML-Ablauf bleibt ausführbar.
- RDP ohne gültige Lizenz: klare Meldung vor Laufstart.
- RDP mit falscher Installation, anderem Prüfplatz oder veränderter Datei:
  abgelehnt; mit korrekter Datei und verfügbarer Direct3D-Beschleunigung: Start.
- Gültige Lizenz ohne Direct3D: eigener Grafikhinweis. Die Lizenz ersetzt keinen
  GPU-fähigen Treiber und keine entsprechend konfigurierte RDP-Sitzung.
- Lauf nicht wegen späterem Sitzungswechsel oder Lizenzablauf unterbrechen;
  die Freischaltung wird beim nächsten Start neu beurteilt.
- Am echten RDP-Prüfplatz mit dem HID-Demoablauf scannen. Ein Windows-Build oder
  eine CLI-Simulation allein bestätigt weder RDP-Grafik noch HID-Fokus.
