<#
.SYNOPSIS
    CoreSpec reproducible build, LixingComponents integrity verification, test, and single-file publish script.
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
$BuildId = [Guid]::NewGuid().ToString('N')
$ObjDir = Join-Path $RepoRoot 'obj'
$StagingRoot = Join-Path $ObjDir 'dist-staging'
$StagingDir = Join-Path $StagingRoot $BuildId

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
$stagingPrefix = $StagingRoot.TrimEnd('\', '/') + '\'
if ($distPrefix.Equals($stagingPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
    $distPrefix.StartsWith($stagingPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
    $stagingPrefix.StartsWith($distPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "OutDir '$DistDir' must not equal, be inside, or contain staging directory '$StagingDir'."
}

function Open-CoreSpecBuildLock([string]$Directory) {
    # Never truncate an existing file. DeleteOnClose releases the lock even on process exit.
    $path = Join-Path $Directory '.corespec-build.lock'
    return [IO.FileStream]::new($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write,
        [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)
}

function Get-CoreSpecHash([string]$Path) {
    return (Get-FileHash -Algorithm SHA256 -LiteralPath $Path -ErrorAction Stop).Hash.ToLowerInvariant()
}

function Read-CoreSpecBundleJson([IO.BinaryReader]$Reader, [long]$Offset, [long]$Size) {
    if ($Offset -le 0 -or $Size -le 0 -or $Size -gt [int]::MaxValue -or $Offset -gt $Reader.BaseStream.Length - $Size) {
        throw 'Invalid embedded runtime metadata location.'
    }
    $Reader.BaseStream.Position = $Offset
    return ([Text.Encoding]::UTF8.GetString($Reader.ReadBytes($Size)) | ConvertFrom-Json)
}

function Get-CoreSpecVerifiedRuntime([string]$Path) {
    # Read the actual bundle, never a potentially stale file under bin/obj.
    # dotnet/runtime v6.0.36: AppHost/HostWriter.cs (IsBundle) and bundle/header.h.
    $project = Join-Path $RepoRoot 'src\CoreSpec.Host\CoreSpec.Host.csproj'
    $patch = ([xml][IO.File]::ReadAllText($project)).SelectSingleNode('//CoreSpecRuntimePatch').InnerText
    if (!$patch) { throw 'Expected a pinned CoreSpecRuntimePatch.' }
    $latin1 = [Text.Encoding]::GetEncoding(28591)
    $marker = $latin1.GetString([Convert]::FromBase64String('ixICuWphIDhye5MCFNegMhP1uebvrjMY7jstziSzaq4='))
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($Path))
    try {
        $stream = $reader.BaseStream
        do {
            $start = $stream.Position
            $chunk = $latin1.GetString($reader.ReadBytes(1MB))
            $index = $chunk.IndexOf($marker, [StringComparison]::Ordinal)
            if ($index -ge 0) { break }
            if ($stream.Position -eq $stream.Length) { throw 'Missing .NET single-file signature.' }
            $stream.Position -= $marker.Length - 1
        } while ($true)
        $stream.Position = $start + $index - 8
        $stream.Position = $reader.ReadInt64()
        if ($reader.ReadUInt32() -ne 6) { throw 'Unexpected .NET bundle format.' }
        $stream.Position += 8 # minor version and file count
        $null = $reader.ReadString() # bundle ID
        $depsOffset = $reader.ReadInt64()
        $depsSize = $reader.ReadInt64()
        $configOffset = $reader.ReadInt64()
        $configSize = $reader.ReadInt64()
        $deps = Read-CoreSpecBundleJson $reader $depsOffset $depsSize
        $conf = Read-CoreSpecBundleJson $reader $configOffset $configSize
        foreach ($name in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App') {
            $versions = @($conf.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq $name })
            $packs = @($deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like "runtimepack.$name.Runtime.win-x64/*" })
            if ($versions.Count -ne 1 -or $versions[0].version -ne $patch -or
                $packs.Count -ne 1 -or $packs[0] -ne "runtimepack.$name.Runtime.win-x64/$patch") {
                throw "Bundle runtime mismatch: expected $name $patch; got $($versions.version) / $packs"
            }
        }
        return $patch
    } finally { $reader.Dispose() }
}

function Publish-CoreSpecPair([string]$Source, [string]$Output) {
    # Stage on the destination volume. Only these two exact names are ever replaced.
    $files = foreach ($name in @('CoreSpec.exe', 'build-receipt.json')) {
        $dest = Join-Path $Output $name
        if (Test-Path -LiteralPath $dest) {
            $item = Get-Item -Force -LiteralPath $dest
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Not a regular output file: $dest"
            }
        }
        [pscustomobject]@{
            Path = $dest
            New = "$dest.tmp-$BuildId"
            Backup = "$dest.bak-$BuildId"
            Existed = [IO.File]::Exists($dest)
            Installed = $false
        }
    }
    $exe, $receipt = $files
    $hash = Get-CoreSpecHash $Source
    $info = Get-Item -LiteralPath $Source
    $vi = $info.VersionInfo
    if ($info.Length -le 0 -or $vi.ProductName -notlike '*CoreSpec*' -or !$vi.FileVersion) {
        throw "Expected a versioned CoreSpec executable: $Source"
    }
    $metadata = [ordered]@{
        artifact = 'CoreSpec.exe'
        sizeBytes = $info.Length
        sizeMb = [math]::Round($info.Length / 1MB, 2)
        sha256 = $hash
        productName = $vi.ProductName
        fileDescription = $vi.FileDescription
        companyName = $vi.CompanyName
        fileVersion = $vi.FileVersion
        runtimePatch = Get-CoreSpecVerifiedRuntime $Source
        builtAt = (Get-Date).ToString('o')
    }
    try {
        [IO.File]::Copy($Source, $exe.New, $false)
        if ((Get-CoreSpecHash $exe.New) -ne $hash) { throw 'Staged executable hash mismatch.' }
        $json = ($metadata | ConvertTo-Json -Depth 4) + [Environment]::NewLine
        [IO.File]::WriteAllText($receipt.New, $json, [Text.UTF8Encoding]::new($false))
        foreach ($file in $files) {
            if ($file.Existed) {
                [IO.File]::Replace($file.New, $file.Path, $file.Backup)
            } else {
                [IO.File]::Move($file.New, $file.Path)
            }
            $file.Installed = $true
        }
        if ([IO.File]::ReadAllText($receipt.Path) -cne $json -or (Get-CoreSpecHash $exe.Path) -ne $hash) {
            throw 'Published receipt or executable does not match the verified candidate.'
        }
    } catch {
        $cause = $_
        foreach ($file in @($receipt, $exe)) {
            try {
                # ReplaceFile may create the backup even when its final rename fails.
                if ([IO.File]::Exists($file.Backup)) {
                    if ([IO.File]::Exists($file.Path)) {
                        [IO.File]::Replace($file.Backup, $file.Path, "$($file.New).failed")
                    } else {
                        [IO.File]::Move($file.Backup, $file.Path)
                    }
                } elseif ($file.Installed -and !$file.Existed) {
                    [IO.File]::Delete($file.Path)
                }
            } catch {
                Write-Warning "Restore failed for '$($file.Path)'; preserve '$($file.Backup)': $_"
            }
        }
        throw $cause
    } finally {
        foreach ($file in $files) {
            foreach ($path in @($file.New, "$($file.New).failed")) {
                try { [IO.File]::Delete($path) } catch { Write-Warning "Retained '$path': $_" }
            }
        }
    }
    # Backups are removed only after BOTH final files have been verified.
    foreach ($file in $files) {
        try { [IO.File]::Delete($file.Backup) } catch { Write-Warning "Retained '$($file.Backup)': $_" }
    }
    Write-Host "[4/4] Publish complete!" -ForegroundColor Green
    Write-Host "  Artifact : $($exe.Path) ($($metadata.sizeMb) MB)"
    Write-Host "  SHA-256  : $hash"
    Write-Host "  FileVer  : $($vi.FileVersion)"
    Write-Host "  Product  : $($vi.ProductName) v$($vi.ProductVersion)"
    Write-Host "  Company  : $($vi.CompanyName)"
    Write-Host "  Receipt  : $($receipt.Path)"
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

# Projects share bin/obj even with different -OutDir values. Other checkouts may
# target this output directory too, so protect both resources for the entire build.
[IO.Directory]::CreateDirectory($ObjDir) | Out-Null
[IO.Directory]::CreateDirectory($DistDir) | Out-Null
$repoLock = Open-CoreSpecBuildLock $ObjDir
$outputLock = $null
$createdStage = $false
try {
    $outputLock = Open-CoreSpecBuildLock $DistDir
    [IO.Directory]::CreateDirectory($StagingDir) | Out-Null
    $createdStage = $true

    if (-not $SkipTests) {
        Write-Host "[2/4] Running CoreSpec automated unit & isolated control tests..." -ForegroundColor Cyan
        & dotnet test (Join-Path $RepoRoot 'tests\CoreSpec.Tests\CoreSpec.Tests.csproj') -p:Platform=x64 -v minimal
        if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
    }

    Write-Host "[3/4] Publishing self-contained single-file CoreSpec.exe (win-x64, Release) to staging..." -ForegroundColor Cyan
    & dotnet publish (Join-Path $RepoRoot 'src\CoreSpec.Host\CoreSpec.Host.csproj') `
        -c Release `
        -r win-x64 `
        -p:Platform=x64 `
        -p:CoreSpecSingleFile=true `
        -p:SelfContained=true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:CoreSpecDisableTrim=$($DisableTrim.IsPresent) `
        -o $StagingDir

    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

    $stagedExe = Join-Path $StagingDir 'CoreSpec.exe'
    if (-not (Test-Path -LiteralPath $stagedExe)) {
        throw "Expected single-file output missing in staging: $stagedExe"
    }

    $extras = @(Get-ChildItem -LiteralPath $StagingDir -Recurse -Force -File | Where-Object {
        $_.FullName -ne $stagedExe -and $_.Extension -notin '.pdb', '.xml'
    })
    if ($extras.Count -gt 0) {
        throw "Unexpected sidecar(s) in single-file publish: $($extras.FullName -join ', ')"
    }
    Publish-CoreSpecPair $stagedExe $DistDir
} finally {
    if ($createdStage) {
        try { [IO.Directory]::Delete($StagingDir, $true) }
        catch { Write-Warning "Retained private staging directory '$StagingDir': $_" }
    }
    if ($null -ne $outputLock) { $outputLock.Dispose() }
    $repoLock.Dispose()
}
