<#
.SYNOPSIS
    Builds the portable release into release\: FlowiseTrace-win-x64.exe (self-contained, single file), the
    third-party notices and SHA256SUMS.txt.

.DESCRIPTION
    1. Removes Release intermediates (clean build).
    2. Runs the automated test suite (Release configuration) unless -SkipTests is given.
    3. Publishes src\FlowiseTrace.App without debug symbols into artifacts\publish.
    4. Verifies that the publish folder contains only FlowiseTrace.exe.
    5. Copies it to release\FlowiseTrace-win-x64.exe, copies THIRD-PARTY-NOTICES.txt and writes SHA256SUMS.txt.

    The SDK is pinned by global.json and package versions by Directory.Packages.props. Builds are deterministic
    (Deterministic + ContinuousIntegrationBuild), so the same sources and SDK produce the same EXE.
    Nothing is downloaded except NuGet packages during restore; no data is sent anywhere.

.EXAMPLE
    pwsh -File scripts\build-release.ps1
#>
[CmdletBinding()]
param(
    [switch]$SkipTests
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\FlowiseTrace.App\FlowiseTrace.App.csproj'
$tests = Join-Path $root 'tests\FlowiseTrace.Tests\FlowiseTrace.Tests.csproj'
$publishDir = Join-Path $root 'artifacts\publish'
$releaseDir = Join-Path $root 'release'
$exeName = 'FlowiseTrace.exe'
$assetName = 'FlowiseTrace-win-x64.exe'
$noticesName = 'THIRD-PARTY-NOTICES.txt'

function Invoke-Dotnet {
    param([Parameter(Mandatory)][string[]]$Arguments)
    Write-Host "> dotnet $($Arguments -join ' ')" -ForegroundColor DarkGray
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

Push-Location $root
try {
    Write-Host "SDK: $(& dotnet --version)"

    # Clean Release build: stale intermediates built with other properties must not end up in the EXE.
    $intermediates = foreach ($name in 'src\FlowiseTrace.App', 'src\FlowiseTrace.Core', 'tests\FlowiseTrace.Tests') {
        Join-Path $root "$name\bin\Release"
        Join-Path $root "$name\obj\Release"
    }
    foreach ($path in @($intermediates) + $publishDir + $releaseDir) {
        if (Test-Path $path) {
            Remove-Item $path -Recurse -Force
        }
    }

    # Tests and publish use identical build properties, so the Core assembly the tests run against is byte-identical
    # to the one bundled into the EXE.
    $buildProperties = @('-c', 'Release', '-p:DebugType=none', '-p:DebugSymbols=false', '-p:ContinuousIntegrationBuild=true')

    if (-not $SkipTests) {
        Invoke-Dotnet (@('run', '--project', $tests) + $buildProperties)
    }

    Invoke-Dotnet (@('publish', $project, '-o', $publishDir, '-nologo') + $buildProperties)

    $published = @(Get-ChildItem $publishDir -File)
    $unexpected = @($published | Where-Object { $_.Name -ne $exeName })
    if ($unexpected.Count -gt 0) {
        throw "Unexpected files in the publish output: $($unexpected.Name -join ', ')"
    }

    $source = Join-Path $publishDir $exeName
    if (-not (Test-Path $source)) {
        throw "$exeName was not produced."
    }

    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
    $target = Join-Path $releaseDir $assetName
    Copy-Item $source $target
    Copy-Item (Join-Path $root $noticesName) (Join-Path $releaseDir $noticesName)

    # sha256sum-compatible list (LF line endings): sha256sum -c SHA256SUMS.txt
    $sums = foreach ($name in $assetName, $noticesName) {
        $hash = (Get-FileHash (Join-Path $releaseDir $name) -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash *$name"
    }
    [IO.File]::WriteAllText((Join-Path $releaseDir 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), [Text.Encoding]::ASCII)

    $item = Get-Item $target
    Write-Host ''
    Write-Host "Release:  $releaseDir"
    Write-Host "Version:  $($item.VersionInfo.ProductVersion)"
    Write-Host ("Size:     {0:N0} bytes ({1:N1} MB)" -f $item.Length, ($item.Length / 1MB))
    $sums | ForEach-Object { Write-Host "SHA-256:  $_" }
}
finally {
    Pop-Location
}
