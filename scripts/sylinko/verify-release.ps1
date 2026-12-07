[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ArtifactsDirectory,
    [string[]]$Packages = @('Avalonia', 'Avalonia.Native', 'Avalonia.Win32'),
    [switch]$WriteProvenance,
    [switch]$ForPublication,
    [switch]$SkipProvenance
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
[xml]$release = Get-Content (Join-Path $repoRoot 'build/SylinkoRelease.props') -Raw
$identity = $release.Project.PropertyGroup
$version = $identity.SylinkoPackageVersion
$assemblyVersion = "$($identity.SylinkoUpstreamVersion).0"
$upstreamVersion = ([xml](Get-Content (Join-Path $repoRoot 'build/SharedVersion.props') -Raw)).Project.PropertyGroup.Version
if ($upstreamVersion -ne $identity.SylinkoUpstreamVersion -or $version -notmatch ('^' + [regex]::Escape($upstreamVersion) + '\.999-sylinko\.[1-9][0-9]*$')) {
    throw 'Release identity must match the upstream baseline and use .999-sylinko.REVISION with a positive revision.'
}
Add-Type -AssemblyName System.Reflection.Metadata
$sourceCommit = (& git -C $repoRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot determine source commit.' }
& git -C $repoRoot merge-base --is-ancestor $identity.SylinkoUpstreamCommit HEAD
if ($LASTEXITCODE -ne 0) { throw 'Source does not contain the selected upstream baseline.' }
$sourceCommits = [Collections.Generic.HashSet[string]]::new()
$packageFilter = if ($WriteProvenance) { "*.$version.nupkg" } else { '*.nupkg' }
$actualPackages = @(Get-ChildItem $ArtifactsDirectory -Filter $packageFilter | ForEach-Object { $_.Name })
$expectedPackages = @($Packages | ForEach-Object { "$_.${version}.nupkg" })
if (Compare-Object $expectedPackages $actualPackages) { throw 'The artifact directory must contain exactly the selected release packages.' }
foreach ($id in $Packages) {
    $path = Join-Path $ArtifactsDirectory "$id.$version.nupkg"
    if (!(Test-Path (Join-Path $ArtifactsDirectory "$id.$version.snupkg"))) { throw "Missing symbols: $id" }
    $zip = [IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($path))
    try {
        $entry = $zip.GetEntry("$id.nuspec")
        if ($null -eq $entry) { throw "Missing nuspec: $id" }
        $stream = $entry.Open()
        try { $doc = [Xml.Linq.XDocument]::Load($stream) } finally { $stream.Dispose() }
        $ns = $doc.Root.Name.Namespace
        $metadata = $doc.Root.Element($ns + 'metadata')
        if ($metadata.Element($ns + 'id').Value -ne $id -or $metadata.Element($ns + 'version').Value -ne $version) {
            throw "Wrong package identity: $path"
        }
        $deps = @($metadata.Descendants($ns + 'dependency'))
        $expectedDeps = switch ($id) {
            'Avalonia' { @('Avalonia.BuildServices', 'Avalonia.Remote.Protocol', 'MicroCom.Runtime') }
            'Avalonia.Native' { @('Avalonia') }
            'Avalonia.Win32' { @('Avalonia', 'Avalonia.Angle.Windows.Natives') }
            default { throw "Unknown release package: $id" }
        }
        $actualDeps = @($deps | ForEach-Object { $_.Attribute('id').Value } | Sort-Object -Unique)
        if (Compare-Object $expectedDeps $actualDeps) { throw "Unexpected dependencies in $id" }
        foreach ($dep in $deps) {
            $dependencyId = $dep.Attribute('id').Value
            if ($dependencyId -eq 'Avalonia' -and $dep.Attribute('version').Value -ne $version) {
                throw "$id must depend on the matching fork revision."
            }
            if ($dependencyId -eq 'Avalonia.Remote.Protocol' -and $dep.Attribute('version').Value -ne $upstreamVersion) {
                throw 'Remote.Protocol must remain on the official baseline.'
            }
        }
        $assemblies = switch ($id) {
            'Avalonia' { @('Avalonia.Base', 'Avalonia.Controls') }
            'Avalonia.Native' { @('Avalonia.Native') }
            'Avalonia.Win32' { @('Avalonia.Win32', 'Avalonia.Win32.Automation') }
        }
        foreach ($tfm in @('net8.0', 'net10.0')) {
            foreach ($assembly in $assemblies) {
                $prefixes = if ($id -eq 'Avalonia.Native') { @('lib') } else { @('lib', 'ref') }
                foreach ($prefix in $prefixes) {
                    $entry = $zip.GetEntry("$prefix/$tfm/$assembly.dll")
                    if ($null -eq $entry) { throw "Missing $prefix/$tfm/$assembly.dll" }
                    $memory = [IO.MemoryStream]::new()
                    $stream = $entry.Open()
                    try { $stream.CopyTo($memory) } finally { $stream.Dispose() }
                    $memory.Position = 0
                    $pe = [Reflection.PortableExecutable.PEReader]::new($memory)
                    try {
                        $reader = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
                        if ($reader.GetAssemblyDefinition().Version.ToString() -ne $assemblyVersion) { throw "Wrong assembly identity: $($entry.FullName)" }
                        foreach ($reference in $reader.AssemblyReferences) {
                            $name = $reader.GetString($reader.GetAssemblyReference($reference).Name)
                            if ($name.StartsWith('Everywhere.') -or $name.StartsWith('MonoMod.') -or $name.StartsWith('Vortice.')) {
                                throw "Application/patch dependency $name in $($entry.FullName)"
                            }
                        }
                        if ($assembly -eq 'Avalonia.Win32') {
                            $types = @($reader.TypeDefinitions | ForEach-Object { $t = $reader.GetTypeDefinition($_); $reader.GetString($t.Namespace) + '.' + $reader.GetString($t.Name) })
                            foreach ($type in @('IWindowCompositionFeature', 'IWindowCompositionRenderer', 'IWindowInputFeature')) {
                                if ("Avalonia.Win32.Interop.$type" -notin $types) { throw "Missing platform contract $type in $($entry.FullName)" }
                            }
                        }
                    } finally { $pe.Dispose(); $memory.Dispose() }
                }
            }
        }
        if ($id -eq 'Avalonia.Native' -and $null -eq $zip.GetEntry('runtimes/osx/native/libAvaloniaNative.dylib')) {
            throw 'Native package is missing its matching dylib.'
        }
    } finally { $zip.Dispose() }

    if ($SkipProvenance) {
        Write-Host "Verified existing release package $id $version"
        continue
    }
    $provenancePath = Join-Path $ArtifactsDirectory "$id.$version.provenance.json"
    if ($WriteProvenance) {
        $isDirty = [bool](& git -C $repoRoot status --porcelain --untracked-files=all)
        [ordered]@{
            package = $id; version = $version; assemblyVersion = $assemblyVersion
            sourceRepository = 'Sylinko/Avalonia'; sourceCommit = $sourceCommit
            upstreamCommit = $identity.SylinkoUpstreamCommit; isWorkingTreeDirty = $isDirty
            macOSDeploymentTarget = if ($id -eq 'Avalonia.Native') { $identity.SylinkoMacOSDeploymentTarget } else { $null }
        } | ConvertTo-Json | Set-Content $provenancePath -Encoding utf8NoBOM
    }
    $provenance = Get-Content $provenancePath -Raw | ConvertFrom-Json
    if ($provenance.package -ne $id -or $provenance.version -ne $version -or $provenance.upstreamCommit -ne $identity.SylinkoUpstreamCommit) {
        throw "Mismatched provenance: $id"
    }
    if ($ForPublication -and ($provenance.isWorkingTreeDirty -or $provenance.sourceCommit -ne $sourceCommit)) { throw "Cannot publish a dirty build: $id" }
    [void]$sourceCommits.Add($provenance.sourceCommit)
    Write-Host "Verified $id $version"
}
if (-not $SkipProvenance -and $sourceCommits.Count -ne 1) { throw 'All packages must come from the same source commit.' }
