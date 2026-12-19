#requires -Version 7.0
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Layout,
    [Parameter(Mandatory)][string]$Output,
    [string]$CertificatePath,
    [string]$CertificatePassword = $env:TESTUMGEBUNG_SIGN_PASSWORD,
    [string]$SdkBin
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $CertificatePath) {
    $CertificatePath = Join-Path $root 'artifacts/signing/Testumgebung-Development.pfx'
    $CertificatePassword = ''
}
if (-not $SdkBin) {
    $SdkBin = Get-ChildItem (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin') -Directory |
        Where-Object { $_.Name -match '^10\.' } |
        Sort-Object { [version]$_.Name } -Descending | ForEach-Object { Join-Path $_.FullName 'x64' } |
        Where-Object { (Test-Path (Join-Path $_ 'makeappx.exe')) -and (Test-Path (Join-Path $_ 'signtool.exe')) } | Select-Object -First 1
}
if (-not $SdkBin) { throw 'Windows SDK mit MakeAppx und SignTool fehlt.' }
$makeappx = Join-Path $SdkBin 'makeappx.exe'
$signtool = Join-Path $SdkBin 'signtool.exe'
$certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new(
    (Resolve-Path -LiteralPath $CertificatePath).Path, $CertificatePassword,
    [Security.Cryptography.X509Certificates.X509KeyStorageFlags]::EphemeralKeySet)
try {
    if (-not $certificate.HasPrivateKey -or $certificate.NotAfter -le [DateTime]::Now) { throw 'Ungültiges Signierzertifikat.' }
    $mainSigner = [Security.Cryptography.X509Certificates.X509Certificate2]::new((Join-Path $Output 'Testumgebung-Signer.cer'))
    try {
        if ($certificate.Thumbprint -ne $mainSigner.Thumbprint) { throw 'Broker und Hauptapp müssen dasselbe Signierzertifikat verwenden.' }
    } finally { $mainSigner.Dispose() }

    $assets = Join-Path $Layout 'Assets'
    New-Item -ItemType Directory -Force $assets | Out-Null
    Copy-Item (Join-Path $root 'src/Testumgebung.Desktop/Assets/Msix/*.png') $assets
    $manifest = Get-Content (Join-Path $root 'installer/msix/EntraBrokerManifest.xml') -Raw
    $manifest.Replace('__VERSION__', $Version).Replace('__PUBLISHER__', [Security.SecurityElement]::Escape($certificate.Subject)) |
        Set-Content (Join-Path $Layout 'AppxManifest.xml') -Encoding utf8
    $packages = Join-Path $Output 'entra-broker-packages'
    New-Item -ItemType Directory -Force $packages | Out-Null
    $package = Join-Path $packages "Testumgebung-EntraBroker_$($Version)_x64.msix"
    $bundle = Join-Path $Output "Testumgebung-EntraBroker_$($Version)_x64.msixbundle"
    if (Test-Path -LiteralPath $bundle) { throw "Broker-Bundle existiert bereits: $bundle" }
    & $makeappx pack /o /d $Layout /p $package
    if ($LASTEXITCODE) { throw 'Broker-MSIX-Paketierung fehlgeschlagen.' }
    & $makeappx bundle /o /d $packages /p $bundle /bv $Version
    if ($LASTEXITCODE) { throw 'Broker-MSIXBundle-Erstellung fehlgeschlagen.' }
    $signArgs = @('sign','/fd','SHA256','/f',(Resolve-Path -LiteralPath $CertificatePath).Path)
    if ($CertificatePassword) { $signArgs += @('/p',$CertificatePassword) }
    & $signtool @signArgs $bundle
    if ($LASTEXITCODE) { throw 'Broker-MSIXBundle-Signierung fehlgeschlagen.' }

    # Same cryptographic signature check as the main bundle; trust is checked on the target PC.
    Add-Type -AssemblyName System.Security.Cryptography.Pkcs
    $archive = [IO.Compression.ZipFile]::OpenRead($bundle)
    try {
        $signature = $archive.GetEntry('AppxSignature.p7x')
        if (-not $signature) { throw 'Broker-Bundle enthält keine Signatur.' }
        $buffer = [IO.MemoryStream]::new()
        try {
            $stream = $signature.Open()
            try { $stream.CopyTo($buffer) } finally { $stream.Dispose() }
            $bytes = $buffer.ToArray()
        } finally { $buffer.Dispose() }
        $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
        $cms.Decode([byte[]]$bytes[4..($bytes.Length - 1)])
        $cms.CheckSignature($true)
        if ($cms.SignerInfos[0].Certificate.Thumbprint -ne $certificate.Thumbprint) { throw 'Broker-Bundle hat einen unerwarteten Signierer.' }
    } finally { $archive.Dispose() }
    Write-Host "Fertig: $bundle"
} finally { $certificate.Dispose() }
