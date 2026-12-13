# One command for the whole per-model conversion, so a new hero or map model only needs its .owmdl.
#
#   .\build-model.ps1 -Owmdl <path\to\xxxx.owmdl> -Model reaper_body
#
# Steps:
#   1. OwObj <owmdl> export\<model>.obj        geometry + bones.json + skin.bin
#   2. OwObj matinfo <owmdl> <owmdl>.json      submesh -> material -> textures (ModelLooks -> Materials)
#   3. build-materials.ps1                     albedo per material + .vmat + <model>.matmap.json
#   4. mirrors the content files into every s&box data root the mount/editor may read
#
# The material chain is the interesting part: a submesh stores a 64 bit material *key*, the model's
# ModelLooks/*.owmat maps that key to Materials/<id>.owmat, and the material names its textures by
# crc32 of the parameter name - "BaseColor" (0xAD10F602) is the albedo, "BaseNormal" (0x169615AA) the
# normal map, "BaseMask"/"BaseEmissive" are masks.
param(
    [Parameter(Mandatory = $true)][string]$Owmdl,
    [Parameter(Mandatory = $true)][string]$Model,
    [string]$Export = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount\export",
    [string]$MountAssets = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount\mount-package\overwatch\Assets",
    [int]$MaxSize = 2048,
    [switch]$Fast,
    [switch]$SkipObj
)

$ErrorActionPreference = "Stop"
$root = "C:\Users\Administrator\Documents\deepseek-harness\default-workspace\ow-mount"
$owobj = Join-Path $root "tools\Convert\bin\Release\net10.0\OwObj.exe"
$owmdlFull = (Resolve-Path -LiteralPath $Owmdl).Path
$objPath = Join-Path $Export "$Model.obj"

if ( -not $SkipObj ) {
    Write-Host "=== geometry: $Model"
    & $owobj $owmdlFull $objPath
    if ( $LASTEXITCODE -ne 0 ) { throw "OwObj failed" }
}

Write-Host "=== materials: $Model"
$matinfo = [System.IO.Path]::ChangeExtension( $owmdlFull, ".matinfo.json" )
& $owobj matinfo $owmdlFull $matinfo
if ( $LASTEXITCODE -ne 0 ) { throw "matinfo failed" }

$materialParams = @{ Matinfo = $matinfo; Model = $Model; OutRoot = $MountAssets; MaxSize = $MaxSize }
if ( $Fast ) { $materialParams.Fast = $true }
# run in-process: spawning a second powershell per model was the bulk of the batch time
& (Join-Path $root 'tools\build-materials.ps1') @materialParams

Write-Host "=== content pack mirrors"
$files = @( "$env:TEMP\dummy" )
$roots = @(
    'C:\Program Files (x86)\Steam\steamapps\common\sbox\data\local\overwatch',
    'C:\Program Files (x86)\Steam\steamapps\common\sbox\data\facepunch\sandbox\overwatch'
)
foreach ( $r in $roots ) {
    if ( -not (Test-Path $r) ) { New-Item -ItemType Directory -Force -Path $r | Out-Null }
    foreach ( $ext in @( ".obj", ".bones.json", ".skin.bin" ) ) {
        $from = Join-Path $Export "$Model$ext"
        if ( Test-Path $from ) { Copy-Item $from $r -Force }
    }
}
Write-Host "done: $Model"
Write-Host "next: run lab\export_model_materials.cs in the editor (add the model name to its list), then tools\deploy-mount.ps1"
