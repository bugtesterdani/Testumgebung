#requires -Version 7.0
#requires -RunAsAdministrator
<#
.SYNOPSIS
Creates the machine-wide, ACL-protected store for station operator licenses.
.EXAMPLE
pwsh -File build/initialize-operator-licensing.ps1 -LicenseAdminAccount 'WORKSTATION\Supervisor'
#>
param(
    [Parameter(Mandatory)]
    [ValidateNotNullOrEmpty()]
    [string]$LicenseAdminAccount
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Dieser Befehl muss auf dem Windows-Prüfplatz ausgeführt werden.' }
$path = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'Testumgebung.OperatorLicensing'
if (Test-Path -LiteralPath $path) {
    throw "Der Lizenzordner existiert bereits: $path. Er wird nicht automatisch geändert. Eigentümer und Berechtigungen als Windows-Administrator prüfen."
}
$identity = [Security.Principal.NTAccount]::new($LicenseAdminAccount)
$id = $identity.Translate([Security.Principal.SecurityIdentifier])
if ($id.Value -in @('S-1-1-0','S-1-5-4','S-1-5-11','S-1-5-32-545','S-1-5-32-546')) {
    throw 'Bitte ein bestimmtes Windows-Konto oder eine eigene Administratorgruppe angeben.'
}
$admins = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
$system = [Security.Principal.SecurityIdentifier]::new('S-1-5-18')
$users = [Security.Principal.SecurityIdentifier]::new('S-1-5-11')
$acl = [Security.AccessControl.DirectorySecurity]::new()
$acl.SetAccessRuleProtection($true, $false)
$acl.SetOwner($admins)
$inherit = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
function Add-DirectoryRule([Security.Principal.SecurityIdentifier]$principal, [Security.AccessControl.FileSystemRights]$rights) {
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        $principal, $rights, $inherit, [Security.AccessControl.PropagationFlags]::None, [Security.AccessControl.AccessControlType]::Allow))
}
Add-DirectoryRule $admins FullControl
Add-DirectoryRule $system FullControl
Add-DirectoryRule $users ReadAndExecute
Add-DirectoryRule $id Modify
[IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($path), $acl)
Write-Host "Lizenzordner eingerichtet: $path"
Write-Host "Lizenzimport erlaubt für: $LicenseAdminAccount (zusätzlich sind App-Verwaltungsrechte nötig)."
