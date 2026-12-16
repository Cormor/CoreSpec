# Validates an existing release and corrupts copies, never the source directory.
# No keys, test signatures, EXE launches or network service are required.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Workspace,
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]+\.[0-9]+\.[0-9]+$')][string]$Version
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$check = Join-Path $PSScriptRoot '..\scripts\verify-release.ps1'
$release = (Get-Item -LiteralPath $Directory).FullName
$copy = Join-Path (Get-Item -LiteralPath $Workspace).FullName ('release test ' + [Guid]::NewGuid().ToString('N'))
$exe = "CoreSpec-v$Version-win-x64.exe"
$manifest = 'lixing-update-manifest.json'
$signature = 'lixing-update-manifest.sig'

function Assert-CoreSpecReleaseRejected([string]$Expected, [string]$TargetVersion = $Version) {
    try { $null = & $check -Directory $copy -Version $TargetVersion }
    catch {
        if ($_.Exception.Message -notlike ($Expected + '*')) { throw }
        Write-Output "Rejected: $Expected"
        return
    }
    throw "Invalid input accepted: $Expected"
}

function Test-CoreSpecChangedByte([string]$Name, [string]$Expected) {
    $path = Join-Path $copy $Name
    $stream = [IO.File]::Open($path, 'Open', 'ReadWrite', 'None')
    try {
        $byte = $stream.ReadByte()
        $stream.Position = 0
        $stream.WriteByte($byte -bxor 1)
    } finally { $stream.Dispose() }
    Assert-CoreSpecReleaseRejected $Expected
    [IO.File]::Copy((Join-Path $release $Name), $path, $true)
}

$verified = & $check -Directory $release -Version $Version
if (!$verified.Verified) { throw 'Expected a genuine signed release' }
$null = New-Item -ItemType Directory -Path $copy
try {
    foreach ($name in $exe,$manifest,$signature) {
        [IO.File]::Copy((Join-Path $release $name), (Join-Path $copy $name))
    }
    $wrongVersion = if ($Version -eq '0.0.0') { '0.0.1' } else { '0.0.0' }
    Assert-CoreSpecReleaseRejected 'Unexpected application' $wrongVersion
    Test-CoreSpecChangedByte $manifest 'Invalid CoreSpec manifest signature'
    Test-CoreSpecChangedByte $signature 'Invalid CoreSpec manifest signature'
    Test-CoreSpecChangedByte $exe 'Portable EXE size or SHA-256 mismatch'
    [IO.File]::WriteAllBytes((Join-Path $copy $signature), [byte[]]@(0))
    Assert-CoreSpecReleaseRejected 'Invalid manifest or signature length'
    Write-Output "PASS: verified $Version, rejected wrong version and four corrupt inputs."
} finally {
    foreach ($name in $exe,$manifest,$signature) { [IO.File]::Delete((Join-Path $copy $name)) }
    [IO.Directory]::Delete($copy)
}
