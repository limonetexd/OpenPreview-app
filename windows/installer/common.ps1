# Shared by install.ps1 and uninstall.ps1. Everything is per user (HKCU, %LOCALAPPDATA%): no administrator rights.
# Keep this file ASCII and Windows PowerShell 5.1 compatible.

# The types OpenPreview opens (the image list of ContentKinds, which WIC decodes, plus PDF).
$Extensions = -split 'jpg jpeg jpe jfif png gif tif tiff bmp dib heic heif hif avif webp ico jxl jxr wdp dds dng cr2 cr3 nef arw raf orf rw2 pef srw pdf'
$ProgIds = 'OpenPreview.Image', 'OpenPreview.Pdf'
$ApplicationKey = 'Software\Classes\Applications\OpenPreview.exe'
$CapabilitiesKey = 'Software\OpenPreview\Capabilities'
$UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenPreview'
$RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run'
$RunValue = 'OpenPreviewSpacebarPreview'                 # StartupRegistration.ValueName in the helper
$Shortcuts = 'OpenPreview', 'OpenPreview Spacebar Preview'

function Get-ProgId([string]$extension) { if ($extension -eq 'pdf') { 'OpenPreview.Pdf' } else { 'OpenPreview.Image' } }
function Get-ShortcutPath([string]$name) { Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk" }

# The .NET registry API: New-Item -Force would wipe an existing key's values.
function Set-UserValue([string]$subKey, [string]$name, $value, [string]$kind = 'String') {
    $key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($subKey)
    try { $key.SetValue($name, $value, [Microsoft.Win32.RegistryValueKind]$kind) } finally { $key.Close() }
}
function Get-UserValue([string]$subKey, [string]$name) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subKey)
    if (-not $key) { return $null }
    try { return $key.GetValue($name) } finally { $key.Close() }
}
function Remove-UserValue([string]$subKey, [string]$name) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subKey, $true)
    if ($key) { try { $key.DeleteValue($name, $false) } finally { $key.Close() } }
}
function Remove-UserKey([string]$subKey) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKeyTree($subKey, $false) }
function Remove-EmptyUserKey([string]$subKey) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($subKey)
    if (-not $key) { return }
    $empty = $key.ValueCount -eq 0 -and $key.SubKeyCount -eq 0
    $key.Close()
    if ($empty) { [Microsoft.Win32.Registry]::CurrentUser.DeleteSubKey($subKey, $false) }
}

function Assert-AppClosed([string]$installDir) {
    $open = Get-Process -Name 'OpenPreview' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith("$installDir\", [StringComparison]::OrdinalIgnoreCase) }
    if ($open) { throw 'OpenPreview is open. Save your work, close it and run this again.' }
}

# Asks a running spacebar preview helper (from any folder) to quit, and waits for it. --quit only reaches a helper whose
# window exists, so it is repeated for one that has only just started.
function Stop-Helper([string]$helper) {
    foreach ($attempt in 1..10) {
        if (-not (Get-Process -Name 'OpenPreview.Peek' -ErrorAction SilentlyContinue)) { return }
        Start-Process -FilePath $helper -ArgumentList '--quit' -Wait
        foreach ($i in 1..5) {
            if (-not (Get-Process -Name 'OpenPreview.Peek' -ErrorAction SilentlyContinue)) { return }
            Start-Sleep -Milliseconds 200
        }
    }
    throw 'The spacebar preview helper did not close. Quit it from its tray icon and run this again.'
}

function Update-ShellAssociations {
    Add-Type -Namespace OpenPreviewSetup -Name Shell -MemberDefinition '[System.Runtime.InteropServices.DllImport("shell32.dll")] public static extern void SHChangeNotify(int eventId, uint flags, System.IntPtr item1, System.IntPtr item2);'
    [OpenPreviewSetup.Shell]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)    # SHCNE_ASSOCCHANGED
    & "$env:SystemRoot\System32\ie4uinit.exe" -show    # reloads cached icons: an upgrade may bring a new one
}
