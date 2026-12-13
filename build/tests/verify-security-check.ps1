#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$report = Join-Path ([IO.Path]::GetTempPath()) ('tu-audit-test-' + [guid]::NewGuid().ToString('N') + '.json')
$entraReport = Join-Path ([IO.Path]::GetDirectoryName($report)) ([IO.Path]::GetFileNameWithoutExtension($report) + '-entra.json')
$failOnlyEntra = $false
function dotnet {
    if ($failOnlyEntra -and $args[1] -eq 'Testumgebung.sln') {
        $global:LASTEXITCODE = 0
        '{"projects":[{"path":"main.csproj"}]}'
        return
    }
    $global:LASTEXITCODE = 1
    '{"logs":[{"level":"error","message":"Fixture: audit feed unavailable"}]}'
}
try {
    $failure = $null
    try { & (Join-Path $root 'build/check-security.ps1') -Report $report }
    catch { $failure = $_.Exception.Message }
    if ($failure -notlike '*Exitcode 1*') { throw 'Ein fehlgeschlagener NuGet-Aufruf muss den Check verweigern und seinen Exitcode nennen.' }
    if (-not (Test-Path -LiteralPath $report)) { throw 'Der Fehlerbericht muss auch bei fehlgeschlagenem Audit gespeichert werden.' }
    $saved = Get-Content -Raw -LiteralPath $report | ConvertFrom-Json
    if ($saved.logs[0].message -ne 'Fixture: audit feed unavailable') { throw 'Die ursprüngliche NuGet-Diagnose muss erhalten bleiben.' }
    $failOnlyEntra = $true
    $failure = $null
    try { & (Join-Path $root 'build/check-security.ps1') -Report $report }
    catch { $failure = $_.Exception.Message }
    if ($failure -notlike '*Exitcode 1*' -or $failure -notlike '*-entra.json*') { throw 'Auch ein fehlgeschlagener Entra-Audit muss den Check verweigern.' }
    $main = Get-Content -Raw -LiteralPath $report | ConvertFrom-Json
    $entra = Get-Content -Raw -LiteralPath $entraReport | ConvertFrom-Json
    if ($main.projects[0].path -ne 'main.csproj' -or $entra.logs[0].message -ne 'Fixture: audit feed unavailable') { throw 'Die beiden Audit-Berichte müssen separat erhalten bleiben.' }
    Write-Host 'Sicherheitscheck verweigert unvollständige Audits und erhält den Fehlerbericht.'
} finally {
    if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report }
    if (Test-Path -LiteralPath $entraReport) { Remove-Item -LiteralPath $entraReport }
}