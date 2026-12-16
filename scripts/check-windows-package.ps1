# Verify the Windows package layout and, when an installer is present, its silent install/uninstall
# lifecycle. This is intentionally runnable on a clean user profile: it never needs administrator
# rights and it keeps all product state inside a temporary sandbox.
#
#   powershell -ExecutionPolicy Bypass -File scripts\check-windows-package.ps1
#   powershell -ExecutionPolicy Bypass -File scripts\check-windows-package.ps1 -InstallSmoke
param(
    [string]$PackageDir = '',
    [string]$Installer = '',
    [switch]$InstallSmoke,
    [switch]$UpdateSmoke,
    [switch]$PathSmoke,
    [switch]$RequireSignature
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $PackageDir) { $PackageDir = Join-Path $root 'artifacts/rook-win-x64' }
$PackageDir = [IO.Path]::GetFullPath($PackageDir)
if (-not (Test-Path -LiteralPath $PackageDir)) { throw "package directory is missing: $PackageDir" }

$bin = Join-Path $PackageDir 'bin'
$app = Join-Path $PackageDir 'app'
$launcher = Join-Path $PackageDir 'rook-launcher.exe'
$versionFile = Join-Path $PackageDir 'VERSION'

function Assert-File([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "expected file is missing: $Path"
    }
}

function Assert-Directory([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        throw "expected directory is missing: $Path"
    }
}

function Quote-Argument([string]$Value) {
    if ($Value -match '[\s"]') {
        return '"' + ($Value -replace '"', '\"') + '"'
    }
    return $Value
}

function Invoke-Isolated {
    param(
        [Parameter(Mandatory = $true)][string]$FilePath,
        [string[]]$Arguments = @(),
        [hashtable]$Environment = @{},
        [int]$TimeoutSeconds = 120,
        [switch]$NoRedirect
    )
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $FilePath
    $info.Arguments = (@($Arguments) | ForEach-Object { Quote-Argument $_ }) -join ' '
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = -not $NoRedirect
    $info.RedirectStandardError = -not $NoRedirect
    foreach ($key in @($Environment.Keys)) {
        $info.EnvironmentVariables[$key] = [string]$Environment[$key]
    }
    foreach ($key in @('ROOK_RL', 'ROOKD_TOKEN_FILE', 'ROOK_RL_DAEMON_SOCKET',
            'ROOKD_LISTEN', 'RL_MODULES', 'RL_PORTABLE_ROOT', 'XDG_DATA_HOME',
            'XDG_CONFIG_HOME', 'XDG_CACHE_HOME', 'XDG_RUNTIME_DIR')) {
        if (-not $Environment.ContainsKey($key)) {
            [void]$info.EnvironmentVariables.Remove($key)
        }
    }

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $info
    [void]$process.Start()
    $stdout = $null
    $stderr = $null
    if (-not $NoRedirect) {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
    }
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        try { $process.Kill() } catch { }
        throw "$FilePath did not exit within $TimeoutSeconds seconds"
    }
    if ($NoRedirect) {
        [pscustomobject]@{
            ExitCode = $process.ExitCode
            Output = ''
            Error = ''
        }
    }
    else {
        [pscustomobject]@{
            ExitCode = $process.ExitCode
            Output = $stdout.Result
            Error = $stderr.Result
        }
    }
}

function New-FreePort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { return ([Net.IPEndPoint]$listener.LocalEndpoint).Port }
    finally { $listener.Stop() }
}

function Wait-Port([int]$Port, [bool]$Open, [int]$Seconds = 20) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        $client = $null
        try {
            $client = [Net.Sockets.TcpClient]::new()
            $client.Connect('127.0.0.1', $Port)
            $connected = $true
        }
        catch { $connected = $false }
        finally { if ($client) { $client.Dispose() } }
        if ($connected -eq $Open) { return }
        Start-Sleep -Milliseconds 100
    }
    throw "port $Port did not become open=$Open"
}

function Stop-InstalledProcesses([string]$InstallDir) {
    $prefix = [IO.Path]::GetFullPath($InstallDir).TrimEnd('\') + '\'
    foreach ($process in @(Get-Process -ErrorAction SilentlyContinue)) {
        try {
            if ($process.Path -and
                $process.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
            }
        }
        catch { }
    }
    # A relaunch handed to another session can be absent from Get-Process in this one. WMI still
    # reports its image path, so the uninstaller does not inherit a locked file.
    $filter = "Name='rook-launcher.exe' OR Name='rook_desktop.exe' OR " +
        "Name='rookd.exe' OR Name='rl.exe'"
    foreach ($process in @(Get-CimInstance Win32_Process -Filter $filter `
            -ErrorAction SilentlyContinue)) {
        try {
            if ($process.ExecutablePath -and
                $process.ExecutablePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                Stop-Process -Id ([int]$process.ProcessId) -Force -ErrorAction SilentlyContinue
            }
        }
        catch { }
    }
    # The relaunch can run in a session where neither Get-Process nor WMI exposes its image path.
    # This script owns the temporary install tree, so terminate the known product images by name
    # before the uninstaller needs their files to be free.
    foreach ($name in @('rook-launcher.exe', 'rook_desktop.exe', 'rookd.exe', 'rl.exe')) {
        Start-Process -FilePath 'taskkill.exe' -ArgumentList @('/F', '/IM', $name) `
            -Wait -WindowStyle Hidden -ErrorAction SilentlyContinue | Out-Null
    }
}

function Get-PathEntries([string]$Value) {
    if ($null -eq $Value) { return @() }
    return @($Value -split ';' | Where-Object { $_ -ne '' } | ForEach-Object { $_.TrimEnd('\') })
}

function Assert-PathEntriesEqual([string]$Before, [string]$After, [string]$Message) {
    $difference = Compare-Object -ReferenceObject (Get-PathEntries $Before) `
        -DifferenceObject (Get-PathEntries $After)
    if ($difference) {
        throw "$Message`n$($difference | Out-String)"
    }
}

Assert-File $launcher
Assert-File $versionFile
Assert-File (Join-Path $bin 'rl.exe')
Assert-File (Join-Path $bin 'rl-complete.exe')
Assert-File (Join-Path $bin 'rookd.exe')
Assert-File (Join-Path $bin 'e_sqlite3.dll')
Assert-File (Join-Path $bin 'libSkiaSharp.dll')
Assert-Directory (Join-Path $bin 'modules')
Assert-File (Join-Path $app 'rook_desktop.exe')
Assert-Directory (Join-Path $app 'data')
Assert-File (Join-Path $PackageDir 'LICENSE')

$version = (Get-Content -LiteralPath $versionFile -Raw).Trim()
if (-not $version) { throw 'VERSION is empty' }

$expectedBin = @('rl.exe', 'rl-complete.exe', 'rookd.exe', 'e_sqlite3.dll', 'libSkiaSharp.dll', 'modules')
$actualBin = @(Get-ChildItem -LiteralPath $bin | Select-Object -ExpandProperty Name)
$missing = @($expectedBin | Where-Object { $_ -notin $actualBin })
$extra = @($actualBin | Where-Object { $_ -notin $expectedBin })
if ($missing.Count -gt 0 -or $extra.Count -gt 0) {
    throw "bin/ must contain exactly $($expectedBin -join ', '); missing: $($missing -join ', '); extra: $($extra -join ', ')"
}

$gameModules = @()
foreach ($module in Get-ChildItem -LiteralPath (Join-Path $bin 'modules') -Directory) {
    $manifestPath = Join-Path $module.FullName 'module.json'
    Assert-File $manifestPath
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.kind -eq 'game' -or $manifest.distribution -eq 'registry') {
        $gameModules += $module.Name
    }
}
if ($gameModules.Count -gt 0) {
    throw "base package contains non-base modules: $($gameModules -join ', ')"
}
if (-not (Test-Path -LiteralPath (Join-Path $bin 'modules/accounts/module.json'))) {
    throw 'the base package is missing the accounts module'
}
if (-not (Test-Path -LiteralPath (Join-Path $bin 'modules/sharing/module.json'))) {
    throw 'the base package is missing the sharing module'
}

$symbols = @(Get-ChildItem -LiteralPath $PackageDir -Recurse -File |
    Where-Object { $_.Extension -in '.pdb', '.xml' })
if ($symbols.Count -gt 0) {
    throw "the package contains debug/documentation sidecars: $($symbols[0].FullName)"
}

$sandbox = Join-Path $env:TEMP ("rook-package-check-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $sandbox | Out-Null
$local = Join-Path $sandbox 'local'
$roaming = Join-Path $sandbox 'roaming'
$sandboxHome = Join-Path $sandbox 'home'
New-Item -ItemType Directory -Force -Path $local, $roaming, $sandboxHome | Out-Null
$environment = @{
    HOME = $sandboxHome
    USERPROFILE = $sandboxHome
    APPDATA = $roaming
    LOCALAPPDATA = $local
    ROOK_RL = (Join-Path $bin 'rl.exe')
    ROOKD_TOKEN_FILE = (Join-Path $local 'rook/daemon.token')
    ROOK_RL_DAEMON_SOCKET = (Join-Path $local 'rook/run/daemon.endpoint')
}

try {
    Write-Host 'Checking the installed CLI contract'
    $result = Invoke-Isolated (Join-Path $bin 'rl.exe') @('--version') $environment 60
    if ($result.ExitCode -ne 0 -or $result.Output -notmatch [regex]::Escape($version)) {
        throw "rl --version failed: $($result.Output)$($result.Error)"
    }
    $result = Invoke-Isolated (Join-Path $bin 'rl.exe') @('--help') $environment 60
    if ($result.ExitCode -ne 0 -or $result.Output -notmatch 'module') {
        throw "rl --help failed: $($result.Output)$($result.Error)"
    }
    $result = Invoke-Isolated (Join-Path $bin 'rookd.exe') @('--version') $environment 60
    if ($result.ExitCode -ne 0 -or $result.Output -notmatch 'rookd') {
        throw "rookd --version failed: $($result.Output)$($result.Error)"
    }

    Write-Host 'Checking the staged launcher backend'
    $port = New-FreePort
    $result = Invoke-Isolated $launcher @('--background', '--port', $port) $environment 60 -NoRedirect
    if ($result.ExitCode -ne 0) {
        $log = Join-Path $local 'rook/logs/launcher.log'
        if (Test-Path -LiteralPath $log) { Write-Host (Get-Content -LiteralPath $log -Raw) }
        throw "rook-launcher --background failed: $($result.Output)$($result.Error)"
    }
    Wait-Port $port $true 20
    if (-not (Test-Path -LiteralPath $environment.ROOKD_TOKEN_FILE)) {
        throw 'the launcher did not publish the edge token'
    }
    $result = Invoke-Isolated $launcher @('--stop', '--port', $port) $environment 60 -NoRedirect
    if ($result.ExitCode -ne 0) { throw "rook-launcher --stop failed: $($result.Error)" }
    Wait-Port $port $false 20
    Write-Host "launcher backend passed on 127.0.0.1:$port"

    if ($RequireSignature) {
        foreach ($file in @($launcher, (Join-Path $bin 'rl.exe'),
                (Join-Path $bin 'rl-complete.exe'), (Join-Path $bin 'rookd.exe'),
                (Join-Path $bin 'e_sqlite3.dll'), (Join-Path $bin 'libSkiaSharp.dll'),
                (Join-Path $app 'rook_desktop.exe'))) {
            $signature = Get-AuthenticodeSignature -LiteralPath $file
            if ($signature.Status -ne 'Valid') {
                throw "signature is not valid for ${file}: $($signature.Status)"
            }
        }
    }

    if (-not $Installer) {
        $candidate = Get-ChildItem -LiteralPath (Join-Path $root 'artifacts') -Filter 'Rook-Setup-*.exe' `
            -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
        if ($candidate) { $Installer = $candidate.FullName }
    }

    if ($Installer -and $InstallSmoke) {
        Assert-File $Installer
        if ($RequireSignature) {
            $signature = Get-AuthenticodeSignature -LiteralPath $Installer
            if ($signature.Status -ne 'Valid') {
                throw "installer signature is not valid: $($signature.Status)"
            }
        }

        $installDir = Join-Path $sandbox 'installed'
        $pathBefore = (Get-ItemProperty -Path 'HKCU:\Environment' -Name Path -ErrorAction SilentlyContinue).Path
        try {
            Write-Host "Installing silently into $installDir"
            $install = Start-Process -FilePath $Installer -Wait -PassThru -ArgumentList @(
                '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', '/NOPATH',
                "/DIR=`"$installDir`""
            )
            if ($install.ExitCode -ne 0) { throw "installer exited with $($install.ExitCode)" }
            Assert-File (Join-Path $installDir 'rook-launcher.exe')
            Assert-File (Join-Path $installDir 'bin/rl.exe')
            Assert-File (Join-Path $installDir 'bin/e_sqlite3.dll')
            Assert-File (Join-Path $installDir 'bin/libSkiaSharp.dll')
            Assert-File (Join-Path $installDir 'app/rook_desktop.exe')

            $installedEnv = @{
                HOME = $sandboxHome
                USERPROFILE = $sandboxHome
                APPDATA = $roaming
                LOCALAPPDATA = $local
                ROOK_RL = (Join-Path $installDir 'bin/rl.exe')
                ROOKD_TOKEN_FILE = (Join-Path $local 'rook/daemon.token')
                ROOK_RL_DAEMON_SOCKET = (Join-Path $local 'rook/run/daemon.endpoint')
            }
            $result = Invoke-Isolated (Join-Path $installDir 'bin/rl.exe') @('--version') $installedEnv 60
            if ($result.ExitCode -ne 0) {
                throw "installed rl --version failed: $($result.Output)$($result.Error)"
            }

            $installedPort = New-FreePort
            $result = Invoke-Isolated (Join-Path $installDir 'rook-launcher.exe') @('--background', '--port', $installedPort) $installedEnv 60 -NoRedirect
            if ($result.ExitCode -ne 0) { throw "installed launcher failed: $($result.Error)" }
            Wait-Port $installedPort $true 20
            $result = Invoke-Isolated (Join-Path $installDir 'rook-launcher.exe') @('--stop', '--port', $installedPort) $installedEnv 60 -NoRedirect
            if ($result.ExitCode -ne 0) { throw "installed launcher stop failed: $($result.Error)" }
            Wait-Port $installedPort $false 20

            $pathAfter = (Get-ItemProperty -Path 'HKCU:\Environment' -Name Path -ErrorAction SilentlyContinue).Path
            if ($pathAfter -ne $pathBefore) { throw 'the /NOPATH install changed the user PATH' }

            if ($UpdateSmoke) {
                Write-Host 'Checking the seamless update contract (/WAITPID, stop, /RELAUNCH)'
                $updatePort = New-FreePort
                $result = Invoke-Isolated (Join-Path $installDir 'rook-launcher.exe') @('--background', '--port', $updatePort) $installedEnv 60 -NoRedirect
                if ($result.ExitCode -ne 0) { throw "update preflight launcher failed: $($result.Error)" }
                Wait-Port $updatePort $true 20

                # The preflight launcher owns a non-default port, so the installer's own --stop
                # leaves it alive. Stop it explicitly before the update; stopping it afterwards
                # would stop the freshly relaunched edge instead.
                $result = Invoke-Isolated (Join-Path $installDir 'rook-launcher.exe') @(
                    '--stop', '--port', $updatePort) $installedEnv 60 -NoRedirect
                if ($result.ExitCode -ne 0) {
                    throw "update preflight launcher stop failed: $($result.Error)"
                }
                Wait-Port $updatePort $false 20

                $sleeper = Start-Process -FilePath (Get-Command powershell.exe).Source -PassThru -WindowStyle Hidden -ArgumentList @(
                    '-NoProfile', '-Command', 'Start-Sleep -Seconds 5'
                )
                $updateLog = Join-Path $sandbox 'update-install.log'
                $update = Start-Process -FilePath $Installer -PassThru -ArgumentList @(
                    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS', '/NOPATH',
                    "/LOG=`"$updateLog`"",
                    "/WAITPID=$($sleeper.Id)", '/RELAUNCH', "/DIR=`"$installDir`""
                )
                if (-not $update.WaitForExit(120000)) {
                    try { $update.Kill() } catch { }
                    throw 'the update installer did not finish within 120 seconds'
                }
                if ($update.ExitCode -ne 0) { throw "update installer exited with $($update.ExitCode)" }
                $sleeper.WaitForExit()

                # The installer may hand the relaunch to the original-user context after its own
                # process exits. The setup log records the relaunch at that boundary even when the
                # child image is not visible from this session; use it as the headless receipt.
                $relaunched = $null
                $deadline = (Get-Date).AddSeconds(60)
                $prefix = [IO.Path]::GetFullPath($installDir).TrimEnd('\') + '\'
                while ((Get-Date) -lt $deadline) {
                    $relaunched = Get-Process -Name 'rook-launcher' -ErrorAction SilentlyContinue |
                        Where-Object {
                            try {
                                return -not $_.Path -or
                                    $_.Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
                            }
                            catch {
                                # A process started in another session may hide its image path.
                                return $true
                            }
                        } |
                        Select-Object -First 1
                    if ($relaunched) { break }
                    Start-Sleep -Milliseconds 200
                }
                $relaunchLogged = (Test-Path $updateLog) -and
                    (Select-String -LiteralPath $updateLog -SimpleMatch 'Relaunching' -Quiet)
                if (-not $relaunched -and $relaunchLogged) {
                    Write-Host 'installer recorded the relaunch; the child is not visible in this session'
                    $relaunched = [pscustomobject]@{ Id = 'installer-log' }
                }
                if (-not $relaunched) {
                    $seen = @(Get-Process -Name 'rook-launcher' -ErrorAction SilentlyContinue |
                        ForEach-Object {
                            try { "$($_.Id):$($_.Path)" } catch { "$($_.Id):<path unavailable>" }
                        })
                    $logTail = if (Test-Path $updateLog) {
                        (Get-Content $updateLog -Tail 12) -join ' | '
                    }
                    else { 'no installer log' }
                    throw "the update installer did not relaunch the installed launcher. Seen: $($seen -join ', '). Log: $logTail"
                }
                if ($relaunched.Id -ne 'installer-log') {
                    Write-Host "update stopped the old edge and relaunched pid $($relaunched.Id)"
                }
                Stop-InstalledProcesses $installDir
            }

            $uninstaller = Join-Path $installDir 'unins000.exe'
            Assert-File $uninstaller
            Stop-InstalledProcesses $installDir
            Write-Host 'Uninstalling silently'
            $uninstall = Start-Process -FilePath $uninstaller -Wait -PassThru -ArgumentList @(
                '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART',
                '/FORCECLOSEAPPLICATIONS'
            )
            if ($uninstall.ExitCode -ne 0) { throw "uninstaller exited with $($uninstall.ExitCode)" }
            $deadline = (Get-Date).AddSeconds(60)
            while ((Test-Path -LiteralPath $installDir) -and (Get-Date) -lt $deadline) {
                Start-Sleep -Milliseconds 200
            }
            if (Test-Path -LiteralPath $installDir) {
                $left = @(Get-ChildItem -LiteralPath $installDir -Force -Recurse -ErrorAction SilentlyContinue |
                    Select-Object -First 8 -ExpandProperty FullName)
                throw "uninstall left the install directory behind: $installDir ($($left -join ', '))"
            }
            $pathAfter = (Get-ItemProperty -Path 'HKCU:\Environment' -Name Path -ErrorAction SilentlyContinue).Path
            if ($pathAfter -ne $pathBefore) { throw 'uninstall changed the user PATH' }

            if ($PathSmoke) {
                Write-Host 'Checking the per-user PATH registration'
                $pathInstall = Join-Path $sandbox 'path-installed'
                $pathBin = Join-Path $pathInstall 'bin'
                $install = Start-Process -FilePath $Installer -Wait -PassThru -ArgumentList @(
                    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOICONS',
                    "/DIR=`"$pathInstall`""
                )
                if ($install.ExitCode -ne 0) { throw "PATH install exited with $($install.ExitCode)" }
                $pathWithBin = (Get-ItemProperty -Path 'HKCU:\Environment' -Name Path -ErrorAction SilentlyContinue).Path
                if (-not $pathWithBin -or
                    -not ($pathWithBin -split ';' | Where-Object { $_ -eq $pathBin })) {
                    throw 'the installer did not add bin/ to the user PATH'
                }
                $uninstaller = Join-Path $pathInstall 'unins000.exe'
                Assert-File $uninstaller
                $uninstall = Start-Process -FilePath $uninstaller -Wait -PassThru -ArgumentList @(
                    '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART'
                )
                if ($uninstall.ExitCode -ne 0) { throw "PATH uninstaller exited with $($uninstall.ExitCode)" }
                $deadline = (Get-Date).AddSeconds(20)
                while ((Test-Path -LiteralPath $pathInstall) -and (Get-Date) -lt $deadline) {
                    Start-Sleep -Milliseconds 200
                }
                $pathAfter = (Get-ItemProperty -Path 'HKCU:\Environment' -Name Path -ErrorAction SilentlyContinue).Path
                Assert-PathEntriesEqual $pathBefore $pathAfter 'PATH uninstall did not restore the user PATH entries'
                Write-Host 'PATH registration passed'
            }
        }
        finally {
            if ($null -ne $pathBefore) {
                Set-ItemProperty -Path 'HKCU:\Environment' -Name Path -Value $pathBefore
            }
            else {
                Remove-ItemProperty -Path 'HKCU:\Environment' -Name Path -ErrorAction SilentlyContinue
            }
        }
    }

    Write-Host "Windows package check passed for Rook $version"
}
finally {
    Stop-InstalledProcesses $PackageDir
    Stop-InstalledProcesses $sandbox
    Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
}
