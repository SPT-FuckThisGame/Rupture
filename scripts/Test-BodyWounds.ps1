[CmdletBinding()]
param(
    [string]$UnityEditorPath = 'C:\Program Files\Unity\Hub\Editor\6000.5.7f1\Editor\Unity.exe',
    [string]$SptInstallPath = $env:TARKOV_SPT_INSTALL,
    # Garment fixtures with all LODs (scripts/Export-ClothingFixtures.py --all-lods).
    [string]$FixturePath,
    # The garment's albedo/normal textures and EFT's blood stamp, extracted locally and never committed.
    [string]$InputPath
)
# Runs the body wound shader and its shared runtime code on a real garment under artifacts/BodyWoundsUnity.
# Writes captures, the checks and the GPU cost to artifacts/BodyWoundsUnity/BodyWounds.
$ErrorActionPreference = 'Stop'
if (!$SptInstallPath) { throw 'Set TARKOV_SPT_INSTALL or pass -SptInstallPath.' }
$repo = Split-Path $PSScriptRoot -Parent
if (!$FixturePath) { $FixturePath = Join-Path $repo 'artifacts/ClothAllLodFixtures' }
if (!$InputPath) { $InputPath = Join-Path $repo 'artifacts/BodyWoundInput' }
$env:RPT_WOUND_FIXTURES = [IO.Path]::GetFullPath($FixturePath)
$env:RPT_WOUND_INPUT = [IO.Path]::GetFullPath($InputPath)
$project = Join-Path $repo 'artifacts/BodyWoundsUnity'
$started = [DateTime]::UtcNow
foreach ($directory in @('Assets/Rupture/BloodStreams','ProjectSettings','Packages')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $project $directory) | Out-Null
}
Set-Content -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt') 'm_EditorVersion: 6000.5.7f1'
Set-Content -LiteralPath (Join-Path $project 'Packages/manifest.json') '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.imageconversion":"1.0.0","com.unity.modules.imgui":"1.0.0","com.unity.modules.jsonserialize":"1.0.0","com.unity.modules.physics":"1.0.0"}}'
$sources = Join-Path $repo 'unity/RuptureWound/Assets'
foreach ($file in @('ProceduralBlood.shader','BodyWounds.shader','BodyWoundSheet.shader')) {
    Copy-Item -LiteralPath (Join-Path $sources "Rupture/$file") -Destination (Join-Path $project 'Assets/Rupture') -Force
}
foreach ($file in @('BloodSplatRenderer.cs','BloodStainWriter.cs','ProceduralBloodPreview.cs','ProceduralBloodScene.cs','BodyWoundRenderer.cs','BodyWoundMeshSource.cs','BodyWoundProjection.cs','BodyWoundCameras.cs','BodyWoundVisibility.cs','BodyWoundFixture.cs')) {
    Copy-Item -LiteralPath (Join-Path $sources "Rupture/BloodStreams/$file") -Destination (Join-Path $project 'Assets/Rupture/BloodStreams') -Force
}
Copy-Item -LiteralPath (Join-Path $sources 'Editor/ClothingHarness/ClothingFixtures.cs') -Destination (Join-Path $project 'Assets/Rupture') -Force
foreach ($file in @('EftClothFixture.shader','EftPaintFixture.shader')) {
    Copy-Item -LiteralPath (Join-Path $repo "tests/Unity/$file") -Destination (Join-Path $project 'Assets/Rupture') -Force
}
Copy-Item -LiteralPath (Join-Path $SptInstallPath 'EscapeFromTarkov_Data/Managed/Newtonsoft.Json.dll') -Destination (Join-Path $project 'Assets/Rupture') -Force

$log = Join-Path $repo 'artifacts/body-wounds.log'
$arguments = @('-batchmode','-force-d3d11','-quit','-projectPath',('"'+$project+'"'),'-executeMethod','Rupture.UnityPreview.BloodStreams.BodyWoundFixture.RunBatch','-logFile',('"'+$log+'"'))
$process = Start-Process -FilePath $UnityEditorPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
$process.WaitForExit()
if ($process.ExitCode) { throw "Body wound fixture failed ($($process.ExitCode)); see $log" }
$reportPath = Join-Path $project 'BodyWounds/report.json'
if (!(Test-Path -LiteralPath $reportPath) -or (Get-Item -LiteralPath $reportPath).LastWriteTimeUtc -lt $started) { throw "Fresh body wound report missing: $reportPath" }
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
$report.checks | Format-List | Out-String | Write-Output
$report.costs | Format-Table -AutoSize | Out-String | Write-Output
$report | Select-Object graphicsDevice, vertices, triangles, sheetBytes, bytesPerMesh, bytesPerRenderer, addWoundMeanMs, addWoundWorstMs, placeMeanMs, placeWorstMs, buildMeshMs | Format-List | Out-String | Write-Output
if (!$report.passed) { throw 'Body wound checks failed.' }
