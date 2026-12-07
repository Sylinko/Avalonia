[CmdletBinding()]
param([switch]$SkipTests)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
Push-Location $repoRoot
try {
    if (-not $SkipTests) {
        & dotnet run --project tests/Avalonia.IntegrationTests.Win32/Avalonia.IntegrationTests.Win32.csproj -c Release -- --filter-class '*CustomWindowFeatureTests' --no-progress
        if ($LASTEXITCODE -ne 0) { throw 'Windows platform contract tests failed.' }
    }
    & dotnet run --project nukebuild/_build.csproj -- PackSylinkoWin32 --configuration Release
    if ($LASTEXITCODE -ne 0) { throw 'PackSylinkoWin32 failed.' }
    & "$PSScriptRoot/verify-release.ps1" -ArtifactsDirectory artifacts/sylinko-win32 -Packages Avalonia.Win32 -WriteProvenance
} finally { Pop-Location }
