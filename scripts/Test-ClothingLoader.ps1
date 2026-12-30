[CmdletBinding()]
param([string]$SptInstallPath = $env:TARKOV_SPT_INSTALL)
# Checks the clothing loader's bundle reading and rewriting against the installed game's data.
$ErrorActionPreference = 'Stop'
if (!$SptInstallPath) { throw 'Set TARKOV_SPT_INSTALL or pass -SptInstallPath.' }
$repo = Split-Path $PSScriptRoot -Parent
$data = Join-Path $repo 'artifacts/ClothingLoadValidation'
& dotnet run --project (Join-Path $repo 'tests/Rupture.ClothingTests/Rupture.ClothingTests.csproj') -c Release "-p:SptInstallPath=$SptInstallPath" -- $SptInstallPath $data
if ($LASTEXITCODE) { throw 'Clothing loader data validation failed.' }
