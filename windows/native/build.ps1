<#
.SYNOPSIS
Builds openpreview_mupdf.dll: the official MuPDF static libraries plus the OpenPreview C shim (shim\opdf.c).

.DESCRIPTION
Needs Visual Studio 2022 or its Build Tools with "Desktop development with C++" (add the ARM64 compiler component
for ARM64). Downloads the official MuPDF source into native\build\ and checks its SHA-256.
Output: native\build\out\<x64|arm64>\openpreview_mupdf.dll. MuPDF is AGPL-3.0 (see WINDOWS_PORT.md).

.EXAMPLE
.\native\build.ps1 -Arch x64, ARM64
#>
param(
    [string[]] $Arch = @('x64'),
    [switch] $ShimOnly
)
$ErrorActionPreference = 'Stop'

# "powershell -File build.ps1 -Arch x64,ARM64" passes one string, so split it here.
$Arch = foreach ($a in ($Arch -split ',')) {
    switch ($a.Trim()) {
        'x64' { 'x64' }
        'arm64' { 'ARM64' }
        default { throw "Unknown architecture '$a' (use x64 or ARM64)." }
    }
}

$version = '1.28.6'
$sha256 = 'dc85000640a45d90ca9b77b061f6ca67cce0c4d4fbecf8819647baf573eef101'
$url = "https://github.com/ArtifexSoftware/mupdf-downloads/releases/download/$version/mupdf-$version-source.tar.gz"

$native = $PSScriptRoot
$build = Join-Path $native 'build'
$archive = Join-Path $build "download\mupdf-$version-source.tar.gz"
$source = Join-Path $build "mupdf-$version-source"
$win32 = Join-Path $source 'platform\win32'

if (-not (Test-Path $source)) {
    if (-not (Test-Path $archive)) {
        New-Item -ItemType Directory -Force (Split-Path $archive) | Out-Null
        Write-Host "Downloading $url"
        Invoke-WebRequest $url -OutFile $archive -UseBasicParsing
    }
    $actual = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $sha256) { throw "SHA-256 mismatch for ${archive}: $actual" }
    & "$env:SystemRoot\System32\tar.exe" -xzf $archive -C $build
    if ($LASTEXITCODE) { throw 'Extracting the MuPDF source failed.' }
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio with the C++ tools is required.' }
$msbuild = Join-Path $vs 'MSBuild\Current\Bin\MSBuild.exe'
$devcmd = Join-Path $vs 'Common7\Tools\VsDevCmd.bat'

# Appended after each project's own options, so these win: static C runtime (no VC++ redistributable needed),
# no OCR and no barcode support (the app only handles PDF here). /MP compiles files in parallel.
$env:_CL_ = '/MP /MT /UHAVE_TESSERACT /UHAVE_LEPTONICA /DFZ_ENABLE_BARCODE=0'

foreach ($platform in $Arch) {
    $name = $platform.ToLowerInvariant()
    if (-not $ShimOnly) {
        # Built through the solution (it maps the bin2coff font converter to Win32 for the build machine), one project
        # at a time and without project references, which would drag in Tesseract and the barcode libraries.
        foreach ($project in 'bin2coff', 'libthirdparty', 'libresources', 'libharfbuzz', 'libextract', 'libpkcs7', 'libmupdf') {
            Write-Host "MuPDF: $project ($platform)"
            & $msbuild (Join-Path $win32 'mupdf.sln') "/t:$project" /m /nologo /v:quiet /clp:ErrorsOnly `
                /p:Configuration=Release "/p:Platform=$platform" /p:PlatformToolset=v143 `
                /p:WindowsTargetPlatformVersion=10.0 /p:BuildProjectReferences=false `
                "/p:ForceImportAfterCppTargets=$(Join-Path $native 'mupdf.targets')"
            if ($LASTEXITCODE) { throw "Building $project ($platform) failed." }
        }
    }

    $out = Join-Path $build "out\$name"
    $obj = Join-Path $out 'obj'
    New-Item -ItemType Directory -Force $obj | Out-Null
    $libs = foreach ($lib in 'libmupdf', 'libthirdparty', 'libresources', 'libharfbuzz', 'libextract', 'libpkcs7') {
        "`"$(Join-Path $win32 "$platform\Release\$lib.lib")`""
    }
    $dll = Join-Path $out 'openpreview_mupdf.dll'
    $script = Join-Path $obj 'build-shim.cmd'
    @(
        '@echo off'
        "call `"$devcmd`" -arch=$name -host_arch=amd64 -no_logo"
        'if errorlevel 1 exit /b 1'
        "cl /nologo /LD /O2 /W3 /utf-8 /Zc:preprocessor /DNDEBUG /I `"$source\include`" /Fo`"$obj\\`" " +
            "/Fe`"$dll`" `"$native\shim\opdf.c`" /link /INCREMENTAL:NO /OPT:REF /OPT:ICF " +
            "/IMPLIB:`"$obj\openpreview_mupdf.lib`" $($libs -join ' ') advapi32.lib"
    ) | Set-Content -Path $script -Encoding Default
    Write-Host "Shim: openpreview_mupdf.dll ($platform)"
    & "$env:ComSpec" /c $script
    if ($LASTEXITCODE) { throw "Building the shim ($platform) failed." }
    Copy-Item (Join-Path $source 'COPYING') (Join-Path $out 'openpreview_mupdf.LICENSE.txt') -Force
    Write-Host "Built $dll ($([math]::Round((Get-Item $dll).Length / 1MB, 1)) MB)"
}
