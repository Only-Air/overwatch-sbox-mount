# Builds the Overwatch content pack the mount reads: converted geometry + skin weights + clips go into
# <sbox>\data\local\overwatch, materials and textures go into the mount package's own Assets folder.
#
#   .\build-content-pack.ps1                 # everything that has been exported already
#   .\build-content-pack.ps1 -WhatIf         # print the plan only
param(
    [string]$Export = "ow-mount\export",
    [string]$ViewerAssets = "ow_viewer\Assets",
    [string]$MountAssets = "ow-mount\mount-package\overwatch\Assets",
    [string]$SboxData = "C:\Program Files (x86)\Steam\steamapps\common\sbox\data\local",
    [string[]]$Projects = @( "ow_viewer" ),
    [string[]]$ExtraMirrors = @( "C:\Program Files (x86)\Steam\steamapps\common\sbox\data\facepunch\sandbox" ),
    [switch]$WhatIf
)

$root = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace"
$data = Join-Path $SboxData "overwatch"
$worker = Join-Path $root "ow-mount\tools\Convert\bin\Release\net10.0\OwObj.exe"

function Say( $msg ) { Write-Host "  $msg" }
function Do-It( $script, $what ) {
    if ( $WhatIf ) { Say "would: $what"; return }
    & $script
    Say $what
}

Write-Host "=== content pack ==="
Say "data    : $data"
Say "materials: $MountAssets\materials\ow"

if ( -not $WhatIf ) {
    New-Item -ItemType Directory -Force -Path $data | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $MountAssets "materials\ow\textures") | Out-Null
}

# --- 1. geometry + skeleton + skin weights -------------------------------------------------------
$models = @(
    @{ Name = "reaper_body"; Source = $null },
    @{ Name = "reaper_coat"; Source = $null },
    @{ Name = "tracer_body"; Source = $null }
)

# Already-converted files in the export folder are the source of truth.
foreach ( $model in $models ) {
    $obj = Join-Path $root "$Export\$($model.Name).obj"
    if ( -not (Test-Path $obj) ) { Say "skip $($model.Name) (no $($model.Name).obj in export)"; continue }

    foreach ( $ext in @( ".obj", ".bones.json", ".skin.bin" ) ) {
        $from = Join-Path $root "$Export\$($model.Name)$ext"
        if ( -not (Test-Path $from) ) { continue }
        Do-It { Copy-Item $from (Join-Path $data "$($model.Name)$ext") -Force } "copy $($model.Name)$ext"
    }
}

# --- 2. animation -------------------------------------------------------------------------------
$anim = Join-Path $root "$Export\reaper_anim.bin"
if ( Test-Path $anim ) {
    Do-It { Copy-Item $anim (Join-Path $data "reaper_anim.anim.bin") -Force } "copy reaper_anim.anim.bin"
}

# --- 3. materials + textures (these live with the mount, not the data folder) ----------------------
$matSrc = Join-Path $root "$ViewerAssets\materials\ow"
if ( Test-Path $matSrc ) {
    Do-It {
        Copy-Item "$matSrc\*.vmat" (Join-Path $MountAssets "materials\ow") -Force
        if ( Test-Path "$matSrc\textures" ) {
            Copy-Item "$matSrc\textures\*.png" (Join-Path $MountAssets "materials\ow\textures") -Force
        }
    } "copy vmat + textures into the mount package"
}

# --- 4. albedo for the runtime materials ---------------------------------------------------------
# A mount deploys as a single DLL, so the .vmat/.png files in its Assets folder never reach the game.
# OwMaterials therefore builds the material in code and reads <model>.albedo.png out of the pack. The
# 4096px source atlases are downscaled to 2048 so the pack stays small enough to mirror everywhere.
$albedoMap = @{
    "reaper_body" = "body_albedo.png"
    "reaper_coat" = "coat_albedo.png"
    "tracer_body" = "tracer_albedo.png"
}
Add-Type -AssemblyName System.Drawing -ErrorAction SilentlyContinue
foreach ( $model in $albedoMap.Keys ) {
    $from = Join-Path $MountAssets "materials\ow\textures\$($albedoMap[$model])"
    if ( -not (Test-Path $from) ) { Say "skip $model albedo (no $($albedoMap[$model]))"; continue }
    if ( $WhatIf ) { Say "would: $($albedoMap[$model]) -> $model.albedo.png (2048px)"; continue }

    $img = [System.Drawing.Image]::FromFile($from)
    $size = [Math]::Min( 2048, $img.Width )
    $bmp = New-Object System.Drawing.Bitmap( $size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb )
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.DrawImage($img, 0, 0, $size, $size)
    $g.Dispose()
    $out = Join-Path $data "$model.albedo.png"
    $bmp.Save($out, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $img.Dispose()
    Say "albedo $model.albedo.png ${size}px ($([math]::Round((Get-Item $out).Length / 1mb, 1)) MB)"
}

Write-Host "=== summary ==="
if ( -not $WhatIf ) {
    $files = Get-ChildItem $data -File -ErrorAction SilentlyContinue
    Say "data files: $($files.Count) ($([math]::Round(($files | Measure-Object Length -Sum).Sum / 1mb, 1)) MB)"
    $files | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1mb, 2) } } | Format-Table -AutoSize
    $mats = Get-ChildItem (Join-Path $MountAssets "materials\ow") -Recurse -File -ErrorAction SilentlyContinue
    Say "mount materials: $($mats.Count) files"

    # FileSystem.Data is per project, so each project that wants the pack gets its own copy. The game
    # (sbox.exe) has its own data root under data/facepunch/sandbox, which is one of the ExtraMirrors.
    $mirrors = @()
    foreach ( $project in $Projects ) {
        if ( $project -eq "" ) { continue }
        $mirrors += @{ Path = (Join-Path $SboxData $project); Label = "data/local/$project" }
    }
    foreach ( $extra in $ExtraMirrors ) {
        $mirrors += @{ Path = $extra; Label = $extra }
    }

    foreach ( $mirror in $mirrors ) {
        $dst = Join-Path $mirror.Path "overwatch"
        New-Item -ItemType Directory -Force -Path $dst | Out-Null
        Copy-Item (Join-Path $data "*") $dst -Force
        Say "mirrored into $($mirror.Label)\overwatch"
    }
}

