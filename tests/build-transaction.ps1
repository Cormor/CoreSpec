<#
    Run in Windows PowerShell. Only copies FixtureExe, never starts it.
    All writes are confined to a unique child of an existing task workspace.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Workspace,
    [Parameter(Mandatory)][string]$FixtureExe
)
$ErrorActionPreference = 'Stop'
$fixture = (Get-Item -LiteralPath $FixtureExe).FullName
$root = Join-Path (Get-Item -LiteralPath $Workspace).FullName ("build-test-" + [Guid]::NewGuid().ToString('N'))
$scripts = Join-Path $root 'scripts'
$out = Join-Path $root 'output with spaces'
$build = Join-Path $scripts 'build.ps1'
$target = Join-Path $out 'CoreSpec.exe'
$receipt = Join-Path $out 'build-receipt.json'
$fixtureHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $fixture).Hash
$mock = @{ extra = $false; calls = 0; previousStage = '' }

function Invoke-CoreSpecFixturePublish {
    if ($args[0] -ne 'publish' -or $args[-2] -ne '-o') { throw 'Unexpected invocation' }
    $stage = $args[-1]
    if ($stage -eq $mock.previousStage) { throw 'Staging path was reused' }
    $mock.previousStage = $stage
    $mock.calls++
    [IO.File]::Copy($fixture, (Join-Path $stage 'CoreSpec.exe'))
    if ($mock.extra) { [IO.File]::WriteAllText((Join-Path $stage 'extra.dll'), 'unexpected') }
    Set-Variable -Name LASTEXITCODE -Value 0 -Scope 1
}
Set-Alias -Name dotnet -Value Invoke-CoreSpecFixturePublish -Scope Script

function Invoke-CoreSpecBuildCase([bool]$ShouldFail) {
    try {
        & $build -SkipTests -SkipDesignCheck -OutDir $out
    } catch {
        if (!$ShouldFail) { throw }
        return
    }
    if ($ShouldFail) { throw 'Build succeeded despite injected failure' }
}

function Assert-CoreSpecOldPair {
    if ([IO.File]::ReadAllText($target) -cne 'old exe' -or
        [IO.File]::ReadAllText($receipt) -cne 'old receipt') {
        throw 'Old output pair was not preserved'
    }
}

New-Item -ItemType Directory -Path $root | Out-Null
try {
    [IO.Directory]::CreateDirectory($scripts) | Out-Null
    [IO.Directory]::CreateDirectory($out) | Out-Null
    [IO.File]::Copy((Join-Path $PSScriptRoot '..\scripts\build.ps1'), $build)
    $project = Join-Path $root 'src\CoreSpec.Host\CoreSpec.Host.csproj'
    [IO.Directory]::CreateDirectory((Split-Path -Parent $project)) | Out-Null
    [IO.File]::Copy((Join-Path $PSScriptRoot '..\src\CoreSpec.Host\CoreSpec.Host.csproj'), $project)
    $sentinels = 'CoreSpec.exe.old', 'CoreSpec.notes.xml', 'CoreSpec.exe.tmp-other', 'build-receipt.json.tmp-other'
    foreach ($name in $sentinels) { [IO.File]::WriteAllText((Join-Path $out $name), 'untouched') }
    Invoke-CoreSpecBuildCase $false
    [IO.File]::WriteAllText($target, 'old exe')
    [IO.File]::WriteAllText($receipt, 'old receipt')

    # Simulate other checkouts writing to the same destination and concurrent repo builds.
    foreach ($path in @((Join-Path $out '.corespec-build.lock'), (Join-Path $root 'obj\.corespec-build.lock'))) {
        $before = $mock.calls
        [IO.File]::WriteAllText($path, 'other build')
        Invoke-CoreSpecBuildCase $true
        if ($mock.calls -ne $before -or [IO.File]::ReadAllText($path) -cne 'other build') {
            throw 'Concurrent writer was not excluded'
        }
        [IO.File]::Delete($path)
        Assert-CoreSpecOldPair
    }

    $mock.extra = $true
    Invoke-CoreSpecBuildCase $true
    Assert-CoreSpecOldPair
    $mock.extra = $false
    $source = [IO.File]::ReadAllText($project)
    [IO.File]::WriteAllText($project, ($source -replace '<CoreSpecRuntimePatch>[^<]+<', '<CoreSpecRuntimePatch>0.0.0<'))
    Invoke-CoreSpecBuildCase $true
    Assert-CoreSpecOldPair
    [IO.File]::WriteAllText($project, $source)
    # Denying delete on the receipt forces rollback AFTER the new EXE has been installed.
    foreach ($path in @($target, $receipt)) {
        $lock = [IO.File]::Open($path, 'Open', 'Read', 'Read')
        try { Invoke-CoreSpecBuildCase $true } finally { $lock.Dispose() }
        Assert-CoreSpecOldPair
    }
    Invoke-CoreSpecBuildCase $false
    $published = [IO.File]::ReadAllText($receipt) | ConvertFrom-Json
    if ($published.sha256 -ne $fixtureHash -or
        (Get-FileHash -Algorithm SHA256 -LiteralPath $target).Hash -ne $fixtureHash) {
        throw 'Final EXE and receipt disagree'
    }
    foreach ($name in $sentinels) {
        if ([IO.File]::ReadAllText((Join-Path $out $name)) -cne 'untouched') { throw "Modified: $name" }
    }
    if (@(Get-ChildItem -Force -LiteralPath $out).Count -ne ($sentinels.Count + 2) -or
        @(Get-ChildItem -Force -LiteralPath (Join-Path $root 'obj\dist-staging')).Count -ne 0) {
        throw 'Unexpected leftover files'
    }
    Write-Host 'PASS: fresh publish, both locks, extra file, EXE/receipt contention, rollback, receipt and sentinels.'
} finally {
    [IO.Directory]::Delete($root, $true)
}
