# Start the operation daemon and the gRPC edge in an isolated Windows profile, then run the
# desktop's daemon contract suite against the real transport. This is the Windows counterpart of
# scripts/check-desktop-daemon.sh: token auth, the wire schema and streamed replay cross the same
# real process boundary, over the loopback endpoint record instead of a Unix socket.
#
#   powershell -ExecutionPolicy Bypass -File scripts\check-desktop-daemon.ps1
#
# Build the pieces first:
#   dotnet build src/Re.Cli.App/Re.Cli.App.csproj -c Release
#   cargo build --release --manifest-path daemon/Cargo.toml

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot

function Resolve-Launcher {
    $candidates = @(
        (Join-Path $root 'artifacts/rl-publish/rl.exe'),
        (Join-Path $root 'src/Re.Cli.App/bin/Release/net10.0/win-x64/rl.exe'),
        (Join-Path $root 'src/Re.Cli.App/bin/Release/net10.0/rl.exe')
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) { return (Resolve-Path $candidate).Path }
    }
    throw "rl.exe is missing. Build src/Re.Cli.App in Release first."
}

function Resolve-Edge {
    $candidate = Join-Path $root 'daemon/target/release/rookd.exe'
    if (-not (Test-Path $candidate)) {
        throw "rookd.exe is missing at $candidate. Build daemon/Cargo.toml in release first."
    }
    return (Resolve-Path $candidate).Path
}

function Get-FreePort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try { return ([Net.IPEndPoint]$listener.LocalEndpoint).Port }
    finally { $listener.Stop() }
}

function Wait-Until([scriptblock]$Probe, [int]$Seconds, [string]$Message) {
    $deadline = (Get-Date).AddSeconds($Seconds)
    while ((Get-Date) -lt $deadline) {
        if (& $Probe) { return $true }
        Start-Sleep -Milliseconds 100
    }
    throw $Message
}

$rl = Resolve-Launcher
$edgePath = Resolve-Edge
$port = Get-FreePort
$sandbox = Join-Path $env:TEMP ("rook-desktop-contract-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $sandbox | Out-Null

$previous = @{
    APPDATA = $env:APPDATA
    LOCALAPPDATA = $env:LOCALAPPDATA
    ROOK_RL = $env:ROOK_RL
    ROOK_RL_DAEMON_SOCKET = $env:ROOK_RL_DAEMON_SOCKET
    ROOKD_TOKEN_FILE = $env:ROOKD_TOKEN_FILE
    RL_DAEMON_INTEGRATION = $env:RL_DAEMON_INTEGRATION
}

$env:APPDATA = Join-Path $sandbox 'appdata'
$env:LOCALAPPDATA = Join-Path $sandbox 'localappdata'
$env:ROOK_RL = $rl
$env:ROOK_RL_DAEMON_SOCKET = Join-Path $sandbox 'daemon.endpoint'
$env:ROOKD_TOKEN_FILE = Join-Path $sandbox 'daemon.token'
$env:RL_DAEMON_INTEGRATION = '1'
New-Item -ItemType Directory -Force -Path $env:APPDATA, $env:LOCALAPPDATA | Out-Null

$coreLog = Join-Path $sandbox 'core.log'
$edgeLog = Join-Path $sandbox 'edge.log'
$core = $null
$edge = $null
try {
    $core = Start-Process -FilePath $rl -ArgumentList @('daemon', 'run') `
        -RedirectStandardOutput $coreLog -RedirectStandardError "$coreLog.err" `
        -WindowStyle Hidden -PassThru
    Wait-Until { Test-Path $env:ROOK_RL_DAEMON_SOCKET } 20 `
        "the operation daemon did not publish $env:ROOK_RL_DAEMON_SOCKET" | Out-Null

    $edge = Start-Process -FilePath $edgePath -ArgumentList @('--listen', "127.0.0.1:$port") `
        -RedirectStandardOutput $edgeLog -RedirectStandardError "$edgeLog.err" `
        -WindowStyle Hidden -PassThru
    Wait-Until {
        if ($edge.HasExited) {
            throw "rookd exited before listening: $(Get-Content "$edgeLog.err" -Raw)"
        }
        try {
            $client = [Net.Sockets.TcpClient]::new()
            $client.Connect('127.0.0.1', $port)
            $client.Dispose()
            $true
        }
        catch { $false }
    } 20 "rookd did not open 127.0.0.1:$port" | Out-Null
    if (-not (Test-Path $env:ROOKD_TOKEN_FILE)) {
        throw "rookd did not publish its token at $env:ROOKD_TOKEN_FILE"
    }

    Push-Location (Join-Path $root 'apps/desktop')
    try {
        & flutter pub get
        if ($LASTEXITCODE -ne 0) { throw "flutter pub get exited $LASTEXITCODE" }
        & flutter test test_daemon/daemon_contract_test.dart `
            '--dart-define=RL_DAEMON_INTEGRATION=true' "--dart-define=RL_TEST_PORT=$port"
        if ($LASTEXITCODE -ne 0) { throw "desktop daemon contract exited $LASTEXITCODE" }
    }
    finally {
        Pop-Location
    }
}
catch {
    if (Test-Path $coreLog) { Get-Content $coreLog -Tail 40 | Write-Host }
    if (Test-Path "$coreLog.err") { Get-Content "$coreLog.err" -Tail 40 | Write-Host }
    if (Test-Path $edgeLog) { Get-Content $edgeLog -Tail 40 | Write-Host }
    if (Test-Path "$edgeLog.err") { Get-Content "$edgeLog.err" -Tail 40 | Write-Host }
    throw
}
finally {
    if ($edge -and -not $edge.HasExited) { Stop-Process -Id $edge.Id -Force }
    if ($core -and -not $core.HasExited) { Stop-Process -Id $core.Id -Force }
    foreach ($name in $previous.Keys) {
        Set-Item -Path "Env:$name" -Value $previous[$name]
    }
    Remove-Item -Recurse -Force $sandbox -ErrorAction SilentlyContinue
}

Write-Host "desktop daemon contract passed on 127.0.0.1:$port"
