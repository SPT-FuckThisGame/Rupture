[CmdletBinding()]
param([string]$UnityEditorPath = 'C:\Program Files\Unity\Hub\Editor\6000.5.7f1\Editor\Unity.exe',
    [string]$SptInstallPath = $env:TARKOV_SPT_INSTALL, [string]$FixtureDirectory,
    # What runs before the first measured fracture: cold, prejit-old (the pre-warmup pre-JIT list), prejit, or warm (production).
    [ValidateSet('cold','prejit-old','prejit','warm')][string]$FirstUseMode = 'warm')
$ErrorActionPreference = 'Stop'
if (!$SptInstallPath) { throw 'Set TARKOV_SPT_INSTALL or pass -SptInstallPath.' }
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'artifacts/FractureRuntimeUnity'
$env:RPT_FRACTURE_GAME_ROOT = $SptInstallPath
$env:RPT_FRACTURE_FIRST_USE = $FirstUseMode
if (!$FixtureDirectory) { $FixtureDirectory = Join-Path $repo 'artifacts/ClothAllLodFixtures' }
$env:RPT_FRACTURE_FIXTURES = $FixtureDirectory
foreach ($directory in @('Assets/Fractures','ProjectSettings','Packages')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $project $directory) | Out-Null
}
Set-Content -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt') 'm_EditorVersion: 6000.5.7f1'
Set-Content -LiteralPath (Join-Path $project 'Packages/manifest.json') '{"dependencies":{"com.unity.modules.imageconversion":"1.0.0","com.unity.modules.jsonserialize":"1.0.0","com.unity.modules.physics":"1.0.0","com.unity.modules.assetbundle":"1.0.0"}}'
$sources = @('src/Rupture/Health/NativeHealthEffects.cs',
    'src/Rupture/Dismemberment/Classes/Fractures/FractureAppearance.cs',
    'src/Rupture/Dismemberment/Classes/Fractures/FractureSurface.cs',
    'src/Rupture/Dismemberment/Classes/Fractures/FractureVisual.cs',
    'src/Rupture/Dismemberment/Classes/Fractures/FractureSystem.cs',
    'src/Rupture/Dismemberment/Classes/Fractures/FractureWarmup.cs',
    'tests/Unity/InteropFixture.cs','tests/Unity/FractureRuntimeFixture.cs','tests/Unity/FractureRuntimeTests.cs','tests/Unity/FractureNativeFixtureTests.cs',
    'unity/RuptureWound/Assets/Editor/ClothingHarness/ClothingFixtures.cs')
foreach ($source in $sources) {
    Copy-Item -LiteralPath (Join-Path $repo $source) -Destination (Join-Path $project 'Assets/Fractures') -Force
}
# The fixture's health controller has C# events where the game has accessor methods and IL2CPP delegates.
$system = Join-Path $project 'Assets/Fractures/FractureSystem.cs'
$content = [IO.File]::ReadAllText($system).Replace('Il2CppSystem.Action<', 'System.Action<') -replace '\.add_(\w+)\((\w+)\)', '.$1 += $2' -replace '\.remove_(\w+)\((\w+)\)', '.$1 -= $2'
[IO.File]::WriteAllText($system, $content)
Copy-Item -LiteralPath (Join-Path $SptInstallPath 'EscapeFromTarkov_Data/Managed/Newtonsoft.Json.dll') -Destination (Join-Path $project 'Assets/Fractures') -Force
foreach ($name in @('ProceduralLimbWoundGeometry.cs','ProceduralLimbClothGeometry.cs','LimbSeverLevel.cs','LimbClothingProfiles.cs','LimbClothingProfiles.Generated.cs')) {
    Copy-Item -LiteralPath (Join-Path $repo "unity/RuptureWound/Assets/Rupture/Limbs/$name") -Destination (Join-Path $project 'Assets/Fractures') -Force
}
Copy-Item -LiteralPath (Join-Path $repo 'unity/RuptureWound/Assets/Rupture/LimbSeverSurface.shader') -Destination (Join-Path $project 'Assets/Fractures') -Force
$log = Join-Path $repo 'artifacts/fracture-runtime.log'
$arguments = @('-batchmode','-force-d3d11','-projectPath',('"'+$project+'"'),'-executeMethod','FractureRuntimeTests.RunBatch','-logFile',('"'+$log+'"'))
$started = [DateTime]::UtcNow
$process = Start-Process -FilePath $UnityEditorPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
$process.WaitForExit()
if ($process.ExitCode) { throw "Fracture runtime tests failed; see $log" }
$reportPath = Join-Path $project 'verification.json'
if (!(Test-Path -LiteralPath $reportPath) -or (Get-Item -LiteralPath $reportPath).LastWriteTimeUtc -lt $started) { throw 'No fresh fracture verification report.' }
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
if (!$report.passed) { throw 'Fracture runtime report failed.' }
$report | ConvertTo-Json -Depth 6
