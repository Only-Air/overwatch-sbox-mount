# Every hero, end to end: extract the classic skin, find the body model, convert it, build its
# per-material textures. Writes a manifest that lab\export_model_materials.cs consumes.
#
#   .\batch-heroes.ps1                 # all heroes not yet in the manifest
#   .\batch-heroes.ps1 -Max 3          # first three (smoke test)
#   .\batch-heroes.ps1 -KeepExtract    # keep the CASC dump next to the outputs
#
# Per hero: DataTool extract-unlocks "<hero>|skin=瀹堟湜鍏堥攱" -> biggest model (most meshes, then most
# bones) -> build-model.ps1 -> manifest entry. The CASC dump is deleted afterwards unless -KeepExtract,
# it is 300-600 MB per hero.
param(
    [string]$HeroesJson = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount\export\heroes.json",
    [string]$Work = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount\export\_batch",
    [string]$MountAssets = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount\mount-package\overwatch\Assets",
    [string]$ManifestPath = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount\export\hero_manifest.json",
    [string]$SkinTag = "skin=(rarity=common)",
    [int]$Max = 0,
    [switch]$KeepExtract,
    [int]$Worker = 0,
    [int]$Workers = 1,
    [string]$SkipManifest = '',
    [int]$MaxSize = 2048
)

$ErrorActionPreference = "Continue"
$root = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount"
$dataTool = Join-Path $root "tools\OWLib\DataTool\bin\Release\net10.0\DataTool.exe"
$game = "C:\Program Files (x86)\Overwatch"
$scan = Join-Path $root "tools\scan-models.ps1"
$buildModel = Join-Path $root "tools\build-model.ps1"

New-Item -ItemType Directory -Force -Path $Work | Out-Null

# --- hero list (written UTF-8 by DataTool, read back as UTF-8) ------------------------------------
$heroJson = [System.IO.File]::ReadAllText( $HeroesJson, [System.Text.Encoding]::UTF8 ) | ConvertFrom-Json
$heroes = $heroJson.PSObject.Properties.Value | Where-Object { $_.IsHero } | Sort-Object { $_.Name }
Write-Host "heroes: $($heroes.Count)"

# --- manifest ------------------------------------------------------------------------------------
$manifest = @()
if ( Test-Path $ManifestPath ) {
    $manifest = [System.IO.File]::ReadAllText( $ManifestPath, [System.Text.Encoding]::UTF8 ) | ConvertFrom-Json
    if ( $null -eq $manifest ) { $manifest = @() }
}
$done = @{}
foreach ( $entry in $manifest ) { if ( $entry.ok ) { $done[$entry.hero] = $true } }
if ( $SkipManifest -ne "" -and (Test-Path $SkipManifest) ) {
    $other = [System.IO.File]::ReadAllText( $SkipManifest, [System.Text.Encoding]::UTF8 ) | ConvertFrom-Json
    foreach ( $entry in $other ) { if ( $entry.ok ) { $done[$entry.hero] = $true } }
}
Write-Host "already done: $($done.Count)"

function Save-Manifest {
    $json = ConvertTo-Json -InputObject @( $script:manifest ) -Depth 5
    [System.IO.File]::WriteAllText( $script:ManifestPath, $json, [System.Text.UTF8Encoding]::new( $false ) )
}

$index = 0
$processed = 0
foreach ( $hero in $heroes ) {
    $index++
    $name = $hero.Name
    if ( $done.ContainsKey( $name ) ) { continue }
    if ( $Workers -gt 1 -and ( ( $index - 1 ) % $Workers ) -ne $Worker ) { continue }
    if ( $Max -gt 0 -and $processed -ge $Max ) { break }
    $processed++

    $model = "ow_hero_{0:00}" -f $index
    $outDir = Join-Path $Work ( "{0:00}" -f $index )
    $entry = [ordered]@{ index = $index; hero = $name; model = $model; owmdl = ""; filter = $SkinTag; ok = $false; note = "" }

    try {
        Write-Host ""
        Write-Host "=== [$index/$($heroes.Count)] $name -> $model"

        if ( -not (Test-Path $outDir) ) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }
        $log = Join-Path $outDir "extract.log"
        & $dataTool $game extract-unlocks $outDir "$name|$SkinTag" --prism *> $log
        $owmdls = @( Get-ChildItem $outDir -Recurse -Filter *.owmdl -ErrorAction SilentlyContinue )
        Write-Host "   extracted $($owmdls.Count) models, $([int]((Get-ChildItem $outDir -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum/1MB)) MB"

        if ( $owmdls.Count -eq 0 ) {
            $entry.note = "no models extracted (skin name?)"
            Write-Host "   !! $($entry.note)"
        } else {
            # biggest model by mesh count, then bone count
            $best = $null
            $bestRank = -1
            foreach ( $f in $owmdls ) {
                $stream = [System.IO.File]::OpenRead( $f.FullName )
                $reader = New-Object System.IO.BinaryReader( $stream )
                try {
                    $reader.ReadUInt16(); $reader.ReadUInt16() | Out-Null
                    # skip two length prefixed strings
                    foreach ( $unused in 1..2 ) {
                        $len = 0; $shift = 0
                        do { $b = $reader.ReadByte(); $len = $len -bor ( ($b -band 0x7F) -shl $shift ); $shift += 7 } while ( ( $b -band 0x80 ) -ne 0 )
                        $reader.ReadBytes( $len ) | Out-Null
                    }
                    $reader.ReadUInt32() | Out-Null
                    $bones = $reader.ReadUInt16()
                    $meshes = $reader.ReadUInt32()
                    $rank = $meshes * 1000 + [Math]::Min( $bones, 999 )
                    if ( $rank -gt $bestRank ) { $bestRank = $rank; $best = [pscustomobject]@{ File = $f; Bones = $bones; Meshes = $meshes } }
                } catch { } finally { $reader.Dispose(); $stream.Dispose() }
            }

            if ( $null -eq $best -or $best.Meshes -lt 2 -or $best.Bones -lt 20 ) {
                $entry.note = "no body-like model (best: $($best.Meshes) meshes / $($best.Bones) bones)"
                Write-Host "   !! $($entry.note)"
            } else {
                Write-Host "   body: $($best.File.BaseName) bones=$($best.Bones) meshes=$($best.Meshes)"
                $entry.owmdl = $best.File.FullName
                & powershell -NoProfile -ExecutionPolicy Bypass -File $buildModel -Owmdl $best.File.FullName -Model $model -Fast -MaxSize $MaxSize *> (Join-Path $outDir "build.log")
                $mapPath = Join-Path $MountAssets "models\ow\$model.matmap.json"
                if ( Test-Path $mapPath ) {
                    $entry.ok = $true
                    $entry.note = "ok"
                    Write-Host "   built $model ($((Get-ChildItem (Join-Path $MountAssets "materials\ow\$model") -Filter *.vmat -ErrorAction SilentlyContinue | Measure-Object).Count) materials)"
                } else {
                    $entry.note = "build failed, see build.log"
                    Write-Host "   !! $($entry.note)"
                }
            }
        }
    } catch {
        $entry.note = "exception: $($_.Exception.Message)"
        Write-Host "   !! $($entry.note)"
    }

    $manifest = @( $manifest ) + @( [pscustomobject]$entry )
    Save-Manifest

    if ( -not $KeepExtract -and (Test-Path $outDir) ) {
        try { Remove-Item $outDir -Recurse -Force -ErrorAction Stop } catch { Write-Host "   (could not delete $outDir)" }
    }
}

$okCount = @( $manifest | Where-Object { $_.ok } ).Count
Write-Host ""
Write-Host "=== manifest: $okCount ok of $($manifest.Count) attempted -> $ManifestPath"

