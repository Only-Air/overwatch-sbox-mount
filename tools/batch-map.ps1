# Converts every model a map (or a whole extraction of maps) references into mount assets with the same
# per-material pipeline the heroes use: m_<guid> per unique model. Skips models that are already built, and
# can be split across several workers.
#
#   .\batch-map.ps1 -MapDir <export\all_maps> -Tag allmaps -Worker 0 -Workers 3
param(
    [Parameter(Mandatory = $true)][string]$MapDir,
    [Parameter(Mandatory = $true)][string]$Tag,
    [string]$MountAssets = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount\mount-package\overwatch\Assets",
    [int]$MaxSize = 512,
    [int]$Max = 0,
    [int]$Worker = 0,
    [int]$Workers = 1
)

$ErrorActionPreference = "Continue"
$root = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount"
$buildModel = Join-Path $root "tools\build-model.ps1"
$manifestPath = Join-Path $MapDir "models_manifest_$Tag.json"

$models = @( Get-ChildItem -LiteralPath $MapDir -Recurse -Filter *.owmdl | Sort-Object Name )
Write-Host "owmdl in extraction: $($models.Count)  worker $Worker/$Workers"

$manifest = @()
if ( Test-Path $manifestPath ) {
    $manifest = [System.IO.File]::ReadAllText( $manifestPath, [System.Text.Encoding]::UTF8 ) | ConvertFrom-Json
    if ( $null -eq $manifest ) { $manifest = @() }
}
$done = @{}
foreach ( $entry in $manifest ) { if ( $entry.ok ) { $done[$entry.model] = $true } }
Write-Host "already built: $($done.Count)"

$index = 0
$count = 0
foreach ( $model in $models ) {
    $index++
    if ( $Workers -gt 1 -and ( $index % $Workers ) -ne $Worker ) { continue }

    $guid = $model.BaseName                        # 00000000109F.00C
    $ident = ( $guid -split '\.' )[0]              # 00000000109F
    $name = "m_$ident"
    if ( $done.ContainsKey( $name ) ) { continue }
    if ( Test-Path (Join-Path $MountAssets "models\ow\$name.matmap.json") ) { continue }
    if ( $Max -gt 0 -and $count -ge $Max ) { break }
    $count++

    Write-Host "[$count] $name <- $guid ($([int]($model.Length/1kb)) KB)"
    try {
        try { & $buildModel -Owmdl $model.FullName -Model $name -MaxSize $MaxSize -Fast *> (Join-Path $MapDir "build_$name.log") } catch { }
        $ok = Test-Path (Join-Path $MountAssets "models\ow\$name.matmap.json")
        $manifest = @( $manifest ) + @( [pscustomobject]@{ model = $name; guid = $guid; owmdl = $model.FullName; ok = $ok } )
        if ( -not $ok ) { Write-Host "   !! build failed, see build_$name.log" }
    } catch {
        Write-Host "   !! $($_.Exception.Message)"
        $manifest = @( $manifest ) + @( [pscustomobject]@{ model = $name; guid = $guid; owmdl = $model.FullName; ok = $false } )
    }
    if ( $manifest.Count % 10 -eq 0 ) {
        [System.IO.File]::WriteAllText( $manifestPath, ( ConvertTo-Json -InputObject @( $manifest ) -Depth 4 ), [System.Text.UTF8Encoding]::new( $false ) )
    }
}

[System.IO.File]::WriteAllText( $manifestPath, ( ConvertTo-Json -InputObject @( $manifest ) -Depth 4 ), [System.Text.UTF8Encoding]::new( $false ) )
$okCount = @( $manifest | Where-Object { $_.ok } ).Count
Write-Host "=== ${Tag} worker ${Worker}: $okCount ok of $($manifest.Count) models"
