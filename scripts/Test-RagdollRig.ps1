[CmdletBinding()]
param([string]$UnityEditorPath = 'C:\Program Files\Unity\Hub\Editor\6000.5.7f1\Editor\Unity.exe')
# Rebuilds EFT's human corpse ragdoll from tests/Unity/RagdollRigData.cs and measures it in the production native
# bridge (twist/mass-scale probes against Unity's PhysX, then death scenarios per rig configuration).
# Regenerate the rig data with scripts/Export-RagdollRig.py.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'artifacts/RagdollRigUnity'
foreach ($directory in @('Assets/Rig','Assets/Plugins/x86_64','ProjectSettings','Packages')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $project $directory) | Out-Null
}
Set-Content -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt') 'm_EditorVersion: 6000.5.7f1'
Set-Content -LiteralPath (Join-Path $project 'Packages/manifest.json') '{"dependencies":{"com.unity.modules.physics":"1.0.0","com.unity.modules.terrainphysics":"1.0.0"}}'
Get-ChildItem -LiteralPath (Join-Path $project 'Assets/Rig') -Filter '*.cs' | Remove-Item
foreach ($source in @('src/Rupture.PhysXBackend/NativeScene.cs','src/Rupture.PhysXBackend/NativeApi.cs',
    'src/Rupture.PhysXBackend/BodyStatePublication.cs','src/Rupture.PhysXBackend/MeshGeometry.cs',
    'src/Rupture.PhysXBackend/MeshGeometryRepository.cs',
    'src/Rupture.PhysXBackend/PeakCost.cs','src/Rupture.PhysXBackend/EnvironmentTransformProbe.cs',
    'src/Rupture/Ragdolls/External/ExternalPhysicsContracts.cs','src/Rupture/Ragdolls/External/ExternalCasingContracts.cs',
    'src/Rupture/Ragdolls/External/ExternalJointFrame.cs','src/Rupture/Ragdolls/External/HumanJointAnatomy.cs',
    'src/Rupture/Ragdolls/External/DyingPhase.cs',
    'tests/Unity/RagdollRigData.cs','tests/Unity/RagdollRigFixture.cs','tests/Unity/RagdollRigRuntimeTests.cs')) {
    $content = (Get-Content -LiteralPath (Join-Path $repo $source) -Raw).Replace('.GetInstanceID()', '.GetEntityId().GetHashCode()').Replace('(Action<Terrain, RectInt, bool>)OnHeightmapChanged', 'OnHeightmapChanged')
    if ($content -match '(?m)^namespace [\w.]+;\r?$') {
        $content = [regex]::Replace($content, '(?m)^namespace ([\w.]+);\r?$', 'namespace $1 {') + "`n}`n"
    }
    [IO.File]::WriteAllText((Join-Path $project ('Assets/Rig/' + [IO.Path]::GetFileName($source))), $content)
}
# The repository takes its source through this interface; the implementation is IL2CPP only.
$sources = [IO.File]::ReadAllText((Join-Path $repo 'src/Rupture.PhysXBackend/MeshGeometrySources.cs'))
$interface = [regex]::Match($sources, '(?ms)^internal interface IMeshGeometrySource.*?^\}').Value
$tail = $sources.IndexOf('internal static class TerrainLookup', [StringComparison]::Ordinal)
if (!$interface -or $tail -lt 0) { throw 'IMeshGeometrySource extraction failed.' }
[IO.File]::WriteAllText((Join-Path $project 'Assets/Rig/IMeshGeometrySource.cs'), "using System; using System.Collections.Generic; using UnityEngine; namespace Rupture.PhysXBackend {`n$interface`n" + $sources.Substring($tail) + "`n}")
$bridge = Join-Path $repo 'artifacts/rupture-physx-native-build/release/rpt_physx_bridge.dll'
if (!(Test-Path -LiteralPath $bridge)) { throw 'Build the native backend first with scripts/Build-PhysXBackend.ps1.' }
Copy-Item -LiteralPath $bridge -Destination (Join-Path $project 'Assets/Plugins/x86_64/rpt_physx_bridge.dll') -Force
$log = Join-Path $repo 'artifacts/ragdoll-rig-unity.log'
$started = [DateTime]::UtcNow
$process = Start-Process -FilePath $UnityEditorPath -ArgumentList @('-batchmode','-nographics',
    '-projectPath',('"'+$project+'"'),'-executeMethod','RagdollRigRuntimeTests.RunBatch','-logFile',('"'+$log+'"')) -WindowStyle Hidden -PassThru
$process.WaitForExit()
$reportPath = Join-Path $project 'verification.json'
if (!(Test-Path -LiteralPath $reportPath) -or (Get-Item -LiteralPath $reportPath).LastWriteTimeUtc -lt $started) { throw "Fresh ragdoll rig report was not produced; see $log" }
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json
Get-Content -LiteralPath (Join-Path $project 'summary.md') -Raw
if ($process.ExitCode -or !$report.passed) { throw "Ragdoll rig fixture failed ($($report.failures -join '; ')); see $log" }
"Fixture checks passed: $($report.checks). Report: $reportPath"
