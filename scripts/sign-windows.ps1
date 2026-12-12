# Authenticode-sign Windows executables with a certificate from the current user's store.
#
#   powershell -ExecutionPolicy Bypass -File scripts\sign-windows.ps1 `
#     -Thumbprint <sha1> -Files "path1;path2"
#
# Release signing belongs in the protected release environment: the certificate private key must
# never be copied into the repository or an artifacts directory. Timestamping is mandatory unless
# -TimestampUrl is explicitly empty (useful only for a local signing drill).
param(
    [Parameter(Mandatory = $true)][string]$Thumbprint,
    [Parameter(Mandatory = $true)][string]$Files,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'

function Find-SignTool {
    $command = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path -LiteralPath $kits) {
        $candidate = Get-ChildItem -LiteralPath $kits -Directory |
            Sort-Object Name -Descending |
            ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' } |
            Where-Object { Test-Path -LiteralPath $_ } |
            Select-Object -First 1
        if ($candidate) { return $candidate }
    }
    throw 'signtool.exe was not found. Install the Windows SDK signing tools.'
}

$signTool = Find-SignTool
$paths = @($Files -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
if ($paths.Count -eq 0) { throw 'no files were supplied for signing' }

foreach ($path in $paths) {
    if (-not (Test-Path -LiteralPath $path)) { throw "signing target is missing: $path" }
    $arguments = @('sign', '/sha1', $Thumbprint, '/fd', 'SHA256')
    if ($TimestampUrl) {
        $arguments += @('/tr', $TimestampUrl, '/td', 'SHA256')
    }
    $arguments += $path
    & $signTool @arguments
    if ($LASTEXITCODE -ne 0) { throw "signtool exited with $LASTEXITCODE for $path" }
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($signature.Status -ne 'Valid') {
        throw "signature is not valid for ${path}: $($signature.Status)"
    }
    Write-Host "Signed $path"
}
