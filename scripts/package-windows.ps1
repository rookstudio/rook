# Build the per-user Windows package and (optionally) the Inno Setup installer.
#
#   powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\package-windows.ps1 -CompileInstaller
#
# Layout produced under artifacts\rook-win-x64:
#   rook-launcher.exe
#   bin\rl.exe, bin\rl-complete.exe, bin\rookd.exe, bin\e_sqlite3.dll, bin\libSkiaSharp.dll, bin\modules\
#   app\rook_desktop.exe, app\data\...
#   VERSION, LICENSE, LICENSES\
#
# Signing is explicit. Pass -SigningCertificateThumbprint (or set
# ROOK_WINDOWS_CERT_THUMBPRINT) to Authenticode-sign every PE and the installer. A release build
# should also pass -RequireSignature so an unsigned package cannot be published accidentally.
param(
    [string]$Configuration = 'Release',
    [string]$Version = '',
    [string]$Output = '',
    [string]$Flutter = 'flutter',
    [switch]$SkipDesktop,
    [switch]$CompileInstaller,
    [switch]$RequireInstaller,
    [string]$SigningCertificateThumbprint = $env:ROOK_WINDOWS_CERT_THUMBPRINT,
    [switch]$RequireSignature
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
$artifacts = Join-Path $root 'artifacts'
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

function Invoke-Checked {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [Parameter(Mandatory = $true)][string[]]$Arguments,
        [Parameter(Mandatory = $false)][string]$WorkingDirectory = $root
    )
    Push-Location $WorkingDirectory
    try {
        & $FilePath @Arguments
        if ($LASTEXITCODE -ne 0) {
            throw "$FilePath exited with $LASTEXITCODE"
        }
    }
    finally {
        Pop-Location
    }
}

function Find-Iscc {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    $command = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    return $null
}

if (-not $Version) {
    [xml]$props = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props')
    $Version = [string]$props.Project.PropertyGroup.Version
}
if (-not $Version) { throw 'Directory.Build.props has no Version' }
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+([-+.][0-9A-Za-z.-]+)?$') {
    throw "version must be X.Y.Z, X.Y.Z-prerelease or X.Y.Z+build, got: $Version"
}

$stage = if ($Output) {
    if ([IO.Path]::IsPathRooted($Output)) { [IO.Path]::GetFullPath($Output) }
    else { [IO.Path]::GetFullPath((Join-Path $root $Output)) }
}
else {
    Join-Path $artifacts 'rook-win-x64'
}
$artifactsFull = [IO.Path]::GetFullPath($artifacts)
if (-not $stage.StartsWith($artifactsFull, [StringComparison]::OrdinalIgnoreCase)) {
    throw "the staging directory must stay under $artifactsFull"
}

if (Test-Path -LiteralPath $stage) {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
$bin = Join-Path $stage 'bin'
$app = Join-Path $stage 'app'
New-Item -ItemType Directory -Force -Path $bin, $app | Out-Null

Write-Host "Packaging Rook $Version into $stage"
$env:DOTNET_NOLOGO = 'true'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = 'true'

Write-Host 'Publishing rl (self-contained single-file win-x64 with native libraries beside it)'
Invoke-Checked 'dotnet' @(
    'publish', 'src/Re.Cli.App/Re.Cli.App.csproj',
    '-c', $Configuration,
    '-p:PublishProfile=win-x64',
    '-o', $bin,
    '--nologo'
)

Write-Host 'Publishing rl-complete (Native AOT win-x64)'
Invoke-Checked 'dotnet' @(
    'publish', 'tools/Re.Cli.Completion/Re.Cli.Completion.csproj',
    '-c', $Configuration,
    '-r', 'win-x64',
    '-p:PublishAot=true',
    '-p:NuGetAudit=false',
    '-o', $bin,
    '--nologo'
)

Write-Host 'Building rookd and rook-launcher'
Invoke-Checked 'cargo' @(
    'build', '--release', '--locked',
    '--manifest-path', 'daemon/Cargo.toml',
    '--bin', 'rookd', '--bin', 'rook-launcher'
)
Copy-Item -LiteralPath (Join-Path $root 'daemon/target/release/rookd.exe') -Destination $bin
Copy-Item -LiteralPath (Join-Path $root 'daemon/target/release/rook-launcher.exe') -Destination $stage

Write-Host 'Publishing base modules'
$modulesRoot = Join-Path $root 'modules'
$publishedModules = @()
foreach ($directory in Get-ChildItem -LiteralPath $modulesRoot -Directory) {
    $manifestPath = Join-Path $directory.FullName 'module.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { continue }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $id = [string]$manifest.id
    $kind = if ($manifest.kind) { [string]$manifest.kind } else { 'extension' }
    $distribution = if ($manifest.distribution) { [string]$manifest.distribution } else { 'bundled' }
    if (-not $id) { throw "$manifestPath has no id" }
    if (-not $manifest.version) { throw "$manifestPath has no version" }
    if ($kind -eq 'game' -or $distribution -eq 'registry') {
        throw "$id is not a base module and must not be bundled"
    }
    $moduleOutput = Join-Path $bin "modules/$id"
    Invoke-Checked 'dotnet' @(
        'publish', $directory.FullName,
        '-c', $Configuration,
        '--self-contained', 'false',
        '-p:DebugType=None',
        '-p:DebugSymbols=false',
        "-p:ModuleVersion=$($manifest.version)",
        '--output', $moduleOutput,
        '--runtime', 'win-x64',
        '--nologo'
    )
    if (-not (Test-Path -LiteralPath (Join-Path $moduleOutput 'module.json'))) {
        throw "$id did not publish module.json"
    }
    $publishedModules += $id
}
if ($publishedModules.Count -eq 0) { throw 'no base modules were published' }

Get-ChildItem -LiteralPath $bin -Recurse -File |
    Where-Object { $_.Extension -in '.pdb', '.xml' } |
    Remove-Item -Force

$expectedBin = @('rl.exe', 'rl-complete.exe', 'rookd.exe', 'e_sqlite3.dll', 'libSkiaSharp.dll', 'modules')
$actualBin = @(Get-ChildItem -LiteralPath $bin | Select-Object -ExpandProperty Name)
$missing = @($expectedBin | Where-Object { $_ -notin $actualBin })
$extra = @($actualBin | Where-Object { $_ -notin $expectedBin })
if ($missing.Count -gt 0 -or $extra.Count -gt 0) {
    throw "bin/ must contain exactly $($expectedBin -join ', '); missing: $($missing -join ', '); extra: $($extra -join ', ')"
}

if (-not $SkipDesktop) {
    $flutterCommand = Get-Command $Flutter -ErrorAction SilentlyContinue
    if (-not $flutterCommand) { throw "flutter was not found: $Flutter" }
    $flutterPath = if ($flutterCommand.Source) { $flutterCommand.Source } else { $Flutter }
    $desktop = Join-Path $root 'apps/desktop'
    Write-Host 'Building the Windows desktop bundle'
    Invoke-Checked $flutterPath @('pub', 'get') $desktop
    Invoke-Checked $flutterPath @(
        'build', 'windows', '--release',
        '--dart-define=RL_REQUIRE_DAEMON=true'
    ) $desktop
    $release = Join-Path $desktop 'build/windows/x64/runner/Release'
    if (-not (Test-Path -LiteralPath (Join-Path $release 'rook_desktop.exe'))) {
        throw "the desktop build did not produce rook_desktop.exe under $release"
    }
    Copy-Item -Path (Join-Path $release '*') -Destination $app -Recurse -Force
}
elseif (-not (Test-Path -LiteralPath (Join-Path $app 'rook_desktop.exe'))) {
    throw 'SkipDesktop was requested but the staging app/ has no desktop bundle'
}

Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $stage
Copy-Item -LiteralPath (Join-Path $root 'LICENSES') -Destination $stage -Recurse
Set-Content -LiteralPath (Join-Path $stage 'VERSION') -Value $Version -NoNewline -Encoding Ascii

$signFiles = @(
    (Join-Path $bin 'rl.exe'),
    (Join-Path $bin 'rl-complete.exe'),
    (Join-Path $bin 'rookd.exe'),
    (Join-Path $bin 'e_sqlite3.dll'),
    (Join-Path $bin 'libSkiaSharp.dll'),
    (Join-Path $stage 'rook-launcher.exe')
)
if (-not $SkipDesktop) {
    $signFiles += (Join-Path $app 'rook_desktop.exe')
}

$installer = $null
if ($SigningCertificateThumbprint) {
    Write-Host 'Signing Windows executables'
    Invoke-Checked 'powershell' @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass',
        '-File', (Join-Path $root 'scripts/sign-windows.ps1'),
        '-Thumbprint', $SigningCertificateThumbprint,
        '-Files', ($signFiles -join ';')
    )
}
elseif ($RequireSignature) {
    throw 'RequireSignature was requested but no signing certificate thumbprint was supplied'
}
else {
    Write-Warning 'The package is unsigned. Pass -SigningCertificateThumbprint for a release build.'
}

$zip = Join-Path $artifacts 'rook-win-x64.zip'
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal
Write-Host "Wrote $zip"

if ($CompileInstaller) {
    $iscc = Find-Iscc
    if (-not $iscc) {
        if ($RequireInstaller) { throw 'Inno Setup (ISCC.exe) is required but was not found' }
        Write-Warning 'Inno Setup was not found; the installer was not compiled'
    }
    else {
        Write-Host "Compiling the installer with $iscc"
        Invoke-Checked $iscc @(
            "/DAppVersion=$Version",
            "/DStageDir=$stage",
            "/O$artifacts",
            (Join-Path $root 'installer/rook.iss')
        )
        $installer = Get-ChildItem -LiteralPath $artifacts -Filter 'Rook-Setup-*.exe' |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
        if (-not $installer) { throw 'Inno Setup did not produce Rook-Setup-*.exe' }
        if ($SigningCertificateThumbprint) {
            Write-Host 'Signing the installer'
            Invoke-Checked 'powershell' @(
                '-NoProfile', '-ExecutionPolicy', 'Bypass',
                '-File', (Join-Path $root 'scripts/sign-windows.ps1'),
                '-Thumbprint', $SigningCertificateThumbprint,
                '-Files', $installer.FullName
            )
        }
        Write-Host "Wrote $($installer.FullName)"
    }
}
elseif ($RequireInstaller) {
    throw 'RequireInstaller was requested but -CompileInstaller was not passed'
}

if ($RequireSignature) {
    $verify = @(
        (Join-Path $bin 'rl.exe'),
        (Join-Path $bin 'rl-complete.exe'),
        (Join-Path $bin 'rookd.exe'),
        (Join-Path $bin 'e_sqlite3.dll'),
        (Join-Path $bin 'libSkiaSharp.dll'),
        (Join-Path $stage 'rook-launcher.exe')
    )
    if (-not $SkipDesktop) { $verify += (Join-Path $app 'rook_desktop.exe') }
    if ($installer) { $verify += $installer.FullName }
    foreach ($file in $verify) {
        $signature = Get-AuthenticodeSignature -LiteralPath $file
        if ($signature.Status -ne 'Valid') {
            throw "signature is not valid for ${file}: $($signature.Status)"
        }
    }
}

Write-Host "Package ready: $stage"
Write-Host "Modules: $($publishedModules -join ', ')"
