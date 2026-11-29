<#
Removes an OpenPreview installed by install.ps1 (Settings > Apps runs this copy in the installation folder).
  -RemoveData   also delete the settings and the copies kept for Revert (%LOCALAPPDATA%\OpenPreview)
  -Quiet        don't wait for Enter after an error
The codec extensions and PowerToys stay: they belong to Windows and other programs use them.
#>
param([switch]$RemoveData, [switch]$Quiet)
$ErrorActionPreference = 'Stop'
try {
    . (Join-Path $PSScriptRoot 'common.ps1')
    $installDir = $PSScriptRoot
    # Only the registered folder is ever emptied.
    if ((Get-UserValue $UninstallKey 'InstallLocation') -ne $installDir) {
        throw 'Run the uninstall.ps1 that is in the installation folder.'
    }
    Assert-AppClosed $installDir
    Stop-Helper (Join-Path $installDir 'Peek\OpenPreview.Peek.exe')

    $run = Get-UserValue $RunKey $RunValue
    if ($run -and $run.StartsWith("`"$installDir\", [StringComparison]::OrdinalIgnoreCase)) { Remove-UserValue $RunKey $RunValue }
    foreach ($name in $Shortcuts) { Remove-Item -LiteralPath (Get-ShortcutPath $name) -ErrorAction SilentlyContinue }
    foreach ($extension in $Extensions) {
        Remove-UserValue "Software\Classes\.$extension\OpenWithProgids" (Get-ProgId $extension)
        Remove-EmptyUserKey "Software\Classes\.$extension\OpenWithProgids"
        Remove-EmptyUserKey "Software\Classes\.$extension"
    }
    foreach ($progId in $ProgIds) { Remove-UserKey "Software\Classes\$progId" }
    Remove-UserKey $ApplicationKey
    Remove-UserKey $CapabilitiesKey
    Remove-EmptyUserKey 'Software\OpenPreview'
    Remove-UserValue 'Software\RegisteredApplications' 'OpenPreview'
    Update-ShellAssociations

    # A folder can't be deleted while it is the current one, of PowerShell or of the process.
    Set-Location -LiteralPath $env:TEMP
    [Environment]::CurrentDirectory = $env:TEMP
    # The programs first, these scripts and the Settings > Apps entry last: a removal that fails can be run again.
    Get-ChildItem -LiteralPath $installDir -Force | Where-Object { $_.Name -notin 'common.ps1', 'uninstall.ps1' } |
        Remove-Item -Recurse -Force
    Remove-Item -LiteralPath (Join-Path $installDir 'common.ps1'), (Join-Path $installDir 'uninstall.ps1') -Force
    Remove-UserKey $UninstallKey
    # Another program may have the folder open (a terminal started in it, say); the empty folder then stays.
    try { Remove-Item -LiteralPath $installDir -Force } catch { Write-Warning "The empty folder $installDir is in use and was left." }
    if ($RemoveData) { Remove-Item -LiteralPath (Join-Path $env:LOCALAPPDATA 'OpenPreview') -Recurse -Force -ErrorAction SilentlyContinue }
    Write-Host 'OpenPreview was removed.'
}
catch {
    Write-Host "Uninstall failed: $($_.Exception.Message)" -ForegroundColor Red
    if (-not $Quiet) { $null = Read-Host 'Press Enter to close' }
    exit 1
}
