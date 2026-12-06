# Start the Windows operation daemon, the rookd gRPC edge and the Flutter desktop shell.
# The C# daemon owns commands and history; rookd only adapts the loopback gRPC contract.
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$port = 47654
$rl = if ($env:ROOK_RL) {
    $env:ROOK_RL
}
elseif (Test-Path (Join-Path $root 'artifacts/rl-publish/rl.exe')) {
    Join-Path $root 'artifacts/rl-publish/rl.exe'
}
else {
    Join-Path $root 'src/Re.Cli.App/bin/Release/net10.0/win-x64/rl.exe'
}
$rookd = Join-Path $root 'daemon/target/release/rookd.exe'
$state = if ($env:APPDATA) { Join-Path $env:APPDATA 'rook' } else { Join-Path $env:USERPROFILE 'AppData/Roaming/rook' }
$local = if ($env:LOCALAPPDATA) { Join-Path $env:LOCALAPPDATA 'rook' } else { Join-Path $env:USERPROFILE 'AppData/Local/rook' }
$endpoint = if ($env:ROOK_RL_DAEMON_SOCKET) { $env:ROOK_RL_DAEMON_SOCKET } else { Join-Path $state 'run/daemon.endpoint' }
$token = if ($env:ROOKD_TOKEN_FILE) { $env:ROOKD_TOKEN_FILE } else { Join-Path $local 'daemon.token' }
$log = Join-Path $state 'desktop-daemon.log'
$coreOut = "$log.core.out"
$coreErr = "$log.core.err"
$startedCore = $null
$startedEdge = $null

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $log) | Out-Null

function Test-Port([int]$Port) {
    try {
        $client = [Net.Sockets.TcpClient]::new()
        $client.Connect('127.0.0.1', $Port)
        $client.Dispose()
        return $true
    }
    catch {
        return $false
    }
}

try {
    if (-not (Test-Path $endpoint)) {
        if (-not (Test-Path $rl)) {
            throw "The launcher core is missing at $rl. Build it with dotnet publish src/Re.Cli.App."
        }
        Write-Host 'Starting the operation daemon'
        $startedCore = Start-Process -FilePath $rl -ArgumentList @('daemon', 'run') `
            -RedirectStandardOutput $coreOut -RedirectStandardError $coreErr `
            -WindowStyle Hidden -PassThru
        for ($i = 0; $i -lt 200 -and -not (Test-Path $endpoint); $i++) {
            if ($startedCore.HasExited) {
                throw "The operation daemon exited before publishing $endpoint. See $coreErr"
            }
            Start-Sleep -Milliseconds 50
        }
        if (-not (Test-Path $endpoint)) {
            throw "The operation daemon did not publish $endpoint. See $coreErr"
        }
    }
    else {
        Write-Host "Attaching to the operation daemon at $endpoint"
    }

    if (-not (Test-Port $port)) {
        if (-not (Test-Path $rookd)) {
            throw "rookd is missing at $rookd. Build it with cargo build --release --manifest-path daemon/Cargo.toml."
        }
        Write-Host "Starting rookd on 127.0.0.1:$port"
        $env:ROOK_RL = $rl
        $startedEdge = Start-Process -FilePath $rookd -ArgumentList @('--listen', "127.0.0.1:$port") `
            -RedirectStandardOutput "$log.edge.out" -RedirectStandardError "$log.edge.err" `
            -WindowStyle Hidden -PassThru
        for ($i = 0; $i -lt 100 -and -not (Test-Port $port); $i++) {
            if ($startedEdge.HasExited) {
                throw "rookd exited before listening. See $log.edge.err"
            }
            Start-Sleep -Milliseconds 100
        }
        if (-not (Test-Port $port)) {
            throw "rookd did not open 127.0.0.1:$port. See $log.edge.err"
        }
        if (-not (Test-Path $token)) {
            throw "rookd did not publish its token at $token."
        }
    }
    else {
        Write-Host "Attaching to rookd on 127.0.0.1:$port"
    }

    Push-Location (Join-Path $root 'apps/desktop')
    try {
        flutter run -d windows
    }
    finally {
        Pop-Location
    }
}
finally {
    if ($startedEdge -and -not $startedEdge.HasExited) { Stop-Process -Id $startedEdge.Id -Force }
    if ($startedCore -and -not $startedCore.HasExited) { Stop-Process -Id $startedCore.Id -Force }
}
