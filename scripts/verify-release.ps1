# Run this script from a trusted checkout, not from the directory being verified.
# Works in Windows PowerShell 5.1 without starting the downloaded program.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Get-Item -LiteralPath $Directory
if ($root -isnot [IO.DirectoryInfo]) { throw 'Expected a local release directory.' }
$folder = $root.FullName
$certPath = Join-Path $PSScriptRoot '..\assets\release-certificate.cer'
$certHash = '18433d307b60c6962508c20e35e36206851bf69e2683a24fa43b2ec689ae69ca'
# Pin exactly the bytes we will use. Do not re-open a path after checking it.
$certBytes = [IO.File]::ReadAllBytes($certPath)
$sha = [Security.Cryptography.SHA256]::Create()
try { $fingerprint = [BitConverter]::ToString($sha.ComputeHash($certBytes)).Replace('-', '') }
finally { $sha.Dispose() }
if ($fingerprint -ne $certHash) {
    throw 'CoreSpec certificate fingerprint mismatch.'
}

$manifest = Get-Item -LiteralPath (Join-Path $folder 'lixing-update-manifest.json')
$signature = Get-Item -LiteralPath (Join-Path $folder 'lixing-update-manifest.sig')
if ($manifest.Length -gt 256KB -or $signature.Length -ne 384) { throw 'Invalid manifest or signature length.' }
$bytes = [IO.File]::ReadAllBytes($manifest.FullName)
$sig = [IO.File]::ReadAllBytes($signature.FullName)
$cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certBytes)
try {
    $key = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($cert)
    try {
        if (!$key.VerifyData($bytes, $sig, [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pkcs1)) { throw 'Invalid CoreSpec manifest signature.' }
    } finally { $key.Dispose() }
} finally { $cert.Dispose() }

$m = [Text.UTF8Encoding]::new($false, $true).GetString($bytes) | ConvertFrom-Json
if ($m.schema -ne 2 -or $m.appId -cne 'corespec' -or $m.repo -cne 'Cormor/CoreSpec' -or
    $m.platform -cne 'win32' -or $m.arch -cne 'x64' -or $m.channel -cne 'stable' -or $m.version -cne $Version) {
    throw 'Unexpected application, channel, architecture or version.'
}
$name = "CoreSpec-v$Version-win-x64.exe"
$items = @($m.artifacts | Where-Object { $_.kind -ceq 'portable' })
if ($items.Count -ne 1 -or $items[0].name -cne $name) { throw 'Unexpected portable artifact.' }
$exe = Get-Item -LiteralPath (Join-Path $folder $name)
$hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
if ($exe.Length -ne $items[0].size -or $hash -ne $items[0].sha256) { throw 'Portable EXE size or SHA-256 mismatch.' }
[pscustomobject]@{ Verified = $true; Version = $Version; File = $exe.FullName; SHA256 = $hash.ToLowerInvariant() }
