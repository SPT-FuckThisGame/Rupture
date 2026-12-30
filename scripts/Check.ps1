<#
.SYNOPSIS
The pre-release gate: build, tests, IL2CPP static scan, allocation scan.
.DESCRIPTION
1. dotnet build of the solution (warnings are errors, including the SPTxxxx analyzer warnings).
2. dotnet test of every test project in the solution; N/A when there is none.
3. SptIl2CppDoctor.Cli over the client DLL, failing on warnings.
4. il2cpp-alloc over the client DLL, failing on hot-box findings, when $env:TARKOV_SPT5_TOOLS holds
   il2cpp-alloc\il2cpp-alloc.exe. Without it the check is reported as SKIPPED, which is not a pass.
   Findings that are fine are listed in scripts/alloc-accepted.txt, one "method | operation | reason" per line;
   the tool fails on entries that no longer match.
Steps 3 and 4 apply to client parts only. Exit code 1 when a check fails.
.PARAMETER Configuration
Build configuration. Default Release.
.PARAMETER SptInstallPath
SPT 5.0 install root. Default: $env:TARKOV_SPT5_INSTALL.
.PARAMETER ToolsPath
Folder with the local SPT 5.0 tools. Default: $env:TARKOV_SPT5_TOOLS.
.PARAMETER UseLocalRefs
Compile against the install's own assemblies instead of the NuGet packages.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$SptInstallPath = $env:TARKOV_SPT5_INSTALL,
    [string]$ToolsPath = $env:TARKOV_SPT5_TOOLS,
    [switch]$UseLocalRefs
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$DoctorPackage = 'SptIl2CppDoctor.Cli@1.6.1'

if ([string]::IsNullOrWhiteSpace($SptInstallPath)) { throw 'SPT install path is empty. Set TARKOV_SPT5_INSTALL or pass -SptInstallPath.' }
if (-not (Test-Path -LiteralPath $SptInstallPath -PathType Container)) { throw "SPT install path does not exist: $SptInstallPath" }
$SptInstallPath = [IO.Path]::GetFullPath($SptInstallPath).TrimEnd('\', '/')
$useLocalRefsValue = if ($UseLocalRefs) { 'true' } else { 'false' }
$buildProperties = "-p:SptInstallPath=$SptInstallPath", "-p:SptUseLocalRefs=$useLocalRefsValue"

$results = [ordered]@{}
function Complete-Check {
    Write-Output ''
    Write-Output '== Check results'
    foreach ($entry in $results.GetEnumerator()) { Write-Output ('{0,-14} {1}' -f $entry.Key, $entry.Value) }
    if (@($results.Values | Where-Object { $_ -like 'FAIL*' }).Count -gt 0) {
        Write-Output 'RESULT: FAILED'
        exit 1
    }
    $skipped = @($results.GetEnumerator() | Where-Object { $_.Value -like 'SKIPPED*' } | ForEach-Object { $_.Key })
    if ($skipped.Count -gt 0) { Write-Output "RESULT: passed the checks that ran; NOT RUN: $($skipped -join ', ')" }
    else { Write-Output 'RESULT: PASSED' }
    exit 0
}

# --- build ----------------------------------------------------------------------------------------------
$slnx = @(Get-ChildItem -LiteralPath $root -Filter '*.slnx' -File)
if ($slnx.Count -ne 1) { throw "Expected exactly one .slnx in $root, found $($slnx.Count)." }
Write-Output '== dotnet build'
& dotnet build $slnx[0].FullName -c $Configuration $buildProperties --nologo -v:minimal
if ($LASTEXITCODE -ne 0) {
    $results['build'] = "FAIL (exit $LASTEXITCODE)"
    Complete-Check
}
$results['build'] = 'PASS'

# --- tests ------------------------------------------------------------------------------------------------
$testProjects = @()
foreach ($node in ([xml](Get-Content -LiteralPath $slnx[0].FullName -Raw)).SelectNodes('//Project')) {
    $project = Join-Path $root $node.Path
    $isTest = & dotnet msbuild $project -nologo -getProperty:IsTestProject $buildProperties
    if ($LASTEXITCODE -ne 0) { throw "Could not evaluate $project through MSBuild." }
    if (([string]$isTest).Trim() -eq 'true') { $testProjects += $project }
}
$results['tests'] = if ($testProjects.Count -eq 0) { 'N/A (no test project)' } else { "PASS ($($testProjects.Count) project(s))" }
foreach ($project in $testProjects) {
    Write-Output ''
    Write-Output "== dotnet test $(Split-Path -Leaf $project)"
    & dotnet test $project -c $Configuration --no-build $buildProperties --nologo
    if ($LASTEXITCODE -ne 0) { $results['tests'] = "FAIL (exit $LASTEXITCODE)" }
}

$probe = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -Recurse -Filter '*.csproj' -File | Select-Object -First 1)
$propertyJson = & dotnet msbuild $probe[0].FullName -nologo -getProperty:ModName -getProperty:HasClient $buildProperties
if ($LASTEXITCODE -ne 0) { throw 'Could not evaluate Directory.Build.props through MSBuild.' }
$props = (($propertyJson -join "`n") | ConvertFrom-Json).Properties
if ($props.HasClient -ne 'true') {
    $results['il2cpp-doctor'] = 'N/A (no client part)'
    $results['il2cpp-alloc'] = 'N/A (no client part)'
    Complete-Check
}
$dll = Join-Path $root "src\$($props.ModName)\bin\$Configuration\net10.0\$($props.ModName).dll"
if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Client DLL not found after the build: $dll" }

# --- il2cpp-doctor ----------------------------------------------------------------------------------------
Write-Output ''
Write-Output "== $DoctorPackage"
& dotnet dnx $DoctorPackage --yes -- scan $dll --spt-dir $SptInstallPath --fail-on warn
$results['il2cpp-doctor'] = if ($LASTEXITCODE -eq 0) { 'PASS' } else { "FAIL (exit $LASTEXITCODE)" }

# --- il2cpp-alloc -----------------------------------------------------------------------------------------
Write-Output ''
Write-Output '== il2cpp-alloc'
$alloc = if ([string]::IsNullOrWhiteSpace($ToolsPath)) { $null } else { Join-Path $ToolsPath 'il2cpp-alloc\il2cpp-alloc.exe' }
if ($null -eq $alloc -or -not (Test-Path -LiteralPath $alloc -PathType Leaf)) {
    $why = if ($null -eq $alloc) { 'TARKOV_SPT5_TOOLS is not set' } else { "$alloc does not exist" }
    Write-Warning "il2cpp-alloc is not available ($why); the allocation check did NOT run."
    $results['il2cpp-alloc'] = "SKIPPED (not available: $why)"
} else {
    $accepted = Join-Path $PSScriptRoot 'alloc-accepted.txt'
    $acceptArguments = if (Test-Path -LiteralPath $accepted -PathType Leaf) { '--accept', $accepted } else { @() }
    & $alloc scan $dll --spt-dir $SptInstallPath --fail-on hot-box @acceptArguments
    $results['il2cpp-alloc'] = if ($LASTEXITCODE -eq 0) { 'PASS' } else { "FAIL (exit $LASTEXITCODE)" }
}
Complete-Check
