<#
.SYNOPSIS
    CoreSpec reproducible build, LixingComponents integrity verification, test, and single-file publish script.
#>
[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$SkipDesignCheck,
    [switch]$DisableTrim,
    [switch]$IncludeLite,
    [switch]$LiteOnly,
    [string]$OutDir = ""
)

$ErrorActionPreference = 'Stop'
if ($LiteOnly -and $IncludeLite) {
    $IncludeLite = $false
}
$BuildFull = -not $LiteOnly
$BuildLite = $IncludeLite -or $LiteOnly
$RepoRoot = [System.IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$BuildId = [Guid]::NewGuid().ToString('N')
$ObjDir = Join-Path $RepoRoot 'obj'
$StagingRoot = Join-Path $ObjDir 'dist-staging'
$StagingDir = Join-Path $StagingRoot $BuildId
$LiteStagingDir = Join-Path $StagingRoot ("lite-" + $BuildId)
$LiteObjDir = Join-Path $ObjDir ("lite-publish-" + $BuildId)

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

function Read-CoreSpecBundleInfo([string]$Path) {
    # Read the actual bundle, never a potentially stale file under bin/obj.
    # dotnet/runtime bundle header v6 (compatible with .NET 6 and .NET 10).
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
        return [pscustomobject]@{ Deps = $deps; Config = $conf }
    } finally { $reader.Dispose() }
}

function Get-CoreSpecVerifiedRuntime([string]$Path) {
    $project = Join-Path $RepoRoot 'src\CoreSpec.Host\CoreSpec.Host.csproj'
    $patch = ([xml][IO.File]::ReadAllText($project)).SelectSingleNode('//CoreSpecRuntimePatch').InnerText
    if (!$patch) { throw 'Expected a pinned CoreSpecRuntimePatch.' }
    $bundle = Read-CoreSpecBundleInfo $Path
    $deps = $bundle.Deps
    $conf = $bundle.Config
    foreach ($name in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App') {
        $versions = @($conf.runtimeOptions.includedFrameworks | Where-Object { $_.name -eq $name })
        $packs = @($deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like "runtimepack.$name.Runtime.win-x64/*" })
        if ($versions.Count -ne 1 -or $versions[0].version -ne $patch -or
            $packs.Count -ne 1 -or $packs[0] -ne "runtimepack.$name.Runtime.win-x64/$patch") {
            throw "Bundle runtime mismatch: expected $name $patch; got $($versions.version) / $packs"
        }
    }
    return $patch
}

function Get-CoreSpecVerifiedLiteRuntime([string]$Path) {
    $bundle = Read-CoreSpecBundleInfo $Path
    $deps = $bundle.Deps
    $conf = $bundle.Config
    $ro = $conf.runtimeOptions
    if ($null -ne $ro.includedFrameworks) {
        throw 'Lite FDD bundle must NOT contain includedFrameworks.'
    }
    $rollForward = [string]$ro.rollForward
    if ($rollForward -ne 'Minor') {
        throw "Lite FDD bundle expected rollForward=Minor; got '$rollForward'."
    }
    $desktop = @($ro.frameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' })
    if ($desktop.Count -ne 1 -or [string]$desktop[0].version -notmatch '^10\.0\.0$') {
        throw "Lite FDD bundle expected Microsoft.WindowsDesktop.App 10.0.0; got $($desktop.version)."
    }
    $embeddedPacks = @($deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'runtimepack.*' })
    if ($embeddedPacks.Count -gt 0) {
        throw "Lite FDD bundle must NOT embed runtime packs: $($embeddedPacks -join ', ')"
    }
    $allTargetsJson = ($deps.targets | ConvertTo-Json -Depth 8 -Compress)
    if ($allTargetsJson -match 'coreclr\.dll') {
        throw 'Lite FDD bundle deps.json unexpectedly references bundled coreclr.dll.'
    }
    return "FDD-net10.0 (rollForward=$rollForward)"
}

function Get-DotNetMajorVersion([string]$ExePath) {
    try {
        $lines = @(& $ExePath --version 2>$null)
        if ($LASTEXITCODE -eq 0 -and $lines.Count -gt 0 -and "$($lines[0])" -match '^(\d+)\.') {
            return [int]$Matches[1]
        }
    } catch {}
    return 0
}

function Resolve-CoreSpecDotNet {
    # Respect PowerShell Alias mocks (e.g., tests/build-transaction.ps1).
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -ne $cmd -and $cmd.CommandType -eq 'Alias') {
        return [pscustomobject]@{ Exe = 'dotnet'; Root = $null; IsAlias = $true }
    }

    $candidates = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($env:CORESPEC_DOTNET)) {
        $candidates.Add($env:CORESPEC_DOTNET.Trim())
    }
    if (-not [string]::IsNullOrWhiteSpace($env:DOTNET_ROOT)) {
        $candidates.Add((Join-Path $env:DOTNET_ROOT.Trim() 'dotnet.exe'))
    }
    $toolchainRoot = 'E:\AIAssets\Toolchains\DotNet'
    if (Test-Path -LiteralPath $toolchainRoot) {
        $dirs = @(Get-ChildItem -LiteralPath $toolchainRoot -Directory -ErrorAction SilentlyContinue | Sort-Object {
            if ($_.Name -match '^(\d+)\.(\d+)\.(\d+)') {
                [version]"$($Matches[1]).$($Matches[2]).$($Matches[3])"
            } else { [version]'0.0.0' }
        } -Descending)
        foreach ($d in $dirs) {
            $candidates.Add((Join-Path $d.FullName 'dotnet.exe'))
        }
    }
    if ($null -ne $cmd -and $cmd.CommandType -eq 'Application' -and -not [string]::IsNullOrWhiteSpace($cmd.Source)) {
        $candidates.Add($cmd.Source)
    }

    foreach ($cand in $candidates) {
        if (-not (Test-Path -LiteralPath $cand)) { continue }
        $major = Get-DotNetMajorVersion $cand
        if ($major -ge 10) {
            $root = Split-Path -Parent ([IO.Path]::GetFullPath($cand))
            return [pscustomobject]@{ Exe = [IO.Path]::GetFullPath($cand); Root = $root; IsAlias = $false }
        }
    }
    throw 'Could not locate a .NET 10+ SDK (set CORESPEC_DOTNET or install under E:\AIAssets\Toolchains\DotNet\).'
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

function Publish-CoreSpecLite([object]$DotNetInfo, [string]$Output, [string]$StageRoot, [string]$LiteObj) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $hostProject = Join-Path $RepoRoot 'src\CoreSpec.Host\CoreSpec.Host.csproj'
    $version = ([xml][IO.File]::ReadAllText($hostProject)).SelectSingleNode('//Version').InnerText
    if (!$version) { $version = '0.0.0' }
    $csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path -LiteralPath $csc)) {
        throw "Windows built-in .NET Framework 4.x csc.exe not found: $csc"
    }

    $launcherSrc = Join-Path $RepoRoot 'src\CoreSpec.LiteLauncher\Program.cs'
    $launcherManifest = Join-Path $RepoRoot 'src\CoreSpec.LiteLauncher\app.manifest'
    $iconPath = Join-Path $RepoRoot 'assets\corespec.ico'
    $stagePkg = Join-Path $StageRoot 'pkg'
    $stageApp = Join-Path $stagePkg 'app'
    [IO.Directory]::CreateDirectory($stageApp) | Out-Null
    [IO.Directory]::CreateDirectory($LiteObj) | Out-Null

    Write-Host "[Lite 1/3] Compiling zero-dependency Chinese launcher (CoreSpec.exe)..." -ForegroundColor Cyan
    $stagedLauncher = Join-Path $stagePkg 'CoreSpec.exe'
    & $csc /nologo /target:winexe /platform:x64 /optimize+ /utf8output `
        "/out:$stagedLauncher" `
        "/win32icon:$iconPath" `
        "/win32manifest:$launcherManifest" `
        /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        $launcherSrc
    if ($LASTEXITCODE -ne 0) { throw "csc.exe failed building LiteLauncher with exit code $LASTEXITCODE" }

    Write-Host "[Lite 2/3] Publishing framework-dependent single-file payload (app\CoreSpec.exe)..." -ForegroundColor Cyan
    $hostWinX64Obj = Join-Path $RepoRoot 'src\CoreSpec.Host\obj\Release\net10.0-windows\win-x64'
    if (Test-Path -LiteralPath $hostWinX64Obj) {
        Remove-Item -LiteralPath $hostWinX64Obj -Recurse -Force -ErrorAction SilentlyContinue
    }
    $hostWinX64Bin = Join-Path $RepoRoot 'src\CoreSpec.Host\bin\x64\Release\net10.0-windows\win-x64'
    if (Test-Path -LiteralPath $hostWinX64Bin) {
        Remove-Item -LiteralPath $hostWinX64Bin -Recurse -Force -ErrorAction SilentlyContinue
    }
    & $DotNetInfo.Exe publish $hostProject `
        -c Release `
        -r win-x64 `
        -p:Platform=x64 `
        -p:CoreSpecSingleFile=true `
        -p:CoreSpecFlavor=lite `
        -p:SelfContained=false `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=false `
        -p:PublishTrimmed=false `
        -o $stageApp
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (lite) failed with exit code $LASTEXITCODE" }

    $stagedPayload = Join-Path $stageApp 'CoreSpec.exe'
    if (-not (Test-Path -LiteralPath $stagedPayload)) {
        throw "Expected lite payload missing: $stagedPayload"
    }
    $extras = @(Get-ChildItem -LiteralPath $stageApp -Recurse -Force -File | Where-Object {
        $_.FullName -ne $stagedPayload -and $_.Extension -notin '.pdb', '.xml'
    })
    if ($extras.Count -gt 0) {
        throw "Unexpected sidecar(s) in lite payload: $($extras.FullName -join ', ')"
    }
    Get-ChildItem -LiteralPath $stageApp -Force -File | Where-Object { $_.Extension -in '.pdb', '.xml' } | Remove-Item -Force

    $liteRuntime = Get-CoreSpecVerifiedLiteRuntime $stagedPayload

    Write-Host "[Lite 3/3] Staging dist\CoreSpec-lite, zip archive and lite-receipt.json..." -ForegroundColor Cyan
    $liteZipName = "CoreSpec-v$version-win-x64-lite.zip"
    $stageZip = Join-Path $StageRoot $liteZipName
    [IO.Compression.ZipFile]::CreateFromDirectory($stagePkg, $stageZip, [IO.Compression.CompressionLevel]::Optimal, $false)

    $destLiteDir = Join-Path $Output 'CoreSpec-lite'
    $destZip = Join-Path $Output $liteZipName
    $destReceipt = Join-Path $Output 'lite-receipt.json'
    $tmpDir = "$destLiteDir.tmp-$BuildId"
    $bakDir = "$destLiteDir.bak-$BuildId"
    if (Test-Path -LiteralPath $tmpDir) { [IO.Directory]::Delete($tmpDir, $true) }
    if (Test-Path -LiteralPath $bakDir) { [IO.Directory]::Delete($bakDir, $true) }
    [IO.Directory]::CreateDirectory((Join-Path $tmpDir 'app')) | Out-Null
    [IO.File]::Copy($stagedLauncher, (Join-Path $tmpDir 'CoreSpec.exe'), $false)
    [IO.File]::Copy($stagedPayload, (Join-Path $tmpDir 'app\CoreSpec.exe'), $false)
    if (Test-Path -LiteralPath $destLiteDir) {
        [IO.Directory]::Move($destLiteDir, $bakDir)
    }
    try {
        [IO.Directory]::Move($tmpDir, $destLiteDir)
        if (Test-Path -LiteralPath $bakDir) { [IO.Directory]::Delete($bakDir, $true) }
    } catch {
        if ((Test-Path -LiteralPath $bakDir) -and -not (Test-Path -LiteralPath $destLiteDir)) {
            [IO.Directory]::Move($bakDir, $destLiteDir)
        }
        throw
    }

    $tmpZip = "$destZip.tmp-$BuildId"
    [IO.File]::Copy($stageZip, $tmpZip, $true)
    if (Test-Path -LiteralPath $destZip) {
        [IO.File]::Replace($tmpZip, $destZip, "$destZip.bak-$BuildId")
        try { [IO.File]::Delete("$destZip.bak-$BuildId") } catch {}
    } else {
        [IO.File]::Move($tmpZip, $destZip)
    }

    $launcherItem = Get-Item -LiteralPath (Join-Path $destLiteDir 'CoreSpec.exe')
    $payloadItem = Get-Item -LiteralPath (Join-Path $destLiteDir 'app\CoreSpec.exe')
    $zipItem = Get-Item -LiteralPath $destZip
    $receiptObj = [ordered]@{
        flavor = 'lite-fdd'
        version = $version
        runtime = $liteRuntime
        launcher = [ordered]@{
            path = 'CoreSpec-lite\CoreSpec.exe'
            sizeBytes = $launcherItem.Length
            sha256 = Get-CoreSpecHash $launcherItem.FullName
        }
        payload = [ordered]@{
            path = 'CoreSpec-lite\app\CoreSpec.exe'
            sizeBytes = $payloadItem.Length
            sizeMb = [math]::Round($payloadItem.Length / 1MB, 2)
            sha256 = Get-CoreSpecHash $payloadItem.FullName
        }
        zip = [ordered]@{
            artifact = $liteZipName
            sizeBytes = $zipItem.Length
            sizeMb = [math]::Round($zipItem.Length / 1MB, 2)
            sha256 = Get-CoreSpecHash $zipItem.FullName
        }
        builtAt = (Get-Date).ToString('o')
    }
    $receiptJson = ($receiptObj | ConvertTo-Json -Depth 5) + [Environment]::NewLine
    [IO.File]::WriteAllText($destReceipt, $receiptJson, [Text.UTF8Encoding]::new($false))

    Write-Host "[Lite] Complete!" -ForegroundColor Green
    Write-Host "  Folder   : $destLiteDir"
    Write-Host "  Launcher : $($launcherItem.Length) bytes (SHA-256 $($receiptObj.launcher.sha256))"
    Write-Host "  Payload  : $($receiptObj.payload.sizeMb) MB ($($payloadItem.Length) bytes, SHA-256 $($receiptObj.payload.sha256))"
    Write-Host "  Zip      : $destZip ($($receiptObj.zip.sizeMb) MB, SHA-256 $($receiptObj.zip.sha256))"
    Write-Host "  Receipt  : $destReceipt"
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

$dotnetInfo = Resolve-CoreSpecDotNet
$origDotnetRoot = $env:DOTNET_ROOT
$origMultilevel = $env:DOTNET_MULTILEVEL_LOOKUP

# Projects share bin/obj even with different -OutDir values. Other checkouts may
# target this output directory too, so protect both resources for the entire build.
[IO.Directory]::CreateDirectory($ObjDir) | Out-Null
[IO.Directory]::CreateDirectory($DistDir) | Out-Null
$repoLock = Open-CoreSpecBuildLock $ObjDir
$outputLock = $null
$createdStage = $false
$createdLiteStage = $false
try {
    if (-not $dotnetInfo.IsAlias -and -not [string]::IsNullOrEmpty($dotnetInfo.Root)) {
        $env:DOTNET_ROOT = $dotnetInfo.Root
        $env:DOTNET_MULTILEVEL_LOOKUP = '0'
        Write-Host "  SDK      : $($dotnetInfo.Exe)" -ForegroundColor DarkGray
    }

    $outputLock = Open-CoreSpecBuildLock $DistDir
    if ($BuildFull) {
        [IO.Directory]::CreateDirectory($StagingDir) | Out-Null
        $createdStage = $true
    }

    if (-not $SkipTests) {
        Write-Host "[2/4] Running CoreSpec automated unit & isolated control tests..." -ForegroundColor Cyan
        & $dotnetInfo.Exe test (Join-Path $RepoRoot 'tests\CoreSpec.Tests\CoreSpec.Tests.csproj') -p:Platform=x64 -v minimal
        if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
    }

    if ($BuildFull) {
        Write-Host "[3/4] Publishing self-contained single-file CoreSpec.exe (win-x64, Release) to staging..." -ForegroundColor Cyan
        & $dotnetInfo.Exe publish (Join-Path $RepoRoot 'src\CoreSpec.Host\CoreSpec.Host.csproj') `
            -c Release `
            -r win-x64 `
            -p:Platform=x64 `
            -p:CoreSpecSingleFile=true `
            -p:CoreSpecFlavor=full `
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
    }

    if ($BuildLite) {
        [IO.Directory]::CreateDirectory($LiteStagingDir) | Out-Null
        $createdLiteStage = $true
        Publish-CoreSpecLite $dotnetInfo $DistDir $LiteStagingDir $LiteObjDir
    }
} finally {
    if ($createdStage) {
        try { [IO.Directory]::Delete($StagingDir, $true) }
        catch { Write-Warning "Retained private staging directory '$StagingDir': $_" }
    }
    if ($createdLiteStage) {
        try { [IO.Directory]::Delete($LiteStagingDir, $true) }
        catch { Write-Warning "Retained private lite staging directory '$LiteStagingDir': $_" }
    }
    if (Test-Path -LiteralPath $LiteObjDir) {
        try { [IO.Directory]::Delete($LiteObjDir, $true) }
        catch { Write-Warning "Retained private lite obj directory '$LiteObjDir': $_" }
    }
    if (-not $dotnetInfo.IsAlias) {
        if ($null -eq $origDotnetRoot) { Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue } else { $env:DOTNET_ROOT = $origDotnetRoot }
        if ($null -eq $origMultilevel) { Remove-Item Env:DOTNET_MULTILEVEL_LOOKUP -ErrorAction SilentlyContinue } else { $env:DOTNET_MULTILEVEL_LOOKUP = $origMultilevel }
    }
    if ($null -ne $outputLock) { $outputLock.Dispose() }
    $repoLock.Dispose()
}
