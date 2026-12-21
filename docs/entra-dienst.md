# Lokaler Entra-Anmeldedienst

Die separate Lösung `Testumgebung.EntraBroker.slnx` enthält die separat baubare Anmeldeanwendung für den festen HTTPS-Rückruf auf `https://localhost:5001`. Die Desktop-App startet die Anmeldung im Browser. Der Dienst löst den Code bei Entra ein und liefert einmalig die geprüfte Benutzeridentität für genau diesen Anmeldeversuch. Entwickler- und Freigaberechte werden danach anhand der Zugangskonfiguration der Testumgebung ausgewertet.

## Voraussetzungen

- Die bestehende Entra-App ist als **Web** registriert. Anwendungs-ID, Mandanten-ID und die vollständige registrierte Adresse einschließlich Pfad müssen bekannt sein.
- Windows und die x64 ASP.NET-Core- sowie Windows-Desktop-Runtime 10.0.16 oder ein neuerer Sicherheitsstand derselben Hauptversion. Der Dienst wird separat gebaut und installiert.
- Port 5001 ist lokal frei. Ein vertrauenswürdiges TLS-Zertifikat für `localhost` liegt mit privatem Schlüssel in **Lokaler Computer → Eigene Zertifikate**. Der Browser und Windows müssen dessen Kette vertrauen.
- Als App-Nachweis entweder ein in Entra registriertes RSA-App-Zertifikat mit privatem Schlüssel im selben Windows-Speicher oder der Wert eines Entra-Client-Secrets. Für den App-Nachweis empfiehlt sich ein anderes Zertifikat als für TLS. Entra erwartet pro Tokenanfrage einen dieser Nachweise.

## Offizieller Download

Im GitHub-Release stehen das MSIXBundle der Hauptanwendung und zwei gleichversionierte Broker-Pakete bereit:

- `Testumgebung-EntraBroker_<Version>_x64.msixbundle`: signiertes eigenständiges Windows-Paket für den Standalone-Betrieb. Es verwendet denselben Publisher und dasselbe Codesignaturzertifikat (`Testumgebung-Signer.cer`) wie die Hauptanwendung, aber eine eigene Paketidentität.
- `Testumgebung-EntraBroker-<Version>-win-x64.zip`: für die optionale Windows-Dienstregistrierung mit eigenem virtuellen Dienstkonto oder die bisherige manuelle Standalone-Installation.

Die Prüfsummen stehen in `SHA256SUMS.txt`; für das ZIP gibt es zusätzlich eine eigene SHA-256-Datei. Wer die Anwendung aus dem Quellcode bauen möchte, verwendet die separate Lösung. Das Signierzertifikat ersetzt weder das HTTPS- noch das Entra-App-Zertifikat.

### MSIXBundle installieren und einrichten

1. Dem vorhandenen öffentlichen Codesignaturzertifikat auf dem Prüfplatz vertrauen, sofern nicht bereits für die Hauptanwendung erfolgt. Das Broker-MSIXBundle im administrierenden Windows-Konto installieren. Die oben genannten .NET-Runtimes bleiben erforderlich.
2. Im Startmenü **Testumgebung – Entra-Broker einrichten** öffnen und die administrative Bestätigung erteilen. Mandant, Anwendung, Zertifikate bzw. Client-Secret und das vorhandene separate Windows-Standardkonto auswählen wie unten beschrieben. Die MSIX-Einrichtung schreibt nur die rechnerweite geschützte Konfiguration und Schlüsselrechte; die Programmdateien bleiben in der Windows-Paketverwaltung. Die Dienstoption ist hier nicht verfügbar.
3. Das gleiche Broker-MSIXBundle auch unter dem vorgesehenen Standardkonto installieren bzw. durch die IT für dieses Konto bereitstellen. Unter diesem Konto **Testumgebung – Entra-Broker starten** im Startmenü wählen. Nicht als Administrator und nicht als Werker starten.
4. Für Updates eine höhere Version mit derselben Paketidentität installieren; bei der Versionierung beide Konten aktualisieren. Vor dem Wechsel zwischen ZIP-Dienst und MSIX den bisherigen Broker stoppen; einen vorhandenen Dienst muss die IT vor dem Wechsel entfernen. Port 5001 darf nur einmal belegt sein.

#### MSIX-Broker per Kommandozeile starten

Nach der Installation registriert Windows den Ausführungsalias `Testumgebung.EntraBroker.exe` im jeweiligen Benutzerkonto. Der versionierte WindowsApps-Ordner muss nicht bekannt sein. In PowerShell oder CMD:

```powershell
Testumgebung.EntraBroker.exe --help
Testumgebung.EntraBroker.exe --setup
Testumgebung.EntraBroker.exe --standalone
```

`--setup` erkennt automatisch die MSIX-Paketidentität und öffnet die administrative MSIX-Einrichtung; `--setup-msix` bleibt ebenfalls möglich. Ohne Argument öffnet sich die Einrichtung. `--standalone` nur unter dem vorgesehenen separaten Standardkonto starten. Der Dienstbetrieb bleibt dem ZIP vorbehalten. Die beiden Startmenüeinträge bleiben unverändert.

Falls Windows den Alias nicht findet, unter **Einstellungen → Apps → Erweiterte App-Einstellungen → App-Ausführungsaliase** den Broker-Alias aktivieren und ein neues Terminal öffnen. Das Paket muss für das Konto installiert sein, das den Befehl ausführt. Bei gleichnamiger ZIP-EXE im aktuellen Ordner den installierten Alias explizit mit `& "$env:LOCALAPPDATA\Microsoft\WindowsApps\Testumgebung.EntraBroker.exe" --help` aufrufen.

Die Paketdeinstallation entfernt die jeweilige App-Registrierung, nicht die bewusst rechnerweit abgelegte Konfiguration, Zertifikate oder erteilte Schlüsselrechte. Diese bei endgültiger Außerbetriebnahme durch die IT prüfen und gezielt entfernen.

## Separat bauen

Aus dem Projektordner bauen. Der Publish-Ordner enthält den Dienst, ohne die ASP.NET-Core-Laufzeit mitzuliefern.

```powershell
dotnet test Testumgebung.EntraBroker.slnx -c Release
dotnet publish src/Testumgebung.EntraBroker/Testumgebung.EntraBroker.csproj -c Release -r win-x64 --self-contained false -o artifacts/entra-broker
```

Für die Ausführung gibt es zwei Möglichkeiten. Eine separat gestartete Anwendung braucht keinen Eintrag in der Windows-Dienstverwaltung. Beide Modi verwenden denselben Publish-Build und dieselbe Verbindung zur Desktop-App. Pro Prüfplatz kann nur einer der Modi Port 5001 belegen.

## Grafische Einrichtung aus ZIP (auch als Dienst)

Das verifizierte Release-ZIP in einen nur für die IT änderbaren lokalen Ordner entpacken. `Testumgebung.EntraBroker.exe --setup` (oder Doppelklick ohne Argument bei manuellem Start) öffnet den Einrichtungsassistenten. Die Einrichtung fordert Administratorrechte an; der spätere Broker läuft weiterhin unter einem eigenen Dienst- bzw. Standardkonto ohne Administratorrechte.

1. Mandanten-ID, Anwendungs-ID und exakt registrierte HTTPS-Rückrufadresse eingeben. Eine vorhandene Broker-Konfiguration wird soweit möglich übernommen.
2. **HTTPS-Zertifikat für localhost:** ein bereits installiertes Zertifikat aus **Lokaler Computer → Eigene Zertifikate** auswählen oder die vorhandene PFX/P12-Datei mit Kennwort beziehungsweise PEM-Zertifikat und zugehörige Private-Key-Datei wählen. Ein kombinierter PEM-Inhalt kann als Zertifikat und Schlüssel ausgewählt werden. Das TLS-Zertifikat muss zeitlich gültig sein, einen privaten Schlüssel und den DNS-Namen localhost im SAN enthalten; bei expliziter EKU muss Serverauthentifizierung erlaubt sein.
3. **Entra-App-Zertifikat:** getrennt auswählen/importieren (RSA, in der Entra-App registriert). Alternativ Client-Secret wählen und verdeckt eingeben; leer behält einen vorhandenen geschützten Wert. Das Assistentenfenster zeigt keine gespeicherten Secrets an. PFX-/PEM-Kennwörter werden nur zum Import verwendet.
4. Eine vertrauenswürdige TLS-Kette ist erforderlich. Ein bereits vertrauenswürdiges localhost-Zertifikat wird wiederverwendet. Ein ausgewähltes selbstsigniertes localhost-Endzertifikat kann nach ausdrücklicher Bestätigung dem Computer-Vertrauensspeicher hinzugefügt werden; fremde Stamm- oder Zwischenzertifikate muss die IT ggf. separat installieren.
5. **Als Windows-Dienst registrieren** wählen (virtuelles Konto `NT SERVICE\TestumgebungEntra`, optional automatischer Start) oder ohne Dienst den Namen eines eigenen vorhandenen Windows-Standardkontos eingeben. Der Assistent prüft vor der Rechtevergabe, ob der Name ein einzelnes Benutzerkonto bezeichnet und ob es (auch indirekt) Mitglied der lokalen Administratorengruppe ist. Gruppen, Systemkonten, das einrichtende Konto und bei nicht verifizierbarer Mitgliedschaft auch das betroffene Konto werden abgelehnt. Keine Freigabe für das normale Werkerkonto erteilen.
6. **Einrichtung übernehmen** prüft die Angaben, importiert Zertifikate im Maschinenkontext ohne Exportoption, erteilt dem vorgesehenen Konto Leserechte an unterstützten privaten CNG/CAPI-Schlüsseln, richtet die festen Programm- und Konfigurationsordner mit geschützten ACLs ein und schreibt `broker.json` sowie bei Bedarf den DPAPI-Blob. Die Programmdateien werden nach `%ProgramFiles%\TestumgebungEntra` kopiert; Private-Key-, PFX- und Konfigurationsdateien werden nicht in den Programmordner kopiert. Ein bestehender laufender Broker muss vorher beendet werden. Bei einem vorhandenen Dienst mit anderem Installationspfad oder einem Wechsel vom Dienst zu Standalone die IT-Migration zuerst durchführen; der Assistent entfernt keinen Dienst automatisch.
7. Den ausgegebenen **TLS-SHA-256-Fingerabdruck** in der Testumgebung unter **Einstellungen → Zugang und Rechte** eintragen. Im Dienstmodus den Dienst über die Schaltfläche starten; im Standalone-Modus unter dem eingerichteten Standardkonto `Testumgebung.EntraBroker.exe --standalone` aus dem Installationsordner starten.

Bei einem Fehler bleibt die Einrichtung ohne automatischen Dienststart; den gemeldeten Schritt korrigieren und erneut übernehmen. Bereits installierte Zertifikate und ihre anderen Schlüsselberechtigungen werden nicht pauschal gelöscht. Bei Kontowechsel oder Rotation muss die IT nicht mehr benötigte Schlüsselrechte kontrollieren und ggf. entfernen. Die Windows-Zertifikatsprüfung und das TLS-Pinning der Desktop-Anwendung bleiben unverändert.

## Ohne Windows-Dienst starten (manuelle Alternative)

1. Die IT erstellt ein eigenes Windows-Standardkonto für die Anmeldeanwendung. Prüfplatzbenutzer erhalten keinen Zugriff auf dieses Konto. Die EXE und ihre DLLs liegen in einem Ordner, den nur die IT ändern kann.
2. Den geschützten Konfigurationsordner `%ProgramData%\TestumgebungEntra` und die Konfiguration wie unten einrichten. Beim `icacls`-Befehl das virtuelle Dienstkonto durch das eigene Windows-Konto ersetzen. Die Administratorengruppe und SYSTEM behalten Vollzugriff. Das Konto der Anmeldeanwendung erhält nur Lesen und Ausführen. Bei einem Wechsel von einem bestehenden Dienst muss die alte Lesefreigabe entfernt werden.
3. Diesem Konto in `certlm.msc` Leserechte auf den privaten TLS-Schlüssel und gegebenenfalls den privaten App-Schlüssel geben. App-Zertifikat oder Client-Secret wird einmalig wie unten beschrieben eingerichtet.
4. Die IT startet die Anwendung unter dem eingerichteten Konto mit `Testumgebung.EntraBroker.exe --standalone`. Solange der Prozess läuft, kann die Testumgebung sich anmelden. Die IT kann den Start über die Windows-Aufgabenplanung übernehmen lassen. Bei der Aufgabenplanung kein Häkchen für erhöhte Rechte setzen.

Das Windows-Konto der Anmeldeanwendung muss sich vom normalen Prüfplatzkonto unterscheiden. Der Prozess prüft die Zugriffsregeln anhand seines tatsächlichen Windows-Kontos. Die Anmeldeanwendung kann auch ohne sichtbares Fenster aus der Aufgabenplanung laufen.

## Alternativ als Windows-Dienst installieren (manuell)

Die IT kopiert den Publish-Inhalt nach `C:\Program Files\TestumgebungEntra`. Der Ordner und die ausführbaren Dateien dürfen nur durch Administratoren oder SYSTEM geändert werden. Anschließend in einer erhöhten PowerShell den Dienst anlegen und auf das eigene virtuelle Dienstkonto umstellen:

```powershell
$brokerExe = 'C:\Program Files\TestumgebungEntra\Testumgebung.EntraBroker.exe'
New-Service -Name TestumgebungEntra -DisplayName 'Testumgebung Entra-Anmeldung' `
    -BinaryPathName ('"{0}"' -f $brokerExe) -StartupType Manual
sc.exe config TestumgebungEntra obj= 'NT SERVICE\TestumgebungEntra' start= auto
if ($LASTEXITCODE) { throw 'Dienstkonto konnte nicht eingerichtet werden.' }

$brokerDir = Join-Path $env:ProgramData 'TestumgebungEntra'
New-Item -Path $brokerDir -ItemType Directory -ErrorAction Stop | Out-Null
icacls.exe $brokerDir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' 'NT SERVICE\TestumgebungEntra:(OI)(CI)RX'
if ($LASTEXITCODE) { throw 'Dienstordner konnte nicht abgesichert werden.' }
icacls.exe $brokerDir /setowner '*S-1-5-32-544'
if ($LASTEXITCODE) { throw 'Eigentümer konnte nicht gesetzt werden.' }
```

Bei einem bereits vorhandenen Dienstordner prüft die IT zuerst Eigentümer, Berechtigungen und Inhalt. Die Einrichtung erwartet einen Ordner ohne Verknüpfungen. Das Dienstkonto benötigt Leserechte auf dem privaten TLS-Schlüssel und bei Zertifikatsanmeldung auch auf dem privaten App-Schlüssel. Die IT setzt sie in `certlm.msc` über **Alle Aufgaben → Private Schlüssel verwalten**. Wenn eine PFX-Datei importiert wird, den Schlüssel ohne Exportoption importieren. Das PFX-Kennwort wird nur beim Import benötigt.

Den SHA-256-Fingerabdruck eines installierten Zertifikats kann die IT über dessen Windows-Fingerabdruck ermitteln:

```powershell
$brokerCert = Get-Item 'Cert:\LocalMachine\My\WINDOWS_FINGERABDRUCK'
$sha256 = [Security.Cryptography.SHA256]::Create()
try { [BitConverter]::ToString($sha256.ComputeHash($brokerCert.RawData)).Replace('-', '') }
finally { $sha256.Dispose() }
```

Im geschützten Dienstordner `broker.json` anlegen. Nach dem Schreiben den Eigentümer auf die Administratorengruppe setzen. Die Beispielwerte für IDs, Pfad und Fingerabdrücke durch die echten Werte ersetzen.

```json
{
  "EntraBroker": {
    "TenantId": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
    "ClientId": "11111111-2222-3333-4444-555555555555",
    "Callback": "https://localhost:5001/Anmeldung",
    "TlsCertificateSha256": "SHA256_DES_LOKALHOST_TLS_ZERTIFIKATS",
    "AppCertificateSha256": "SHA256_DES_ENTRA_APP_ZERTIFIKATS"
  }
}
```

```powershell
icacls.exe (Join-Path $brokerDir 'broker.json') /setowner '*S-1-5-32-544'
if ($LASTEXITCODE) { throw 'Eigentümer der Konfiguration konnte nicht gesetzt werden.' }
```

### Bei Verwendung eines Client-Secrets

`AppCertificateSha256` aus `broker.json` entfernen. In **Windows PowerShell 5.1** als Administrator das Secret verdeckt eingeben und mit DPAPI an diesen Rechner binden. Der Blob muss im zuvor abgesicherten Dienstordner verbleiben. DPAPI im Rechnerkontext ist auf die Windows-Dateirechte angewiesen. Das Dienstkonto prüft diese Rechte beim Start und bricht bei zu weit gefassten Freigaben ab.

```powershell
Add-Type -AssemblyName System.Security
$brokerDir = Join-Path $env:ProgramData 'TestumgebungEntra'
$secretPath = Join-Path $brokerDir 'client-secret.dpapi'
$secret = Read-Host 'Entra Client-Secret (Wert)' -AsSecureString
if ($secret.Length -eq 0) { $secret.Dispose(); throw 'Das Secret ist leer.' }
$pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secret)
$bytes = $null
try {
    $bytes = [Text.Encoding]::UTF8.GetBytes([Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer))
    $encrypted = [Security.Cryptography.ProtectedData]::Protect(
        $bytes, $null, [Security.Cryptography.DataProtectionScope]::LocalMachine)
    [IO.File]::WriteAllBytes($secretPath, $encrypted)
} finally {
    if ($null -ne $bytes) { [Array]::Clear($bytes, 0, $bytes.Length) }
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer)
    $secret.Dispose()
}
icacls.exe $secretPath /setowner '*S-1-5-32-544'
if ($LASTEXITCODE) { throw 'Eigentümer des Secret-Blobs konnte nicht gesetzt werden.' }
```

Bei Rotation den Dienst stoppen, den Nachweis im geschützten Ordner oder Zertifikatsspeicher ersetzen und neu starten.

## Desktop-App verbinden

1. Die Anmeldeanwendung im gewählten Modus starten. Beim Windows-Dienst `Start-Service TestumgebungEntra` verwenden. Bei einem Fehler die Konsolenausgabe oder die Windows-Ereignisanzeige prüfen. Häufige Ursachen sind ein belegter Port, ein fehlender privater Schlüssel oder ein unzulässiger Zugriff auf die Konfiguration.
2. Unter **Einstellungen → Zugang und Rechte** dieselbe Anwendungs-ID, Mandanten-ID und vollständige **Entra-Umleitungs-URI** eintragen.
3. Unter **SHA-256-Fingerabdruck des lokalen Entra-Dienstes** den Fingerabdruck des **TLS-Zertifikats** eintragen. Der Prüfplatz verifiziert bei jeder Anmeldung Zertifikatskette, Host und diesen Fingerabdruck. Die Datei `zugang.json` vor Änderungen durch normale Prüfplatzkonten schützen.
4. Rechtequelle wie gewohnt wählen und einen echten Browser-Anmeldeversuch durchführen. Die IT prüft sowohl ein berechtigtes Konto als auch ein Konto ohne Prüfplatzrechte.

Der Dienst lauscht auf Loopback. Browser- und Abrufschlüssel sind getrennt und laufen nach fünf Minuten ab. Der Abrufschlüssel bleibt im Desktop-Prozess. Ein erfolgreiches Ergebnis kann einmal abgeholt werden und enthält keine Entra-Tokens. Der Dienst verteilt weder Windows-Rechte noch App-only-Tokens. Die Schnittstelle bindet das Ergebnis an einen Anmeldeversuch. Prozesse unter demselben Windows-Konto kann Windows dadurch nicht anhand des Namens der EXE unterscheiden.

## Schnittstelle für eine eigene Implementierung

Wenn ihr eine eigene Anmeldeanwendung entwickelt, kann sie dieselbe lokale Schnittstelle implementieren. Die Testumgebung vertraut der Benutzeridentität, die sie über die gepinnte HTTPS-Verbindung erhält. Eure Anwendung muss deshalb die Entra-ID-Tokens für die konfigurierte App und den Mandanten vollständig prüfen und die Antwort an den begonnenen Versuch binden.

- Basisadresse `https://localhost:5001/_testumgebung/entra/v1`. Die POST-Anfragen enthalten den Header `X-Testumgebung-Entra: 1`.
- `POST /start` liefert JSON mit `browserKey`, `resultKey`, `tenantId`, `clientId` und `callback`. Die Schlüssel sind getrennte zufällige 32-Byte-Werte als 64 Hexzeichen. Die Desktop-App prüft App, Mandant und Rückrufadresse.
- `GET /browser/{browserKey}` startet die persönliche Browseranmeldung. Der Abrufschlüssel wird dem Browser nicht übergeben.
- `POST /result` verwendet `Authorization: Bearer <resultKey>`. JSON enthält `status` mit `pending`, `failed` oder `ok`. Bei `ok` enthält es `upn`, `name`, `tenantId`, `objectId` und optional `roles`. Ein abschließendes Ergebnis wird einmal ausgegeben. Versuche verfallen nach fünf Minuten.
- `POST /cancel` mit demselben Bearer-Schlüssel verwirft den Versuch und antwortet mit HTTP 204. Die Desktop-App akzeptiert keine HTTP-Weiterleitungen vom lokalen API-Endpunkt.

Quellen: [OpenID Connect in ASP.NET Core](https://learn.microsoft.com/aspnet/core/security/authentication/configure-oidc-web-authentication), [Entra-Zertifikatssignatur](https://learn.microsoft.com/en-us/entra/identity-platform/certificate-credentials), [Windows-Zertifikatsspeicher](https://learn.microsoft.com/en-us/windows-server/identity/ad-cs/inspect-certificates-manage-certificate-stores), [DPAPI-Schutzbereiche](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.dataprotectionscope).
