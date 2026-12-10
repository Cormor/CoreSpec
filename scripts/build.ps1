<#
.SYNOPSIS
    CoreSpec v1.0 reproducible build, LixingComponents integrity verification, test, and single-file publish script.
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipDesignCheck
)

$ErrorActionPreference = 'Stop'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$DistDir = Join-Path $RepoRoot 'dist'

Write-Host "[1/4] Verifying locked LixingComponents & design-token SHA-256 integrity..." -ForegroundColor Cyan
if (-not $SkipDesignCheck) {
    $webRelease = Join-Path $RepoRoot 'ui\vendor\lixing-components\release.json'
    $designRelease = Join-Path $RepoRoot 'ui\vendor\lixing-design\release.json'
    foreach ($relPath in @($webRelease, $designRelease)) {
        if (-not (Test-Path $relPath)) {
            throw "Missing locked release manifest: $relPath"
        }
        $rel = Get-Content -Raw -Encoding UTF8 $relPath | ConvertFrom-Json
        $dir = Split-Path -Parent $relPath
        foreach ($prop in $rel.files.PSObject.Properties) {
            $filePath = Join-Path $dir $prop.Name
            if (-not (Test-Path $filePath)) {
                throw "Missing locked component asset: $filePath"
            }
            $expected = ([string]$prop.Value).ToLowerInvariant()
            $actual = (Get-FileHash -Algorithm SHA256 -Path $filePath).Hash.ToLowerInvariant()
            if ($actual -ne $expected) {
                throw "SHA-256 mismatch for $($prop.Name): expected=$expected actual=$actual"
            }
        }
        $fileCount = @($rel.files.PSObject.Properties).Count
        Write-Host "  OK: $relPath ($fileCount files verified)"
    }
    $webDef = (Get-Content -Raw -Encoding UTF8 $webRelease | ConvertFrom-Json).definitionSHA256.ToLowerInvariant()
    $desDef = (Get-Content -Raw -Encoding UTF8 $designRelease | ConvertFrom-Json).definitionSHA256.ToLowerInvariant()
    if ($webDef -ne $desDef) {
        throw "definitionSHA256 mismatch between lixing-components ($webDef) and lixing-design ($desDef)"
    }
    Write-Host "  OK: definitionSHA256 aligned ($webDef)"
}

if (-not $SkipTests) {
    Write-Host "[2/4] Running CoreSpec automated unit & isolated control tests..." -ForegroundColor Cyan
    & dotnet test (Join-Path $RepoRoot 'tests\CoreSpec.Tests\CoreSpec.Tests.csproj') -p:Platform=x64 -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
}

Write-Host "[3/4] Publishing self-contained single-file CoreSpec.exe (win-x64, Release)..." -ForegroundColor Cyan
if (Test-Path $DistDir) { Remove-Item -Recurse -Force $DistDir }
New-Item -ItemType Directory -Path $DistDir | Out-Null

& dotnet publish (Join-Path $RepoRoot 'src\CoreSpec.Host\CoreSpec.Host.csproj') `
    -c Release `
    -r win-x64 `
    -p:Platform=x64 `
    -p:CoreSpecSingleFile=true `
    -p:SelfContained=true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishTrimmed=false `
    -o $DistDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$exePath = Join-Path $DistDir 'CoreSpec.exe'
if (-not (Test-Path $exePath)) { throw "Expected single-file output missing: $exePath" }

$hash = (Get-FileHash -Algorithm SHA256 -Path $exePath).Hash.ToLowerInvariant()
$sizeMb = [math]::Round((Get-Item $exePath).Length / 1MB, 2)
$vi = (Get-Item $exePath).VersionInfo

Write-Host "[4/4] Publish complete!" -ForegroundColor Green
Write-Host "  Artifact : $exePath ($sizeMb MB)"
Write-Host "  SHA-256  : $hash"
Write-Host "  Product  : $($vi.ProductName) v$($vi.ProductVersion)"
Write-Host "  Company  : $($vi.CompanyName)"

$receipt = @{
    artifact = 'CoreSpec.exe'
    sizeBytes = (Get-Item $exePath).Length
    sizeMb = $sizeMb
    sha256 = $hash
    productName = $vi.ProductName
    fileDescription = $vi.FileDescription
    companyName = $vi.CompanyName
    fileVersion = $vi.FileVersion
    builtAt = (Get-Date).ToString('o')
} | ConvertTo-Json -Depth 4
Set-Content -Path (Join-Path $DistDir 'build-receipt.json') -Value $receipt -Encoding UTF8
