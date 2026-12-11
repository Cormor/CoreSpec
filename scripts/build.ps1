<#
.SYNOPSIS
    CoreSpec v1.3 reproducible build, LixingComponents integrity verification, test, and single-file publish script.
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipDesignCheck,
    [switch]$DisableTrim,
    [string]$OutDir = ""
)

$ErrorActionPreference = 'Stop'
$RepoRoot = [System.IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$StagingDir = [System.IO.Path]::GetFullPath((Join-Path $RepoRoot 'obj\dist-staging'))

if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $DistDir = [System.IO.Path]::GetFullPath((Join-Path $RepoRoot 'dist'))
} else {
    $outProvider = $null
    $outDrive = $null
    $resolvedOut = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir, [ref]$outProvider, [ref]$outDrive)
    if ($null -ne $outProvider -and $outProvider.Name -ne 'FileSystem') {
        throw "OutDir '$OutDir' must resolve to a FileSystem path (got provider '$($outProvider.Name)')."
    }
    $DistDir = [System.IO.Path]::GetFullPath($resolvedOut)
    if ($DistDir.Length -gt 3) {
        $DistDir = $DistDir.TrimEnd('\', '/')
    }
}

$distPrefix = $DistDir.TrimEnd('\', '/') + '\'
$stagingPrefix = $StagingDir.TrimEnd('\', '/') + '\'
if ($distPrefix.Equals($stagingPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
    $distPrefix.StartsWith($stagingPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
    $stagingPrefix.StartsWith($distPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "OutDir '$DistDir' must not equal, be inside, or contain staging directory '$StagingDir'."
}

function Test-IsFileLockException {
    param([Parameter(Mandatory = $true)][System.Exception]$Exception)
    $curr = $Exception
    while ($null -ne $curr) {
        if ($curr -is [System.IO.IOException] -or $curr -is [System.UnauthorizedAccessException]) {
            return $true
        }
        $curr = $curr.InnerException
    }
    return $false
}

function Resolve-SameVolumeTempDir {
    param([Parameter(Mandatory = $true)][string]$TargetDir)

    $targetFull = [System.IO.Path]::GetFullPath($TargetDir)
    $targetRoot = [System.IO.Path]::GetPathRoot($targetFull)
    $targetPrefix = $targetFull.TrimEnd('\', '/') + '\'

    $candidates = @()
    if (-not [string]::IsNullOrWhiteSpace($env:TEMP)) { $candidates += $env:TEMP }
    if (-not [string]::IsNullOrWhiteSpace($env:TMP)) { $candidates += $env:TMP }
    if (-not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        $candidates += (Join-Path $env:LOCALAPPDATA 'Temp')
    }

    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($cand in $candidates) {
        try {
            $candFull = [System.IO.Path]::GetFullPath($cand)
        } catch {
            continue
        }
        if (-not $seen.Add($candFull)) { continue }

        $candRoot = [System.IO.Path]::GetPathRoot($candFull)
        if (-not [string]::Equals($targetRoot, $candRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }
        if ($candFull.Equals($targetFull, [System.StringComparison]::OrdinalIgnoreCase) -or
            $candFull.StartsWith($targetPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            continue
        }
        if (-not (Test-Path -LiteralPath $candFull)) {
            try {
                New-Item -ItemType Directory -Path $candFull -Force -ErrorAction Stop | Out-Null
            } catch {
                continue
            }
        }
        return $candFull
    }

    return $null
}

Write-Host "[1/4] Verifying locked LixingComponents & design-token SHA-256 integrity..." -ForegroundColor Cyan
if (-not $SkipDesignCheck) {
    $webRelease = Join-Path $RepoRoot 'ui\vendor\lixing-components\release.json'
    $designRelease = Join-Path $RepoRoot 'ui\vendor\lixing-design\release.json'
    foreach ($relPath in @($webRelease, $designRelease)) {
        if (-not (Test-Path -LiteralPath $relPath)) {
            throw "Missing locked release manifest: $relPath"
        }
        $rel = Get-Content -Raw -Encoding UTF8 -LiteralPath $relPath | ConvertFrom-Json
        $dir = Split-Path -Parent $relPath
        foreach ($prop in $rel.files.PSObject.Properties) {
            $filePath = Join-Path $dir $prop.Name
            if (-not (Test-Path -LiteralPath $filePath)) {
                throw "Missing locked component asset: $filePath"
            }
            $expected = ([string]$prop.Value).ToLowerInvariant()
            $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $filePath).Hash.ToLowerInvariant()
            if ($actual -ne $expected) {
                throw "SHA-256 mismatch for $($prop.Name): expected=$expected actual=$actual"
            }
        }
        $fileCount = @($rel.files.PSObject.Properties).Count
        Write-Host "  OK: $relPath ($fileCount files verified)"
    }
    $webDef = (Get-Content -Raw -Encoding UTF8 -LiteralPath $webRelease | ConvertFrom-Json).definitionSHA256.ToLowerInvariant()
    $desDef = (Get-Content -Raw -Encoding UTF8 -LiteralPath $designRelease | ConvertFrom-Json).definitionSHA256.ToLowerInvariant()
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

Write-Host "[3/4] Publishing self-contained single-file CoreSpec.exe (win-x64, Release) to staging..." -ForegroundColor Cyan
if (Test-Path -LiteralPath $StagingDir) {
    Remove-Item -LiteralPath $StagingDir -Recurse -Force
}
New-Item -ItemType Directory -Path $StagingDir -Force | Out-Null

& dotnet publish (Join-Path $RepoRoot 'src\CoreSpec.Host\CoreSpec.Host.csproj') `
    -c Release `
    -r win-x64 `
    -p:Platform=x64 `
    -p:CoreSpecSingleFile=true `
    -p:SelfContained=true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PublishTrimmed=$(if ($DisableTrim) { 'false' } else { 'true' }) `
    -o $StagingDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$stagedExe = Join-Path $StagingDir 'CoreSpec.exe'
if (-not (Test-Path -LiteralPath $stagedExe)) {
    throw "Expected single-file output missing in staging: $stagedExe"
}

Get-ChildItem -LiteralPath $StagingDir -Recurse -File |
    Where-Object { $_.Extension -in '.pdb', '.xml' } |
    Remove-Item -Force

$stagedFiles = @(Get-ChildItem -LiteralPath $StagingDir -Recurse -File)
if ($stagedFiles.Count -eq 0 -or -not (Test-Path -LiteralPath $stagedExe)) {
    throw "Staged CoreSpec.exe missing after cleanup: $stagedExe"
}

if (-not (Test-Path -LiteralPath $DistDir)) {
    New-Item -ItemType Directory -Path $DistDir -Force | Out-Null
}

$exePath = Join-Path $DistDir 'CoreSpec.exe'
$movedOldExePath = $null

if (Test-Path -LiteralPath $exePath) {
    try {
        Remove-Item -LiteralPath $exePath -Force -ErrorAction Stop
    } catch {
        if (-not (Test-IsFileLockException -Exception $_.Exception)) {
            throw
        }

        $sameVolTempDir = Resolve-SameVolumeTempDir -TargetDir $DistDir
        if ($null -eq $sameVolTempDir) {
            $targetRoot = [System.IO.Path]::GetPathRoot([System.IO.Path]::GetFullPath($DistDir))
            throw "Cannot replace locked '$exePath': no same-volume temporary directory found for volume '$targetRoot' (existing build-receipt.json preserved)."
        }

        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $moveDest = Join-Path $sameVolTempDir "CoreSpec-prev-$stamp-$PID.exe"
        if (Test-Path -LiteralPath $moveDest) {
            $suffix = [Guid]::NewGuid().ToString('N').Substring(0, 6)
            $moveDest = Join-Path $sameVolTempDir "CoreSpec-prev-$stamp-$PID-$suffix.exe"
        }

        Write-Host "  Locked CoreSpec.exe in use; relocating via same-volume NTFS rename to $moveDest" -ForegroundColor Yellow
        try {
            Move-Item -LiteralPath $exePath -Destination $moveDest -Force -ErrorAction Stop
            $movedOldExePath = $moveDest
        } catch {
            if (Test-Path -LiteralPath $moveDest) {
                Remove-Item -LiteralPath $moveDest -Force -ErrorAction SilentlyContinue
            }
            throw "Failed to relocate locked '$exePath' to '$moveDest' (existing build-receipt.json preserved): $($_.Exception.Message)"
        }
    }
}

$deployedFiles = [System.Collections.Generic.List[string]]::new()
$deployedSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
$createdTmpFiles = [System.Collections.Generic.List[string]]::new()
$receiptPath = Join-Path $DistDir 'build-receipt.json'
$receiptTmp = Join-Path $DistDir "build-receipt.json.tmp-$PID"

try {
    foreach ($sf in $stagedFiles) {
        $rel = $sf.FullName.Substring($StagingDir.Length).TrimStart('\', '/')
        $dest = Join-Path $DistDir $rel
        $destParent = Split-Path -Parent $dest
        if (-not (Test-Path -LiteralPath $destParent)) {
            New-Item -ItemType Directory -Path $destParent -Force | Out-Null
        }
        $tmpDest = "$dest.tmp-$PID"
        $createdTmpFiles.Add($tmpDest)
        Copy-Item -LiteralPath $sf.FullName -Destination $tmpDest -Force -ErrorAction Stop
        Move-Item -LiteralPath $tmpDest -Destination $dest -Force -ErrorAction Stop
        [void]$createdTmpFiles.Remove($tmpDest)
        $deployedFiles.Add($dest)
        [void]$deployedSet.Add([System.IO.Path]::GetFullPath($dest))
    }

    if (-not (Test-Path -LiteralPath $exePath)) {
        throw "Expected single-file output missing after deployment: $exePath"
    }

    $exeItem = Get-Item -LiteralPath $exePath -ErrorAction Stop
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $exePath -ErrorAction Stop).Hash.ToLowerInvariant()
    $sizeBytes = $exeItem.Length
    $sizeMb = [math]::Round($sizeBytes / 1MB, 2)
    $vi = $exeItem.VersionInfo

    $receipt = @{
        artifact = 'CoreSpec.exe'
        sizeBytes = $sizeBytes
        sizeMb = $sizeMb
        sha256 = $hash
        productName = $vi.ProductName
        fileDescription = $vi.FileDescription
        companyName = $vi.CompanyName
        fileVersion = $vi.FileVersion
        builtAt = (Get-Date).ToString('o')
    } | ConvertTo-Json -Depth 4

    [System.IO.File]::WriteAllText($receiptTmp, $receipt + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $receiptTmp -Destination $receiptPath -Force -ErrorAction Stop
    [void]$deployedSet.Add([System.IO.Path]::GetFullPath($receiptPath))
} catch {
    $deployErr = $_
    if (Test-Path -LiteralPath $receiptTmp) {
        Remove-Item -LiteralPath $receiptTmp -Force -ErrorAction SilentlyContinue
    }
    foreach ($tmp in $createdTmpFiles) {
        if (Test-Path -LiteralPath $tmp) {
            Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
        }
    }
    foreach ($dep in $deployedFiles) {
        if (Test-Path -LiteralPath $dep) {
            Remove-Item -LiteralPath $dep -Force -ErrorAction SilentlyContinue
        }
    }
    if ($null -ne $movedOldExePath -and (Test-Path -LiteralPath $movedOldExePath) -and -not (Test-Path -LiteralPath $exePath)) {
        try {
            Move-Item -LiteralPath $movedOldExePath -Destination $exePath -Force -ErrorAction Stop
        } catch {
            Write-Warning "Rollback warning: failed to restore '$movedOldExePath' to '$exePath': $($_.Exception.Message)"
        }
    }
    throw "Failed to deploy staged artifact or write build-receipt.json in '$DistDir' (rollback attempted, existing build-receipt.json preserved): $($deployErr.Exception.Message)"
}

$stalePatterns = @(
    'CoreSpec*.pdb',
    'CoreSpec*.xml',
    'Microsoft.Web.WebView2.*.xml',
    'CoreSpec.exe.old',
    'CoreSpec.exe.tmp-*',
    'build-receipt.json.tmp-*'
)
$staleFiles = @(Get-ChildItem -LiteralPath $DistDir -File | Where-Object {
    $full = [System.IO.Path]::GetFullPath($_.FullName)
    if ($deployedSet.Contains($full)) { return $false }
    $name = $_.Name
    foreach ($pat in $stalePatterns) {
        if ($name -like $pat) { return $true }
    }
    return $false
})
foreach ($stale in $staleFiles) {
    try {
        Remove-Item -LiteralPath $stale.FullName -Force -ErrorAction Stop
    } catch {
        Write-Warning "Could not remove stale CoreSpec artifact '$($stale.FullName)': $($_.Exception.Message)"
    }
}

Write-Host "[4/4] Publish complete!" -ForegroundColor Green
Write-Host "  Artifact : $exePath ($sizeMb MB)"
Write-Host "  SHA-256  : $hash"
Write-Host "  FileVer  : $($vi.FileVersion)"
Write-Host "  Product  : $($vi.ProductName) v$($vi.ProductVersion)"
Write-Host "  Company  : $($vi.CompanyName)"
Write-Host "  Receipt  : $receiptPath"
