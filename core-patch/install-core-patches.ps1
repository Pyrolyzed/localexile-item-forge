<#
.SYNOPSIS
  Builds LocalExile with the core patches of the mods that need one, and installs it, or takes this mod's patches out.

.DESCRIPTION
  Every one of these mods that needs a change in LocalExile ships this same script beside its .patch files. The patches
  of every mod installed with it are kept in <LocalExile>\core-patches\, and every build has all of them, so installing
  one mod's patch never takes another's out:

  - Installing: this folder's patches join the kept ones, and what they change is built again from the release's own
    commit of LocalExile (release.json) with every kept patch applied: the Gateway (app\GameServer.Gateway.dll) and each
    module (Modules\...\bin\<name>.dll).
  - After a LocalExile update (an update brings unpatched files): run it again. Everything the kept patches change is
    built again, for the new version.
  - -Restore: this folder's patches leave the kept ones, and what they changed is built again with the others' patches,
    or put back to the original when no other patch changes it.

  The originals are kept in app-original-<version>\ and Modules-original-<version>\<Name>\ the first time. Close
  LocalExile first. Needs git and the .NET 10 SDK.

.EXAMPLE
  .\install-core-patches.ps1 -LocalExile D:\Games\LocalExile\LocalExile-Dev
.EXAMPLE
  .\install-core-patches.ps1 -LocalExile D:\Games\LocalExile\LocalExile-Dev -Restore
#>
param(
    [Parameter(Mandatory)] [string]$LocalExile,
    # A LocalExile checkout at the release's commit, instead of cloning one (it is reset and patched in place).
    [string]$Source,
    [switch]$Restore
)
$ErrorActionPreference = 'Stop'
# Runs git or dotnet; its exit code alone says whether it failed. Windows PowerShell turns a native program's stderr
# line ("Cloning into ...") into an error when the output is redirected (a log, a launcher), which 'Stop' would end the
# script on: here it is shown as text.
function Invoke-Native([string]$what, [scriptblock]$run) {
    $ErrorActionPreference = 'Continue'
    & $run 2>&1 | ForEach-Object { Write-Host "$_" }
    if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)." }
}

$root = (Resolve-Path -LiteralPath $LocalExile).Path
$release = Get-Content -Raw (Join-Path $root 'release.json') | ConvertFrom-Json
$kept = Join-Path $root 'core-patches'
$builtFor = Join-Path $kept 'built-for.txt'
$mine = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.patch' -File)
if ($mine.Count -eq 0) { throw "No .patch file beside $PSCommandPath." }
if (Get-Process -Name 'GameServer.Gateway' -ErrorAction SilentlyContinue) { throw 'The Gateway is running: close LocalExile first.' }

# What a patch changes: 'Gateway', 'Core' (GameServer.Core, the protocol library beside the Gateway in app\), or a
# module's folder relative to LocalExile (Modules\Core\Game): the nearest folder of the changed file that has a
# bin\<its name>.dll in the release. Tests are not built.
function Get-Targets([string]$patch) {
    $targets = [System.Collections.Generic.List[string]]::new()
    foreach ($line in Get-Content -LiteralPath $patch) {
        if ($line -notmatch '^diff --git a/(\S+) b/') { continue }
        $path = $Matches[1]
        $target = $null
        if ($path -like 'tests/*') { continue }
        elseif ($path -like 'src/GameServer.Gateway/*') { $target = 'Gateway' }
        elseif ($path -like 'src/GameServer.Core/*') { $target = 'Core' }
        elseif ($path -like 'Modules/*') {
            $dir = [IO.Path]::GetDirectoryName($path.Replace('/', '\'))
            while ($dir -and $dir -ne 'Modules') {
                $name = Split-Path $dir -Leaf
                if (Test-Path (Join-Path $root "$dir\bin\$($name.ToLowerInvariant()).dll")) { $target = $dir; break }
                $dir = Split-Path $dir -Parent
            }
        }
        if (-not $target) { throw "$(Split-Path $patch -Leaf) changes $path, which this script cannot build and install." }
        if (-not $targets.Contains($target)) { $targets.Add($target) }
    }
    return $targets
}

function Get-Installed([string]$target) {
    if ($target -eq 'Gateway') {
        return @{ Dir = Join-Path $root 'app'; Backup = Join-Path $root "app-original-$($release.version)"
                  Files = @('GameServer.Gateway.dll', 'GameServer.Gateway.pdb') }
    }
    if ($target -eq 'Core') {
        return @{ Dir = Join-Path $root 'app'; Backup = Join-Path $root "app-original-$($release.version)"
                  Files = @('GameServer.Core.dll', 'GameServer.Core.pdb') }
    }
    $name = Split-Path $target -Leaf
    return @{ Dir = Join-Path $root "$target\bin"; Backup = Join-Path $root "Modules-original-$($release.version)\$name"
              Files = @("$($name.ToLowerInvariant()).dll", "$($name.ToLowerInvariant()).pdb") }
}

# This folder's patches join or leave the kept ones.
New-Item -ItemType Directory -Path $kept -Force | Out-Null
$affected = [System.Collections.Generic.List[string]]::new()
foreach ($patch in $mine) {
    foreach ($t in Get-Targets $patch.FullName) { if (-not $affected.Contains($t)) { $affected.Add($t) } }
    $at = Join-Path $kept $patch.Name
    if ($Restore) { if (Test-Path $at) { Remove-Item -LiteralPath $at } }
    else { Copy-Item -LiteralPath $patch.FullName -Destination $at -Force }
}
$all = @(Get-ChildItem -LiteralPath $kept -Filter '*.patch' -File | Sort-Object Name)
$targetsOf = @{}
foreach ($patch in $all) { $targetsOf[$patch.Name] = Get-Targets $patch.FullName }

# Built for another release (an update) or never: everything the kept patches change is built again.
$current = if (Test-Path $builtFor) { (Get-Content -Raw $builtFor).Trim() } else { '' }
if ($current -ne $release.commit) {
    foreach ($ts in $targetsOf.Values) { foreach ($t in $ts) { if (-not $affected.Contains($t)) { $affected.Add($t) } } }
}
$build = @($affected | Where-Object { $t = $_; @($all | Where-Object { $targetsOf[$_.Name] -contains $t }).Count -gt 0 })
$putBack = @($affected | Where-Object { $build -notcontains $_ })

Write-Host "Kept core patches: $(if ($all.Count) { ($all.Name -join ', ') } else { 'none' })"
foreach ($t in $putBack) {
    $i = Get-Installed $t
    if (-not (Test-Path (Join-Path $i.Backup $i.Files[0]))) { Write-Host "No original of $t kept in $($i.Backup): left as it is."; continue }
    foreach ($f in $i.Files) { Copy-Item -LiteralPath (Join-Path $i.Backup $f) -Destination $i.Dir -Force }
    Write-Host "Put back the original $t."
}

if ($build.Count -gt 0) {
    $work = Join-Path ([IO.Path]::GetTempPath()) "localexile-core-patches-$($release.commit.Substring(0, 7))"
    if (-not $Source) {
        $Source = Join-Path $work 'src'
        if (-not (Test-Path (Join-Path $Source '.git'))) {
            Invoke-Native 'git clone' { git clone --filter=blob:none --no-checkout https://github.com/LocalExile/LocalExile.git $Source }
        }
        Invoke-Native 'git fetch' { git -C $Source fetch --filter=blob:none origin $release.commit }
    }
    # A clean tree at the release's commit, then every kept patch on it.
    Invoke-Native 'git checkout' { git -C $Source checkout --force --detach $release.commit }
    Invoke-Native 'git clean' { git -C $Source clean -fdq -- src Modules tests }
    $head = (git -C $Source rev-parse HEAD).Trim()
    if ($head -ne $release.commit) { throw "$Source is at $head; LocalExile $($release.version) is $($release.commit)." }
    foreach ($patch in $all) {
        Invoke-Native "git apply $($patch.Name) (it does not fit LocalExile $($release.version), or clashes with another kept patch)" {
            git -C $Source apply $patch.FullName
        }
    }

    $version = "-p:Version=$($release.version)"
    $info = "-p:InformationalVersion=$($release.version)+$($release.commit).core-patches"
    foreach ($t in $build) {
        $i = Get-Installed $t
        foreach ($f in $i.Files) { if (-not (Test-Path (Join-Path $i.Dir $f))) { throw "No $f in $($i.Dir)." } }
        Write-Host "Building $t with $(@($all | Where-Object { $targetsOf[$_.Name] -contains $t }).Name -join ', ') (a minute or two)..."
        if ($t -eq 'Gateway') {
            $out = Join-Path $work 'publish'
            Invoke-Native 'dotnet publish (the Gateway)' {
                dotnet publish (Join-Path $Source 'src\GameServer.Gateway') -c Release $version $info -p:SatelliteResourceLanguages=en `
                    -r $release.runtime --self-contained true -o $out -v q -nologo
            }
        } elseif ($t -eq 'Core') {
            # Only added members, so the release's Gateway, Auth and modules keep working against it.
            $project = Join-Path $Source 'src\GameServer.Core'
            Invoke-Native 'dotnet build (GameServer.Core)' {
                dotnet build (Join-Path $project 'GameServer.Core.csproj') -c Release $version $info -p:SatelliteResourceLanguages=en -v q -nologo
            }
            $out = Join-Path $project 'bin\Release\net10.0'
        } else {
            $project = Join-Path $Source $t
            $csproj = @(Get-ChildItem -LiteralPath $project -Filter '*.csproj' -File)
            if ($csproj.Count -ne 1) { throw "Expected one project in $project." }
            Invoke-Native "dotnet build ($t)" {
                dotnet build $csproj[0].FullName -c Release $version $info -p:SatelliteResourceLanguages=en -v q -nologo
            }
            $out = Join-Path $project 'bin'
        }
        if (-not (Test-Path (Join-Path $i.Backup $i.Files[0]))) {
            New-Item -ItemType Directory -Path $i.Backup -Force | Out-Null
            foreach ($f in $i.Files) { Copy-Item -LiteralPath (Join-Path $i.Dir $f) -Destination $i.Backup }
            Write-Host "Kept the original $t in $($i.Backup)."
        }
        foreach ($f in $i.Files) { Copy-Item -LiteralPath (Join-Path $out $f) -Destination $i.Dir -Force }
        Write-Host "Installed the patched $t."
    }
}
Set-Content -LiteralPath $builtFor -Value $release.commit -Encoding ascii
Write-Host 'Done. Start LocalExile; the Gateway log says which mods loaded.'
