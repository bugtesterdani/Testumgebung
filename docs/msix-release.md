# MSIX-Bundle erstellen und installieren

## Release erstellen

Im Projektordner `Release-MSIX.cmd` doppelklicken und eine neue vierteilige Version eingeben, z. B. `1.0.1.0`. Alternativ:

```powershell
pwsh -NoProfile -File build/msix.ps1 -Version 1.0.1.0
```

Das Skript führt die Tests im Release-Modus aus, veröffentlicht die Anwendung und beide .NET-Worker als self-contained win-x64, erstellt das MSIX und bündelt und signiert es. Bereits vorhandene Bundle-Versionen werden nicht überschrieben. Der Rechner zum Bauen benötigt .NET SDK 10, PowerShell 7, Windows SDK mit MakeAppx und SignTool sowie die vorhandene portable Toolchain (`build/acquire-toolchain.ps1`). NuGet-Zugriff ist erforderlich, sofern die benötigten Pakete und Runtime-Packs noch nicht lokal vorliegen. `-SkipTests` ist nur für bewusst ausgelassene Tests gedacht.

Ergebnis: `artifacts/msix/<Version>/Testumgebung_<Version>_x64.msixbundle`, öffentliches Signierzertifikat, SHA-256-Prüfsummen und diese Anleitung. Es ist ein Bundle mit einem x64-Paket, kein ARM64- oder x86-Build. Mindestbetriebssystem: Windows 10 Version 2004. Die .NET-Laufzeit, der C#-Worker, C++-Worker, Compiler und GDB sind enthalten. Python 3.15.3 einschließlich Standardbibliothek wird ebenfalls portabel gebündelt und automatisch verwendet. Siehe `docs/portable-python.md` für zusätzliche Pakete.

Die Software-Freigabe ist unabhängig von den Testprogramm-Freigaben im Reiter „Releases“. Dort werden Prüfprojekte versioniert; `Release-MSIX.cmd` baut die installierbare Software.

## Installation des lokalen Test-Releases

Das automatisch erzeugte Zertifikat ist selbstsigniert. Windows muss ihm auf dem Zielrechner vertrauen, bevor das Bundle installiert werden kann. Der Build verändert keinen Zertifikatspeicher und installiert die Anwendung nicht automatisch.

1. `Testumgebung-Signer.cer` öffnen und das Zertifikat prüfen.
2. Für die lokale Installation als Administrator in **Lokaler Computer → Vertrauenswürdige Personen** importieren (oder durch die IT verteilen lassen).
3. Die `.msixbundle`-Datei öffnen und installieren.

Im Startmenü erscheinen „Testumgebung“ für den normalen Betrieb sowie „Testumgebung – Beispiele A bis D“ für den lokalen Entwicklungs-/Simulationsmodus. Für den normalen Betrieb gelten weiterhin die Zugangskonfiguration und Prüfplatzkonfiguration. A123/B123/C123/D123 wählen im Beispielstart das jeweilige Programm.

Für Updates die Version erhöhen und denselben Paketnamen sowie denselben Publisher beibehalten. Das lokale Zertifikat liegt unter `artifacts/signing/Testumgebung-Development.pfx` und wird wiederverwendet. Diese unverschlüsselte private Testdatei ist durch `.gitignore` ausgeschlossen: nicht verteilen oder einchecken, sicher aufbewahren. An andere Rechner nur Bundle und **öffentliches** `.cer` weitergeben. Beim Löschen von `artifacts` geht auch der lokale Signierschlüssel verloren; für weitere Updates muss ein neues Zertifikat gegebenenfalls erneut vertraut werden.

## Firmensignierung

```powershell
$env:TESTUMGEBUNG_SIGN_PASSWORD = 'Passwort aus sicherer Quelle'
pwsh -File build/msix.ps1 -Version 1.0.2.0 `
  -CertificatePath 'C:\Signierung\Firma.pfx' `
  -TimestampUrl 'https://Zeitstempeldienst-der-Firma'
```

Der Publisher wird aus dem Zertifikat übernommen. Der Wechsel vom Test-Publisher zum Firmen-Publisher erzeugt eine andere Paketidentität; eine bestehende Testinstallation wird dadurch nicht einfach aktualisiert. Für eine dauerhafte Verteilung das Firmenzertifikat und dessen Vertrauenskette verwenden.

Referenzen: [Microsoft: MSIX-Signierung](https://learn.microsoft.com/en-us/windows/msix/package/signing-package-overview), [Paketmanifest für Desktopanwendungen](https://learn.microsoft.com/en-us/windows/msix/desktop/desktop-to-uwp-manual-conversion).

# Lizenzunterlagen bei Weitergabe

Der Build erzeugt neben dem Bundle ein gleichversioniertes `Licenses-and-Sources.zip`
und `PUBLICATION.md`. Beide gehören mit den Lizenztexten, Prüfnachweisen und
Prüfsummen zum Download. In der Anwendung öffnet **Lizenzen & Quellen** jederzeit
die Hinweise und den Ordner mit Originaltexten und passenden Toolchain-Quellen.
Details: [Öffentliche Veröffentlichung](oeffentliche-veroeffentlichung.md).


## Entra-Broker-Paket

Die Release-Pipeline erzeugt zusätzlich `Testumgebung-EntraBroker_<Version>_x64.msixbundle` mit eigener Paketidentität und demselben Codesignaturzertifikat wie die Hauptanwendung sowie das Broker-ZIP für den Dienstbetrieb. Beide stehen in der gemeinsamen Prüfsummenliste. Lokal nach dem Hauptbundle: `pwsh -File build/publish-entra-broker.ps1 -Version <Version> -CreateMsix` (wenn das Hauptbundle mit einem eigenen Zertifikat statt dem lokalen Entwicklungszertifikat signiert wurde, zusätzlich denselben `-CertificatePath` und `TESTUMGEBUNG_SIGN_PASSWORD` verwenden). Ab Version 1.5.2 lässt sich das installierte Broker-MSIXBundle über den Ausführungsalias `Testumgebung.EntraBroker.exe --setup`, `--standalone` oder `--help` aufrufen. Einzelheiten zur Administration und den Betriebsarten: [Entra-Anmeldedienst](entra-dienst.md).

## KI-Paket

Zusätzlich zum KI-ZIP enthält das Release elf Markdown-Dateien für KI-Dienste, die keine ZIP-Anhänge verarbeiten: `KI-00_Start` und die Themenmodule `KI-01` bis `KI-10`. Alle tragen die vierteilige Buildversion und sind in `SHA256SUMS.txt` erfasst. Siehe [KI-Anleitung](ki-testprogramme.md).

## HTML-Werkeransicht über RDP (ab 1.5.3)

HTML-Werkeransichten können in einer RDP-Sitzung genutzt werden, wenn für die Windows-Installation und den jeweiligen Prüfplatz eine gültige Offline-Lizenz vorliegt und die Direct3D-Beschleunigung verfügbar ist. Lokale Läufe und Läufe ohne HTML benötigen keine Zusatzlizenz. Die Tastatur- und Scanner-Eingabe erfolgt direkt in der HTML-Ansicht; beim Wechsel zu einem anderen Bedienelement wird der verzögerte Maus-Fokusversuch abgebrochen.

Der separate Lizenzsignierer bleibt als eigenständiges C#-Projekt im Quellcode verfügbar (`dotnet build Testumgebung.LicenseSigner.slnx -c Release`). Er gehört bewusst nicht zum Prüfplatz-MSIX. Der private Signierschlüssel bleibt nicht exportierbar im Windows-CNG-Schlüsselspeicher des Ausstellerkontos; nur das öffentliche Prüfzertifikat wird eingebettet. Die Offline-Lizenzsignatur ist unabhängig von der MSIX-Codesignatur. Einrichtung und Abnahme: [RDP-HTML-Freischaltung](rdp-operator-lizenz.md).
