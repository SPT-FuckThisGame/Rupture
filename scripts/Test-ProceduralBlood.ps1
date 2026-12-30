[CmdletBinding()]
param(
    [string]$UnityEditorPath = 'C:\Program Files\Unity\Hub\Editor\6000.5.7f1\Editor\Unity.exe',
    # After a passing verification, build rupture-blood.bundle from the same project into assets/bundles.
    [switch]$BuildBundle,
    # Also measure the blood draw's GPU cost at 1920x1080 (BloodBenchmark/benchmark.json).
    [switch]$Benchmark
)
# Assembles the isolated procedural-blood fixture project under artifacts/ProceduralBloodUnity,
# runs its batch verification (captures + checks) and prints the report. Open the same
# project in the pinned editor and use Tools > Rupture > Procedural Blood Fixture to inspect it.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'artifacts/ProceduralBloodUnity'
$started = [DateTime]::UtcNow
foreach ($directory in @('Assets/Editor','Assets/Rupture/BloodStreams','ProjectSettings','Packages')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $project $directory) | Out-Null
}
Set-Content -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt') 'm_EditorVersion: 6000.5.7f1'
Set-Content -LiteralPath (Join-Path $project 'Packages/manifest.json') '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.imageconversion":"1.0.0","com.unity.modules.imgui":"1.0.0","com.unity.modules.jsonserialize":"1.0.0","com.unity.modules.physics":"1.0.0"}}'
$sources = Join-Path $repo 'unity/RuptureWound/Assets'
# The body wound shaders ship in the same bundle; scripts/Test-BodyWounds.ps1 verifies them.
foreach ($file in @('ProceduralBlood.shader','BodyWounds.shader','BodyWoundSheet.shader')) {
    Copy-Item -LiteralPath (Join-Path $sources "Rupture/$file") -Destination (Join-Path $project 'Assets/Rupture') -Force
}
Copy-Item -LiteralPath (Join-Path $sources 'Editor/BuildRuptureBloodBundle.cs') -Destination (Join-Path $project 'Assets/Editor') -Force
foreach ($file in @('BloodSplatRenderer.cs','BloodStainWriter.cs','ProceduralBloodPreview.cs','ProceduralBloodScene.cs','ProceduralBloodWindow.cs','ProceduralBloodVerification.cs','ProceduralBloodBenchmark.cs')) {
    Copy-Item -LiteralPath (Join-Path $sources "Rupture/BloodStreams/$file") -Destination (Join-Path $project 'Assets/Rupture/BloodStreams') -Force
}

function Invoke-Unity([string]$Method, [string]$Log) {
    $arguments = @('-batchmode','-force-d3d11','-quit','-projectPath',('"'+$project+'"'),'-executeMethod',$Method,'-logFile',('"'+$Log+'"'))
    $process = Start-Process -FilePath $UnityEditorPath -ArgumentList $arguments -WindowStyle Hidden -PassThru
    $process.WaitForExit()
    if ($process.ExitCode) { throw "$Method failed ($($process.ExitCode)); see $Log" }
}

Invoke-Unity 'Rupture.UnityPreview.BloodStreams.ProceduralBloodVerification.RunBatch' (Join-Path $repo 'artifacts/procedural-blood.log')
$reportPath = Join-Path $project 'BloodVerification/verification.json'
if (!(Test-Path -LiteralPath $reportPath) -or (Get-Item -LiteralPath $reportPath).LastWriteTimeUtc -lt $started) { throw "Fresh procedural blood report missing: $reportPath" }
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
$report.checks | Format-Table -AutoSize | Out-String | Write-Output
if (!$report.passed) { throw 'Procedural blood verification failed.' }
Write-Output "PASS: $($report.checks.Count) checks; captures in $(Split-Path $reportPath -Parent)"

if ($Benchmark) {
    Invoke-Unity 'Rupture.UnityPreview.BloodStreams.ProceduralBloodBenchmark.RunBatch' (Join-Path $repo 'artifacts/procedural-blood-benchmark.log')
    $benchmarkPath = Join-Path $project 'BloodBenchmark/benchmark.json'
    if (!(Test-Path -LiteralPath $benchmarkPath) -or (Get-Item -LiteralPath $benchmarkPath).LastWriteTimeUtc -lt $started) { throw "Fresh procedural blood benchmark missing: $benchmarkPath" }
    (Get-Content -LiteralPath $benchmarkPath -Raw | ConvertFrom-Json).results | Format-Table -AutoSize | Out-String | Write-Output
}

if ($BuildBundle) {
    Invoke-Unity 'BuildRuptureBloodBundle.Build' (Join-Path $repo 'artifacts/procedural-blood-bundle.log')
    $bundle = Join-Path $project 'AssetBundles/rupture-blood.bundle'
    if (!(Test-Path -LiteralPath $bundle) -or (Get-Item -LiteralPath $bundle).LastWriteTimeUtc -lt $started) { throw 'Unity did not produce a fresh rupture-blood.bundle.' }
    Copy-Item -LiteralPath $bundle -Destination (Join-Path $repo 'assets/bundles/rupture-blood.bundle') -Force
    Copy-Item -LiteralPath ($bundle + '.verification.json') -Destination (Join-Path $repo 'assets/bundles/rupture-blood.bundle.verification.json') -Force
    Get-FileHash -LiteralPath $bundle -Algorithm SHA256
}
