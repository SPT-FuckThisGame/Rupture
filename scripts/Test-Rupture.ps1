[CmdletBinding()]
param(
    [string]$SptInstallPath = $env:TARKOV_SPT5_INSTALL,
    [string]$ClothingReport,
    [string]$FixtureDirectory,
    [string]$Python = 'py',
    [switch]$Calibration,
    [switch]$Native,
    [switch]$UnityRuntime
)
$ErrorActionPreference = 'Stop'
if (!$SptInstallPath) { throw 'Set TARKOV_SPT5_INSTALL or pass -SptInstallPath.' }
$repo = Split-Path $PSScriptRoot -Parent
$referenceArgs = @("-p:SptInstallPath=$SptInstallPath")
& dotnet build (Join-Path $repo 'Rupture.slnx') -c Release @referenceArgs --disable-build-servers -m:1 -v minimal
if ($LASTEXITCODE) { throw 'Managed build failed.' }
# The runner loads the editor's Unity assemblies, so it stays outside the solution.
& dotnet build (Join-Path $repo 'tests/Rupture.RegressionTests/Rupture.RegressionTests.csproj') -c Release @referenceArgs --disable-build-servers -m:1 -v minimal
if ($LASTEXITCODE) { throw 'Regression runner build failed.' }
& dotnet (Join-Path $repo 'tests/Rupture.RegressionTests/bin/Release/net10.0/Rupture.RegressionTests.dll') (Join-Path $repo 'src/Rupture/bin/Release/net10.0/Rupture.dll') (Join-Path $repo 'src/Rupture.PhysXBackend/bin/Release/net10.0/Rupture.PhysXBackend.dll') $SptInstallPath
if ($LASTEXITCODE) { throw 'Managed regressions failed.' }
$fikaPluginPath = (& dotnet msbuild (Join-Path $repo 'src/Rupture.Fika/Rupture.Fika.csproj') -getProperty:FikaPluginPath @referenceArgs | Out-String).Trim()
& dotnet build (Join-Path $repo 'tests/Rupture.Fika.Tests/Rupture.Fika.Tests.csproj') -c Release @referenceArgs --disable-build-servers -m:1 -v minimal
if ($LASTEXITCODE) { throw 'Fika runner build failed.' }
& dotnet (Join-Path $repo 'tests/Rupture.Fika.Tests/bin/Release/net10.0/Rupture.Fika.Tests.dll') (Join-Path $repo 'src/Rupture/bin/Release/net10.0/Rupture.dll') (Join-Path $repo 'src/Rupture.Fika/bin/Release/net10.0/Rupture.Fika.dll') $SptInstallPath $fikaPluginPath
if ($LASTEXITCODE) { throw 'Fika regressions failed.' }
foreach ($test in @('BundleDirectoryCase','ExternalPhysXArchitecture','GrenadeDismemberment','ImpactWiring','ProceduralHeadWound','PulsatingBloodStream','Reliability','WoundBundle')) {
    & (Join-Path $repo "tests/$test.Tests.ps1")
    if (!$?) { throw "$test failed." }
}
if ($Calibration) {
    & $Python (Join-Path $repo 'tests/LimbClothingCalibration.Tests.py')
    if ($LASTEXITCODE) { throw 'Clothing calibration regression failed.' }
}
if ($ClothingReport) {
    if (!$FixtureDirectory) { throw 'FixtureDirectory is required with ClothingReport.' }
    & (Join-Path $repo 'tests/ClothingHarness.Tests.ps1') -ReportPath $ClothingReport -FixtureDirectory $FixtureDirectory
    & $Python (Join-Path $repo 'tests/LimbClothingLod.Tests.py') $ClothingReport
    if ($LASTEXITCODE) { throw 'Clothing LOD regression failed.' }
}
if ($Native) { & (Join-Path $repo 'scripts/Build-PhysXBackend.ps1') }
if ($UnityRuntime) {
    & (Join-Path $repo 'scripts/Test-LiveSeverRuntime.ps1')
    & (Join-Path $repo 'scripts/Test-HeadWoundWorker.ps1')
    & (Join-Path $repo 'scripts/Test-ReliabilityRuntime.ps1')
    & (Join-Path $repo 'scripts/Test-LethalImpulseRuntime.ps1') -SptInstallPath $SptInstallPath
    & (Join-Path $repo 'scripts/Test-CasingRuntime.ps1')
    & (Join-Path $repo 'scripts/Test-HotPathRuntime.ps1') -SptInstallPath $SptInstallPath
    & (Join-Path $repo 'scripts/Test-BloodParcelRuntime.ps1')
    & (Join-Path $repo 'scripts/Test-BloodEmitterRuntime.ps1')
    & (Join-Path $repo 'scripts/Test-WeaponColliderDebug.ps1')
    & (Join-Path $repo 'scripts/Test-WeaponColliderGeometry.ps1')
}
Write-Output "PASS: managed behavioral regressions and structural checks. Native requested=$Native; Unity runtime requested=$UnityRuntime. Live EFT acceptance remains separate."
