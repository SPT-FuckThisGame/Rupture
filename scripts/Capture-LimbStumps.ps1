[CmdletBinding()]
param(
    # Output set name: images go to artifacts/stump-captures/<Label>/. Use e.g. 'before' and 'after'.
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z0-9._-]+$')][string]$Label,
    [string]$SptInstallPath = $env:TARKOV_SPT_INSTALL,
    # Extracted garment fixtures (scripts/Setup-ClothingHarness.ps1 -ExtractFixtures).
    [string]$FixtureDirectory,
    [uint32]$Seed = 123456,
    # Another label to put side by side with this one in artifacts/stump-captures/compare-<CompareWith>-<Label>.png.
    [ValidatePattern('^[A-Za-z0-9._-]+$')][string]$CompareWith,
    [string]$UnityEditorPath = 'C:\Program Files\Unity\Hub\Editor\6000.5.7f1\Editor\Unity.exe'
)
# Renders close-ups of production limb stumps (bare skin and real EFT garments; arm and leg;
# proximal and distal; body and gib side; three-quarter and head-on) plus living fracture ends,
# through the production cutter and LimbSeverSurface shader with EFT's own flesh/blood textures.
# Needs a real GPU: Unity runs in batch mode but not with -nographics.
$ErrorActionPreference = 'Stop'
if (!$SptInstallPath) { throw 'Set TARKOV_SPT_INSTALL or pass -SptInstallPath.' }
$repo = Split-Path $PSScriptRoot -Parent
$project = Join-Path $repo 'artifacts/StumpCaptureUnity'
$captures = Join-Path $repo 'artifacts/stump-captures'
$output = Join-Path $captures $Label
if (!$FixtureDirectory) { $FixtureDirectory = Join-Path $repo 'artifacts/ClothingHarnessUnity/ClothingFixtures' }
if (!(Test-Path -LiteralPath (Join-Path $FixtureDirectory 'catalog.json'))) {
    throw "Garment fixtures missing in $FixtureDirectory; run scripts/Setup-ClothingHarness.ps1 -ExtractFixtures first."
}

$code = Join-Path $project 'Assets/Editor/StumpCapture'
foreach ($directory in @((Join-Path $code 'Shared'), (Join-Path $project 'Assets/Rupture'), (Join-Path $project 'ProjectSettings'), (Join-Path $project 'Packages'))) {
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
}
Set-Content -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt') 'm_EditorVersion: 6000.5.7f1'
Set-Content -LiteralPath (Join-Path $project 'Packages/manifest.json') '{"dependencies":{"com.unity.modules.assetbundle":"1.0.0","com.unity.modules.imageconversion":"1.0.0","com.unity.modules.imgui":"1.0.0","com.unity.modules.jsonserialize":"1.0.0","com.unity.modules.physics":"1.0.0"}}'
# The exact production cutter and wound sources, as the clothing harness compiles them.
# Unity's C# 9 compiler needs block namespaces; no algorithm text is changed.
foreach ($relative in @(
    'src/Rupture/Dismemberment/Classes/Limbs/ProceduralLimbCutGeometry.cs',
    'src/Rupture/Dismemberment/Classes/Limbs/ProceduralLimbCutBoundaries.cs',
    'src/Rupture/Dismemberment/Classes/Limbs/ProceduralLimbCutWorkspace.cs',
    'src/Rupture/Dismemberment/Classes/Limbs/ProceduralLimbCutBatch.cs',
    'src/Rupture/Dismemberment/Classes/Limbs/LimbCutCaptureSession.cs',
    'src/Rupture/Dismemberment/Classes/Limbs/ProceduralLimbClothIntegration.cs',
    'unity/RuptureWound/Assets/Rupture/Limbs/ProceduralLimbWoundGeometry.cs',
    'unity/RuptureWound/Assets/Rupture/Limbs/ProceduralLimbClothGeometry.cs',
    'unity/RuptureWound/Assets/Rupture/Limbs/LimbClothingProfiles.cs',
    'unity/RuptureWound/Assets/Rupture/Limbs/LimbClothingProfiles.Generated.cs',
    'unity/RuptureWound/Assets/Rupture/Limbs/LimbSeverLevel.cs')) {
    $text = [IO.File]::ReadAllText((Join-Path $repo $relative))
    if ($text -match '(?m)^namespace ([\w.]+);\r?$') {
        $text = [regex]::Replace($text, '(?m)^namespace ([\w.]+);\r?$', 'namespace $1 {') + "`n}`n"
    }
    [IO.File]::WriteAllText((Join-Path $code ('Shared/' + [IO.Path]::GetFileName($relative))), $text, [Text.UTF8Encoding]::new($false))
}
Copy-Item -LiteralPath (Join-Path $repo 'unity/RuptureWound/Assets/Editor/ClothingHarness/ClothingFixtures.cs') -Destination $code -Force
Copy-Item -LiteralPath (Join-Path $repo 'tests/Unity/LimbStumpCapture.cs') -Destination $code -Force
Copy-Item -LiteralPath (Join-Path $SptInstallPath 'EscapeFromTarkov_Data/Managed/Newtonsoft.Json.dll') -Destination $code -Force
$shader = Join-Path $repo 'unity/RuptureWound/Assets/Rupture/LimbSeverSurface.shader'
Copy-Item -LiteralPath $shader -Destination (Join-Path $project 'Assets/Rupture') -Force

if (Test-Path -LiteralPath $output) { Remove-Item -LiteralPath $output -Recurse -Force }
New-Item -ItemType Directory -Force -Path $output | Out-Null
$env:RPT_STUMP_FIXTURES = [IO.Path]::GetFullPath($FixtureDirectory)
$env:RPT_STUMP_OUTPUT = $output
$env:RPT_STUMP_GAME_ROOT = $SptInstallPath
$env:RPT_STUMP_SEED = "$Seed"
$env:RPT_STUMP_SHADER_SHA256 = (Get-FileHash -LiteralPath $shader -Algorithm SHA256).Hash
$log = Join-Path $repo "artifacts/stump-capture-$Label.log"
$arguments = @('-batchmode','-projectPath',('"'+$project+'"'),'-executeMethod','Rupture.StumpCapture.LimbStumpCapture.RunBatch','-logFile',('"'+$log+'"'))
$process = Start-Process -FilePath $UnityEditorPath -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode) { throw "Stump capture failed ($($process.ExitCode)); see $log" }
$reportPath = Join-Path $output 'report.json'
if (!(Test-Path -LiteralPath $reportPath)) { throw "Stump capture wrote no report; see $log" }
$report = Get-Content -LiteralPath $reportPath -Raw | ConvertFrom-Json

Add-Type -AssemblyName System.Drawing
$columns = @(@('body','3q'), @('body','front'), @('gib','3q'), @('gib','front'))
$tile = 300
$header = 26
$labelWidth = 190

function Get-ShotFile([string]$Directory, [string]$Case, [string]$Face, [string]$View) {
    $file = if ($Case -eq 'fracture') {
        if ($Face -ne 'body') { return $null }
        "fracture-leg-$View.png"
    } else { "$Case-$Face-$View.png" }
    $path = Join-Path $Directory $file
    if (Test-Path -LiteralPath $path) { return $path }
    return $null
}

# Rows are cases; each set contributes the four shots of a case (body/gib x 3/4/head-on).
function New-Sheet([string]$Path, [object[]]$Sets, [object[]]$Cases) {
    $width = $labelWidth + $tile * $columns.Count * $Sets.Count
    $height = $header + $tile * $Cases.Count
    $sheet = [Drawing.Bitmap]::new($width, $height)
    $graphics = [Drawing.Graphics]::FromImage($sheet)
    $graphics.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $graphics.Clear([Drawing.Color]::FromArgb(24, 24, 26))
    $font = [Drawing.Font]::new('Segoe UI', 10)
    $brush = [Drawing.Brushes]::Gainsboro
    try {
        for ($s = 0; $s -lt $Sets.Count; $s++) {
            for ($c = 0; $c -lt $columns.Count; $c++) {
                $x = $labelWidth + ($s * $columns.Count + $c) * $tile
                $graphics.DrawString("$($Sets[$s].Label): $($columns[$c][0]) $($columns[$c][1])", $font, $brush, $x + 4, 4)
            }
        }
        for ($r = 0; $r -lt $Cases.Count; $r++) {
            $y = $header + $r * $tile
            $text = "$($Cases[$r].Name)`n$($Cases[$r].Garment)`n$($Cases[$r].Status) $($Cases[$r].EffectiveLevel)"
            $graphics.DrawString($text, $font, $brush, [Drawing.RectangleF]::new(4, $y + 4, $labelWidth - 8, $tile - 8))
            for ($s = 0; $s -lt $Sets.Count; $s++) {
                for ($c = 0; $c -lt $columns.Count; $c++) {
                    $face = if ($Cases[$r].Name -eq 'fracture') { if ($c -lt 2) { 'body' } else { 'none' } } else { $columns[$c][0] }
                    $shot = Get-ShotFile $Sets[$s].Directory $Cases[$r].Name $face $columns[$c][1]
                    if (!$shot) { continue }
                    $image = [Drawing.Image]::FromFile($shot)
                    try { $graphics.DrawImage($image, $labelWidth + ($s * $columns.Count + $c) * $tile, $y, $tile, $tile) }
                    finally { $image.Dispose() }
                }
            }
        }
        $sheet.Save($Path, [Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $font.Dispose(); $graphics.Dispose(); $sheet.Dispose() }
}

$cases = @($report.Cases)
New-Sheet (Join-Path $output 'contact-sheet.png') @([pscustomobject]@{ Label = $Label; Directory = $output }) $cases
$report.Cases | Format-Table Name, Status, EffectiveLevel, Reason -AutoSize | Out-String | Write-Output
Write-Output "Textures: $($report.Textures)"
Write-Output "Captured $(@($report.Shots).Count) images in $output (contact-sheet.png)."
if (@($report.Cases | Where-Object Status -ne 'Captured').Count) { Write-Warning 'Some cases were not captured; see report.json.' }

if ($CompareWith) {
    $other = Join-Path $captures $CompareWith
    if (!(Test-Path -LiteralPath (Join-Path $other 'report.json'))) { throw "No capture set '$CompareWith' to compare with." }
    $comparison = Join-Path $captures "compare-$CompareWith-$Label.png"
    New-Sheet $comparison @([pscustomobject]@{ Label = $CompareWith; Directory = $other }, [pscustomobject]@{ Label = $Label; Directory = $output }) $cases
    Write-Output "Side-by-side: $comparison"
}
