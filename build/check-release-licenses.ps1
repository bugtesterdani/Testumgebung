#requires -Version 7.0

param([Parameter(Mandatory)][string]$Layout)

$ErrorActionPreference = 'Stop'

$base = (Resolve-Path -LiteralPath $Layout).Path

foreach ($file in @('docs/oeffentliche-veroeffentlichung.md','LICENSE','LICENSE-STATUS.md','THIRD-PARTY-NOTICES.md','THIRD-PARTY-TERMS.md','licenses/third-party/python/LICENSE.txt','toolchains/w64devkit/source/source.tar','toolchains/w64devkit/Dockerfile')) {

    if (-not (Test-Path -LiteralPath (Join-Path $base $file))) { throw "Lizenz-Nachweis fehlt: $file" }

}

$forbidden = Get-ChildItem -LiteralPath $base -File -Recurse | Where-Object { $_.Name -match '^(Microsoft\.Data\.SqlClient\.SNI.*\.dll|Microsoft\.Identity\.Client\.(Broker|NativeInterop)\.dll|msalruntime\.dll|libtommath\.dll)$' }

if ($forbidden) { throw "Nicht freigegebene native Datei im Release: $($forbidden.FullName -join ', ')" }

# Incremental builds must not ship an older embedded interpreter alongside the current one.
$pythonRoot = Join-Path $base 'workers/python/runtime'
$pythonMetadata = Get-Content -LiteralPath (Join-Path $pythonRoot 'runtime.json') -Raw | ConvertFrom-Json
if ($pythonMetadata.version -ne '3.15.3') { throw 'Nicht freigegebene Python-Laufzeit im Release.' }
$stalePython = Get-ChildItem -LiteralPath $pythonRoot -File | Where-Object { $_.Name -match '^python3\d+\.(dll|zip|_pth)$' -and $_.BaseName -ne 'python315' }
if ($stalePython) { throw "Veraltete Python-Dateien im Release: $($stalePython.Name -join ', ')" }

$inventory = Get-Content -LiteralPath (Join-Path $base 'docs/licensing/inventory.json') -Raw | ConvertFrom-Json -AsHashtable
$unattributed = @($inventory.binaries | Where-Object { -not $_.component -or -not $_.license })
if ($unattributed.Count) { throw "Binärdateien ohne Lizenzzuordnung im Release: $($unattributed.path -join ', ')" }
foreach ($manifest in Get-ChildItem -LiteralPath $base -Recurse -Filter '*.deps.json') {

    $deps = Get-Content -LiteralPath $manifest.FullName -Raw | ConvertFrom-Json -AsHashtable

    foreach ($key in $deps.libraries.Keys) {
        if ($deps.libraries[$key].type -in @('package','runtimepack')) {
            if (-not $inventory.packages.ContainsKey($key)) { throw "Abhängigkeit fehlt im Lizenzinventar: $key" }
            $package = $inventory.packages[$key]
            if ($key -eq 'Microsoft.Web.WebView2/1.0.4402.50') {
                $loader = Join-Path $manifest.DirectoryName 'WebView2Loader.dll'
                if (-not (Test-Path -LiteralPath $loader) -or (Get-FileHash -LiteralPath $loader -Algorithm SHA256).Hash.ToLowerInvariant() -ne 'aab9cedc175f7c4173a864e4d8b5708ccde7a2bd5fd07ea7365e85944e6aaff3') {
                    throw "WebView2Loader.dll fehlt oder entspricht nicht dem geprüften x64-SDK: $loader"
                }
            }
            $reviewedWindowsRuntime = $key -in @('runtimepack.Microsoft.NETCore.App.Runtime.win-x64/10.0.16','runtimepack.Microsoft.WindowsDesktop.App.Runtime.win-x64/10.0.16') -and $package.license_effective -eq 'MIT plus Microsoft .NET Library / Windows SDK terms; see per-file attribution'
            $reviewedWindowsProjection = $key -eq 'runtimepack.Microsoft.Windows.SDK.NET.Ref/10.0.19041.57' -and $package.license_effective -eq 'Microsoft Windows SDK License plus MIT for C#/WinRT; see per-file attribution'
            if ($reviewedWindowsProjection) {
                $projectionHashes = @{
                    'Microsoft.Windows.SDK.NET.dll' = '0ec371d93798852e36461c8adddbeadce0f963a04752f0b64e54fe19c1c834a7'
                    'WinRT.Runtime.dll' = 'bcf3a14e8712a90837fc5c0d8c8a24696af2bd7f74e9767597ec81ededfb23db'
                }
                foreach ($name in $projectionHashes.Keys) {
                    $binary = Join-Path $manifest.DirectoryName $name
                    if (-not (Test-Path -LiteralPath $binary) -or (Get-FileHash -LiteralPath $binary -Algorithm SHA256).Hash.ToLowerInvariant() -ne $projectionHashes[$name]) {
                        throw "Windows-SDK-Projektionsdatei fehlt oder ist nicht geprüft: $binary"
                    }
                }
            }
            if (-not $reviewedWindowsRuntime -and -not $reviewedWindowsProjection -and $package.license_effective -notin @('MIT','Apache-2.0','PostgreSQL','BSD-3-Clause')) { throw "Nicht freigegebene NuGet-Lizenz: $key / $($package.license_effective)" }
            foreach ($record in $package.metadata.license_files) {
                $notice = Join-Path $base $record.path
                if (-not (Test-Path -LiteralPath $notice) -or (Get-FileHash -LiteralPath $notice -Algorithm SHA256).Hash.ToLowerInvariant() -ne $record.sha256) { throw "Lizenztext fehlt oder wurde verändert: $($record.path)" }
            }
        }

        if ($key -like 'OPCFoundation.NetStandard.Opc.Ua.*/*' -and $key -notlike '*/2.0.3') { throw "Nicht geprüfter OPC-Stand: $key" }

        if ($key -match '^SQLitePCLRaw\.lib\.e_sqlite3/2\.1\.(10|11)$') { throw "Veraltete SQLite-Binärversion: $key" }

    }

}

$toolchainMetadata = Get-Content -LiteralPath (Join-Path $base 'toolchains/w64devkit/toolchain.json') -Raw | ConvertFrom-Json
if ($toolchainMetadata.version -ne '2.12.0' -or $toolchainMetadata.binarySha256 -ne '1d4842404cc394b15e49978707e8995c8ba29da366bcd2c34561381ddd556d5e') { throw 'Nicht freigegebene C++-Toolchain im Release.' }
$source = Join-Path $base 'toolchains/w64devkit/source/source.tar'

if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant() -ne '7d9f8ec6afaac7f62b779f1734d28c31e94e76ddff28081e8e48f5a3457b9ed1') { throw 'Toolchain-Quellen passen nicht zum geprüften Kit.' }



$licenseFolder = Join-Path $base 'licenses/third-party/microsoft'
$pinned = @{
    'dotnet-library.html' = '0f69be2c8ac44c3980047664c3347ff22cba5842dc9d8b0a88a4f0914645a780'
    'dotnet-library.txt' = '412203c598ba1df3b0a82bb49dacc0f7c989a5011b7ced146cbf03467f9a9222'
    'windows-sdk.html' = '2dc27de28d82f4d0d2f471899c818a5e9787de21061774390204170d4207d77d'
    'windows-sdk.txt' = '574a1547d1a3954a24a25abbc5a585fc8fc214b905a67bd4dd214c2e328c5152'
    'dotnet-windows-mapping.md' = '3bdf7142d570f11780d1a5fcb6cbe47f5cf4a15bc634acf8db93fe3be8837119'
}
foreach ($name in $pinned.Keys) {
    $file = Join-Path $licenseFolder $name
    if (-not (Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -ne $pinned[$name]) { throw "Microsoft-Originalnachweis fehlt oder wurde verändert: $name" }
}
foreach ($binary in $inventory.binaries) {
    $name = [IO.Path]::GetFileName($binary.path)
    if ($name -in @('coreclr.dll','PresentationNative_cor3.dll','wpfgfx_cor3.dll','vcruntime140_cor3.dll') -and $binary.license -ne 'Microsoft .NET Library License') { throw "Microsoft-Dateilizenz falsch: $($binary.path)" }
    if ($name -eq 'D3DCompiler_47_cor3.dll' -and $binary.license -ne 'Microsoft Windows SDK License') { throw "SDK-Dateilizenz falsch: $($binary.path)" }
}

Write-Host 'Technische Release-Lizenzprüfung bestanden: Hinweise, Microsoft-Dateizuordnung, Originalverträge und Quellen. Keine rechtliche Vertriebsfreigabe.'
