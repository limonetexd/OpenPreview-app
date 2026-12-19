<#
Installs OpenPreview for the current user, from the folder build-installer.ps1 produced.
  -InstallDir <folder>   default %LOCALAPPDATA%\Programs\OpenPreview
  -NoStartup             don't start the spacebar preview with Windows
  -NoDependencies        don't install the codec extensions or PowerToys
  -NoDefaultsPage        don't open the Windows page for choosing default apps after a first install
Default apps are not changed (Windows leaves that to the user): OpenPreview is offered under "Open with" and in
Settings > Apps > Default apps.
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\OpenPreview'),
    [switch]$NoStartup,
    [switch]$NoDependencies,
    [switch]$NoDefaultsPage
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'common.ps1')

# A codec extension from the Store: left alone when any version is there, else installed from the deps folder.
function Install-Codec([string]$label, [string]$package, [string]$filter) {
    if (Get-AppxPackage -Name $package) { Write-Host "  ${label}: already installed"; return }
    $file = Get-ChildItem -Path (Join-Path $PSScriptRoot 'deps') -Filter $filter -ErrorAction SilentlyContinue |
        Sort-Object Name | Select-Object -Last 1
    if (-not $file) { Write-Warning "$label is not installed and the deps folder has no package for it; get it from the Microsoft Store."; return }
    $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike 'CN=Microsoft Corporation,*') {
        Write-Warning "$($file.Name) is not validly signed by Microsoft; not installed."
        return
    }
    try { Add-AppxPackage -Path $file.FullName; Write-Host "  ${label}: installed" }
    catch { Write-Warning "$label was not installed: $($_.Exception.Message)" }
}

function Test-PowerToys {
    $keys = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
    [bool](Get-ItemProperty -Path $keys -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -like 'PowerToys*' })
}

$source = Join-Path $PSScriptRoot 'app'
if (-not (Test-Path -LiteralPath (Join-Path $source 'OpenPreview.exe'))) {
    throw 'The app folder is missing. Build the installer with windows\installer\build-installer.ps1.'
}
$InstallDir = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\')
$upgrade = $null -ne (Get-UserValue $UninstallKey 'DisplayName')
# An upgrade keeps the user's "Start with Windows" choice.
$startup = -not $NoStartup -and (-not $upgrade -or $null -ne (Get-UserValue $RunKey $RunValue))
$helperWasRunning = [bool](Get-Process -Name 'OpenPreview.Peek' -ErrorAction SilentlyContinue)

$newVersion = (Get-Item -LiteralPath (Join-Path $source 'OpenPreview.exe')).VersionInfo.FileVersion    # e.g. 1.1.0.19
$oldVersion = Get-UserValue $UninstallKey 'DisplayVersion'
Write-Host "Installing OpenPreview $newVersion to $InstallDir"
if ($upgrade -and $oldVersion) { Write-Host "  replacing version $oldVersion" }
if (Test-Path -LiteralPath $InstallDir) {
    # Only an OpenPreview folder (or an empty one) is ever emptied.
    $ours = (Test-Path -LiteralPath (Join-Path $InstallDir 'OpenPreview.exe')) -or
        (Get-UserValue $UninstallKey 'InstallLocation') -eq $InstallDir
    if (-not $ours -and (Get-ChildItem -LiteralPath $InstallDir -Force)) {
        throw "$InstallDir is not empty and holds no OpenPreview. Choose another -InstallDir."
    }
    Assert-AppClosed $InstallDir
}
Stop-Helper (Join-Path $source 'Peek\OpenPreview.Peek.exe')
$null = New-Item -ItemType Directory -Force -Path $InstallDir
# The contents, not the folder: another program may have the folder itself open.
Get-ChildItem -LiteralPath $InstallDir -Force | Remove-Item -Recurse -Force
Get-ChildItem -LiteralPath $source -Force | Copy-Item -Destination $InstallDir -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'common.ps1'), (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination $InstallDir
$exe = Join-Path $InstallDir 'OpenPreview.exe'
$helper = Join-Path $InstallDir 'Peek\OpenPreview.Peek.exe'

# "Open with" and Settings > Default apps.
$open = "`"$exe`" `"%1`""
$typeNames = @{ 'OpenPreview.Image' = 'Image'; 'OpenPreview.Pdf' = 'PDF document' }
foreach ($progId in $ProgIds) {
    Set-UserValue "Software\Classes\$progId" '' $typeNames[$progId]
    Set-UserValue "Software\Classes\$progId\DefaultIcon" '' "`"$exe`",0"
    Set-UserValue "Software\Classes\$progId\shell\open\command" '' $open
    Set-UserValue "Software\Classes\$progId\Application" 'ApplicationName' 'OpenPreview'
}
Set-UserValue $ApplicationKey 'FriendlyAppName' 'OpenPreview'
Set-UserValue "$ApplicationKey\shell\open\command" '' $open
Set-UserValue $CapabilitiesKey 'ApplicationName' 'OpenPreview'
Set-UserValue $CapabilitiesKey 'ApplicationDescription' 'Views and edits images and PDF documents.'
Set-UserValue $CapabilitiesKey 'ApplicationIcon' "`"$exe`",0"
foreach ($extension in $Extensions) {
    $progId = Get-ProgId $extension
    Set-UserValue "Software\Classes\.$extension\OpenWithProgids" $progId ''
    Set-UserValue "$ApplicationKey\SupportedTypes" ".$extension" ''
    Set-UserValue "$CapabilitiesKey\FileAssociations" ".$extension" $progId
}
Set-UserValue 'Software\RegisteredApplications' 'OpenPreview' $CapabilitiesKey
Update-ShellAssociations

$shell = New-Object -ComObject WScript.Shell
$targets = @{ 'OpenPreview' = $exe; 'OpenPreview Spacebar Preview' = $helper }
foreach ($name in $Shortcuts) {
    $link = $shell.CreateShortcut((Get-ShortcutPath $name))
    $link.TargetPath = $targets[$name]
    $link.WorkingDirectory = Split-Path -Parent $targets[$name]
    $link.Save()
}

if ($startup) { Set-UserValue $RunKey $RunValue "`"$helper`" --background" }
elseif ($NoStartup) { Remove-UserValue $RunKey $RunValue }

# Settings > Apps.
$remove = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\uninstall.ps1`""
$size = (Get-ChildItem -LiteralPath $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum
Set-UserValue $UninstallKey 'DisplayName' 'OpenPreview'
Set-UserValue $UninstallKey 'DisplayVersion' $newVersion
Set-UserValue $UninstallKey 'Publisher' 'OpenPreview'
Set-UserValue $UninstallKey 'DisplayIcon' "`"$exe`",0"
Set-UserValue $UninstallKey 'InstallLocation' $InstallDir
Set-UserValue $UninstallKey 'UninstallString' $remove
Set-UserValue $UninstallKey 'QuietUninstallString' "$remove -Quiet"
Set-UserValue $UninstallKey 'EstimatedSize' ([int]($size / 1KB)) 'DWord'
Set-UserValue $UninstallKey 'NoModify' 1 'DWord'
Set-UserValue $UninstallKey 'NoRepair' 1 'DWord'

if (-not $NoDependencies) {
    Write-Host 'Checking what Windows needs for HEIC photos and PDF previews in File Explorer'
    Install-Codec 'HEIF Image Extension' 'Microsoft.HEIFImageExtension' 'Microsoft.HEIFImageExtension_*'
    Install-Codec 'HEVC Video Extension' 'Microsoft.HEVCVideoExtension*' 'Microsoft.HEVCVideoExtension*_*'
    if (Test-PowerToys) { Write-Host '  PowerToys: already installed' }
    elseif (Get-Command winget -ErrorAction SilentlyContinue) {
        Write-Host '  PowerToys: installing with winget (it may ask you to accept its terms)'
        winget install --exact --id Microsoft.PowerToys --source winget
        if ($LASTEXITCODE -ne 0) { Write-Warning "winget did not install PowerToys (exit code $LASTEXITCODE)." }
        else { Write-Host '  In PowerToys > File Explorer add-ons, turn on PDF preview and PDF thumbnails. Keep Peek off if it uses Space.' }
    }
    else { Write-Warning 'winget is not available. Get PowerToys from https://github.com/microsoft/PowerToys/releases' }
}

if ($startup -or $helperWasRunning) { Start-Process -FilePath $helper -ArgumentList '--background' }

Write-Host ''
Write-Host "Done: OpenPreview $newVersion is installed (Help > About OpenPreview shows it)."
Write-Host 'Press Space on a file in File Explorer to preview it; "Open with" offers OpenPreview for images and PDFs.'
Write-Host 'To open files with it by default: Settings > Apps > Default apps > OpenPreview, and choose it for each type.'
Write-Host 'To remove it: Settings > Apps > Installed apps > OpenPreview.'
if (-not $upgrade -and -not $NoDefaultsPage) { Start-Process 'ms-settings:defaultapps?registeredAppUser=OpenPreview' }
