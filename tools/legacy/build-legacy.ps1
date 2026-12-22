<#
.SYNOPSIS
  Writes mods\itemforge\reference\legacy again: how uniques, gems, passives and masteries were in past versions.

.DESCRIPTION
  extract.py collects them from a full git clone of Path of Building (https://github.com/PathOfBuildingCommunity/PathOfBuilding,
  not a shallow one: each league is a tag). Then Item Forge's own readers check every entry against your LocalExile, which
  must be built from source, have a client.db and world.db and have run once with Item Forge. It works on copies in
  out\legacy; close LocalExile first. gems\before_release.toml and README.txt are written by hand and stay.
  Needs the .NET 10 SDK and Python 3 on Windows. Takes about two minutes.

.EXAMPLE
  .\tools\legacy\build-legacy.ps1 -PathOfBuilding D:\PathOfBuilding -LocalExile D:\Games\LocalExile\LocalExile-Dev
#>
param([Parameter(Mandatory)][string]$PathOfBuilding, [Parameter(Mandatory)][string]$LocalExile, [string]$Python = 'py')
$ErrorActionPreference = 'Stop'
$pob = (Resolve-Path -LiteralPath $PathOfBuilding).Path
$game = (Resolve-Path -LiteralPath $LocalExile).Path
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$out = Join-Path $repo 'out\legacy'
$bin = Join-Path $out 'bin'
$work = Join-Path $out 'work'
$server = Join-Path $game 'src\GameServer.Gateway\bin\Release\net10.0'
$stock = Join-Path $game 'data\mods\itemforge\client\stock'
foreach ($p in $server, $stock, (Join-Path $game 'data\client.db'), (Join-Path $game 'data\world.db')) { if (-not (Test-Path -LiteralPath $p)) { throw "$p is missing." } }

New-Item -ItemType Directory -Force $bin, (Join-Path $work 'data') | Out-Null
Copy-Item -Recurse -Force (Join-Path $server '*') $bin
Copy-Item -Force (Join-Path $bin 'runtimes\win-x64\native\*') $bin
Copy-Item -Force (Join-Path $game 'Modules\Core\Game\bin\game.dll') $bin
Copy-Item -Force (Join-Path $bin 'GameServer.Gateway.runtimeconfig.json') (Join-Path $bin 'legacy.runtimeconfig.json')
Copy-Item -Force (Join-Path $game 'data\client.db*'), (Join-Path $game 'data\world.db*'), (Join-Path $game 'data\*.json') (Join-Path $work 'data') -Exclude 'login-keys.json'
Copy-Item -Recurse -Force (Join-Path $game 'data\schema') (Join-Path $work 'data')

& $Python (Join-Path $PSScriptRoot 'extract.py') $pob (Join-Path $out 'collected')
if ($LASTEXITCODE -ne 0) { throw "extract.py failed (exit $LASTEXITCODE)." }
dotnet build (Join-Path $PSScriptRoot 'legacy.csproj') -v q -p:GenerateRuntimeConfigurationFiles=false
if ($LASTEXITCODE -ne 0) { throw "The build failed (exit $LASTEXITCODE)." }
$env:Game_SQL_DIR = Join-Path $game 'sql'
Push-Location $work
try { dotnet (Join-Path $bin 'legacy.dll') (Join-Path $out 'collected') $stock (Join-Path $repo 'mods\itemforge\reference\legacy') }
finally { Pop-Location; Remove-Item Env:Game_SQL_DIR }
if ($LASTEXITCODE -ne 0) { throw "Writing the files failed (exit $LASTEXITCODE)." }
