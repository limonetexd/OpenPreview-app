<#
Builds the installer folder dist\OpenPreview-Setup: Setup.cmd, the scripts and both programs published self-contained
(the target PC needs neither .NET nor the Windows App SDK). Double-click Setup.cmd there to install.
  -Arch x64 | ARM64
  -Deps <folder>   copy the HEIF/HEVC codec extension packages found there into the installer, for PCs that lack them.
                   They are Microsoft's: don't pass on an installer that contains them.
Needs the MuPDF library (windows\native\build.ps1).
#>
param([ValidateSet('x64', 'ARM64')][string]$Arch = 'x64', [string]$Deps)
$ErrorActionPreference = 'Stop'
$windows = Split-Path -Parent $PSScriptRoot
$out = Join-Path (Split-Path -Parent $windows) 'dist\OpenPreview-Setup'
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }

# The helper gets its own folder below the app: both programs have files of the same name (App.xbf).
$rid = 'win-' + $Arch.ToLowerInvariant()
foreach ($build in @(@{ Name = 'OpenPreview.App'; Folder = 'app' }, @{ Name = 'OpenPreview.Peek'; Folder = 'app\Peek' })) {
    $project = Join-Path $windows "src\$($build.Name)\$($build.Name).csproj"
    dotnet publish $project -c Release -r $rid --self-contained true "-p:Platform=$Arch" -o (Join-Path $out $build.Folder) --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Publishing $($build.Name) failed." }
}
foreach ($script in 'Setup.cmd', 'install.ps1', 'uninstall.ps1', 'common.ps1') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $script) -Destination $out
}
if ($Deps) {
    $packages = Get-ChildItem -Path $Deps -File |
        Where-Object { $_.Name -match '^Microsoft\.(HEIFImageExtension|HEVCVideoExtensions?)_.*\.(appx|appxbundle|msix|msixbundle)$' }
    if (-not $packages) { throw "No HEIF or HEVC extension packages in $Deps." }
    $null = New-Item -ItemType Directory -Force -Path (Join-Path $out 'deps')
    $packages | Copy-Item -Destination (Join-Path $out 'deps')
    $packages | ForEach-Object { Write-Host "included $($_.Name)" }
}
$size = (Get-ChildItem -LiteralPath $out -Recurse -File | Measure-Object Length -Sum).Sum / 1MB
$info = (Get-Item -LiteralPath (Join-Path $out 'app\OpenPreview.exe')).VersionInfo
Write-Host ('Installer ready: {0} ({1:N0} MB), OpenPreview {2} ({3})' -f $out, $size, $info.FileVersion, $info.ProductVersion)
