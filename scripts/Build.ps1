<#
.SYNOPSIS
Builds, packages and optionally installs Rupture.
.DESCRIPTION
Name, version and SPT label are read from Directory.Build.props through MSBuild. Builds the solution and the native
PhysX bridge, validates the shader bundles and the exact payload, zips it to
artifacts/release/Rupture-<version>-<SptLabel>-<treehash12>.zip and writes <zip>.receipt.json. Nothing is installed
unless -Install is given.
-Install refuses while EscapeFromTarkov runs, overwrites the payload files in BepInEx/plugins/rupture in place (no
backup, nothing deleted) and writes artifacts/install-receipt.json.
.PARAMETER SptInstallPath
SPT install root. Default: $env:TARKOV_SPT_INSTALL.
.PARAMETER FikaPluginPath
Directory holding Fika.Core.dll. Default: the install's BepInEx/plugins/Fika.
.PARAMETER Install
Copy the packaged payload into the SPT install.
.PARAMETER SkipBuild
Package the existing managed and native build output.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$SptInstallPath = $env:TARKOV_SPT_INSTALL,
    [string]$FikaPluginPath,
    [string]$PhysXRepositoryPath,
    [switch]$Install,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$repoRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))

function Get-Sha256Hex([string]$Path) { return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToUpperInvariant() }

function Get-WorkingTreeHash {
    # Content hash over tracked and untracked, non-ignored files; NUL delimiters and ordinal order keep it deterministic.
    $fileList = (& git -C $repoRoot ls-files -z --cached --others --exclude-standard) -join "`n"
    if ($LASTEXITCODE -ne 0) { throw 'Cannot enumerate package working tree.' }
    $paths = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    foreach ($path in $fileList.Split([char]0)) {
        if ($path.Length -gt 0) { [void]$paths.Add($path) }
    }
    $manifest = [Text.StringBuilder]::new()
    foreach ($path in $paths) {
        $fullPath = Join-Path $repoRoot $path
        # Deleted tracked files are absent from the working tree.
        if (!(Test-Path -LiteralPath $fullPath)) { continue }
        if (!(Test-Path -LiteralPath $fullPath -PathType Leaf)) { throw "Cannot hash working-tree entry: $path" }
        $fileHash = (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash
        [void]$manifest.Append($path).Append([char]0).Append($fileHash).Append([char]0)
    }
    $sha256 = [Security.Cryptography.SHA256]::Create()
    try {
        $digest = $sha256.ComputeHash([Text.Encoding]::UTF8.GetBytes($manifest.ToString()))
        return ([BitConverter]::ToString($digest)).Replace('-', '').ToLowerInvariant().Substring(0, 12)
    } finally { $sha256.Dispose() }
}

function Write-Utf8([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($false))
}

if ([string]::IsNullOrWhiteSpace($SptInstallPath)) { throw 'SPT install path is empty. Set TARKOV_SPT_INSTALL or pass -SptInstallPath.' }
$SptInstallPath = [IO.Path]::GetFullPath($SptInstallPath).TrimEnd('\', '/')
foreach ($required in 'BepInEx\core\BepInEx.dll', 'EscapeFromTarkov_Data\Managed\Assembly-CSharp.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $SptInstallPath $required) -PathType Leaf)) { throw "SPT install '$SptInstallPath' lacks $required." }
}

$referenceArgs = @("-p:SptInstallPath=$SptInstallPath")
if ($FikaPluginPath) { $referenceArgs += "-p:FikaPluginPath=$FikaPluginPath" }
$propertyJson = & dotnet msbuild (Join-Path $repoRoot 'src/Rupture/Rupture.csproj') -nologo -getProperty:ModName -getProperty:Version -getProperty:SptLabel @referenceArgs
if ($LASTEXITCODE -ne 0) { throw 'Could not evaluate Directory.Build.props through MSBuild.' }
$props = (($propertyJson -join "`n") | ConvertFrom-Json).Properties
foreach ($property in 'ModName', 'Version', 'SptLabel') {
    if ([string]::IsNullOrWhiteSpace($props.$property)) { throw "MSBuild property $property is empty." }
}
$name = $props.ModName
$version = $props.Version
if ($version -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$') { throw "Invalid package version: $version" }

$workingTreeHash = Get-WorkingTreeHash
$gitHead = (& git -C $repoRoot rev-parse --verify -q HEAD 2>$null)
if ($LASTEXITCODE -ne 0) { $gitHead = $null } else { $gitHead = ([string]$gitHead).Trim() }

$nativeBridge = Join-Path $repoRoot "artifacts/rupture-physx-native-build/$($Configuration.ToLowerInvariant())/rpt_physx_bridge.dll"
if (!$SkipBuild) {
    & dotnet build (Join-Path $repoRoot 'Rupture.slnx') -c $Configuration @referenceArgs --disable-build-servers -m:1 -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'Managed build failed.' }
    # Out-Host keeps compiler diagnostics visible; the script throws on any native build or test failure.
    & (Join-Path $PSScriptRoot 'Build-PhysXBackend.ps1') -Configuration $Configuration -PhysXRepositoryPath $PhysXRepositoryPath | Out-Host
}
& (Join-Path $repoRoot 'tests/WoundBundle.Tests.ps1')
if (!$?) { throw 'Wound bundle validation failed.' }

# Zip entry -> source file. The install folder keeps its shipped lowercase name.
$pluginEntry = 'BepInEx/plugins/rupture'
$payload = [ordered]@{}
foreach ($entry in @(
    @("src/Rupture.Fika/bin/$Configuration/netstandard2.1/Rupture.Fika.dll", "Rupture.Fika.dll"),
    @("src/Rupture/bin/$Configuration/netstandard2.1/Rupture.dll", "Rupture.dll"),
    @("src/Rupture.PhysXBackend/bin/$Configuration/netstandard2.1/Rupture.PhysXBackend.dll", "Rupture.PhysXBackend.dll"),
    @("assets/bundles/rupture-wound.bundle", "rupture-wound.bundle"),
    @("assets/bundles/rupture-blood.bundle", "rupture-blood.bundle"),
    @("src/Rupture/bin/$Configuration/netstandard2.1/AssetsTools.NET.dll", "AssetsTools.NET.dll"),
    @("src/Rupture/Clothing/AssetsTools.NET-LICENSE.txt", "AssetsTools.NET-LICENSE.txt"),
    @("src/Rupture.PhysXBackend/physx-backend.json", "physx-backend.json"),
    @("src/Rupture.PhysX.Native/PhysX-LICENSE.txt", "PhysX-LICENSE.txt")
)) { $payload["$pluginEntry/$($entry[1])"] = Join-Path $repoRoot $entry[0] }
$payload["$pluginEntry/rpt_physx_bridge.dll"] = $nativeBridge
foreach ($entry in $payload.Keys) {
    if (!(Test-Path -LiteralPath $payload[$entry] -PathType Leaf)) { throw "Missing payload source for ${entry}: $($payload[$entry])" }
}

$artifacts = Join-Path $repoRoot 'artifacts'
$packageRoot = Join-Path $artifacts 'package'
$releaseRoot = Join-Path $artifacts 'release'
if (Test-Path -LiteralPath $packageRoot) { Remove-Item -LiteralPath $packageRoot -Recurse -Force }
New-Item -ItemType Directory -Path $packageRoot, $releaseRoot -Force | Out-Null
$expectedHashes = [ordered]@{}
foreach ($entry in $payload.Keys) {
    $staged = Join-Path $packageRoot $entry
    New-Item -ItemType Directory -Path (Split-Path -Parent $staged) -Force | Out-Null
    Copy-Item -LiteralPath $payload[$entry] -Destination $staged
    $expectedHashes[$entry] = Get-Sha256Hex $payload[$entry]
}
& (Join-Path $repoRoot 'tests/PhysXPackageLayout.Tests.ps1') -PackageRoot $packageRoot
if (!$?) { throw 'Release payload validation failed.' }

$zip = Join-Path $releaseRoot "$name-$version-$($props.SptLabel)-$workingTreeHash.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
$stream = [IO.File]::Open($zip, [IO.FileMode]::CreateNew)
$archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $payload.Keys) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $packageRoot $entry), $entry, [IO.Compression.CompressionLevel]::Optimal)
    }
} finally { $archive.Dispose(); $stream.Dispose() }

$read = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    if ($read.Entries.Count -ne $payload.Count) { throw "Zip has $($read.Entries.Count) entries, expected $($payload.Count)." }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($zipEntry in $read.Entries) {
            $entryStream = $zipEntry.Open()
            try { $actual = ([BitConverter]::ToString($sha.ComputeHash($entryStream))).Replace('-', '') } finally { $entryStream.Dispose() }
            if ($actual -ne $expectedHashes[$zipEntry.FullName]) { throw "Zip entry $($zipEntry.FullName) differs from its source (SHA-256)." }
        }
    } finally { $sha.Dispose() }
} finally { $read.Dispose() }
if ((Get-WorkingTreeHash) -ne $workingTreeHash) {
    Remove-Item -LiteralPath $zip
    throw 'Working tree changed during build or packaging; run again.'
}

$zipSha = Get-Sha256Hex $zip
$receipt = [ordered]@{
    name = $name
    version = $version
    sptLabel = $props.SptLabel
    configuration = $Configuration
    gitHead = $gitHead
    treeHash = $workingTreeHash
    zipSha256 = $zipSha
    entries = @(foreach ($entry in $payload.Keys) {
        [ordered]@{ path = $entry; sha256 = $expectedHashes[$entry]; bytes = (Get-Item -LiteralPath $payload[$entry]).Length }
    })
}
Write-Utf8 "$zip.receipt.json" ($receipt | ConvertTo-Json -Depth 5)
Write-Output "Package: $zip"
Write-Output "Receipt: $zip.receipt.json"

if ($Install) {
    if (Get-Process -Name 'EscapeFromTarkov' -ErrorAction SilentlyContinue) { throw 'EscapeFromTarkov is running; close the game before installing.' }
    foreach ($entry in $payload.Keys) {
        $destination = Join-Path $SptInstallPath $entry
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $packageRoot $entry) -Destination $destination -Force
        if ((Get-Sha256Hex $destination) -ne $expectedHashes[$entry]) { throw "Installed file differs from the package: $destination" }
    }
    $installReceipt = [ordered]@{
        name = $name
        version = $version
        utc = [DateTime]::UtcNow.ToString('o')
        sptInstallPath = $SptInstallPath
        zip = (Split-Path -Leaf $zip)
        zipSha256 = $zipSha
        treeHash = $workingTreeHash
        installed = @($payload.Keys)
    }
    Write-Utf8 (Join-Path $artifacts 'install-receipt.json') ($installReceipt | ConvertTo-Json -Depth 5)
    Write-Output "Installed $($payload.Count) file(s) into $SptInstallPath"
}
