# Turns a model's .matinfo.json (produced by `OwObj matinfo`) into s&box materials:
#   <OutRoot>/materials/ow/<model>/<material>.png    albedo, downscaled
#   <OutRoot>/materials/ow/<model>/<material>.vmat   standard.vfx + that albedo
#   <OutRoot>/models/ow/<model>.matmap.json          submesh index -> vmat path
#
# Which texture is the albedo: in Overwatch's shader the colour map keeps the same parameter hash
# across materials (0xAD10F602 on every hero checked so far), the normal map is the olive one with a
# zero blue channel (0x169615AA), and the red 4K map next to them (0x20AF06CE) behaves like a
# roughness/metal mask. Everything else falls back to "biggest colourful, non-olive texture".
#
#   .\build-materials.ps1 -Matinfo <model.matinfo.json> -Model <name> -OutRoot <mount-project>
param(
    [Parameter(Mandatory = $true)][string]$Matinfo,
    [Parameter(Mandatory = $true)][string]$Model,
    [Parameter(Mandatory = $true)][string]$OutRoot,
    [int]$MaxSize = 1024,
    [switch]$Fast,
    [switch]$WhatIf
)

Add-Type -AssemblyName System.Drawing

$AlbedoHash = 'AD10F602'
$NormalHash = '169615AA'

$json = Get-Content -LiteralPath $Matinfo -Raw | ConvertFrom-Json
$modelDir = Split-Path -Parent (Resolve-Path -LiteralPath $Matinfo).Path
$textureRoot = Join-Path $modelDir 'Textures'

$matOut = Join-Path $OutRoot "materials\ow\$Model"
$modelOut = Join-Path $OutRoot "models\ow"
if ( -not $WhatIf ) {
    New-Item -ItemType Directory -Force -Path $matOut | Out-Null
    New-Item -ItemType Directory -Force -Path $modelOut | Out-Null
}

function Measure-Texture( $path ) {
    $bmp = [System.Drawing.Bitmap]::FromFile( $path )
    $width = $bmp.Width; $height = $bmp.Height
    $step = [Math]::Max( 1, [int]( [Math]::Floor( $width / 48 ) ) )
    $n = 0; $satSum = 0; $valSum = 0; $olive = 0; $grey = 0; $blueZero = 0
    for ( $y = 0; $y -lt $height; $y += $step ) {
        for ( $x = 0; $x -lt $width; $x += $step ) {
            $c = $bmp.GetPixel( $x, $y )
            $r = $c.R / 255.0; $g = $c.G / 255.0; $b = $c.B / 255.0
            $max = [Math]::Max( $r, [Math]::Max( $g, $b ) ); $min = [Math]::Min( $r, [Math]::Min( $g, $b ) )
            $sat = if ( $max -gt 0 ) { ( $max - $min ) / $max } else { 0 }
            $satSum += $sat; $valSum += $max
            if ( $sat -lt 0.12 ) { $grey++ }
            # Overwatch normal maps are a two channel map: X and Y around 0.5, blue pinned at 0
            if ( $b -lt 0.15 -and $r -gt 0.2 -and $g -gt 0.2 ) { $blueZero++ }
            if ( $g -gt $r -and $r -gt $b -and $g -gt 0.45 -and $b -lt 0.35 ) { $olive++ }
            $n++
        }
    }
    $bmp.Dispose()
    [pscustomobject]@{
        W = $width; H = $height; Area = $width * $height
        Sat = $satSum / [Math]::Max( 1, $n ); Val = $valSum / [Math]::Max( 1, $n )
        GreyPct = 100.0 * $grey / [Math]::Max( 1, $n ); OlivePct = 100.0 * $olive / [Math]::Max( 1, $n )
        BlueZeroPct = 100.0 * $blueZero / [Math]::Max( 1, $n )
    }
}

$matmap = [ordered]@{}
$report = @()
$done = @{}
$modelAlbedo = $null
$modelAlbedoPng = $null
$missing = @()

foreach ( $submesh in $json.submeshes ) {
    $materialPath = $submesh.material
    if ( -not $materialPath ) { continue }
    $matName = [System.IO.Path]::GetFileNameWithoutExtension( ( $materialPath -replace '\\', '/' ) )
    $vmatPath = "materials/ow/$Model/$matName.vmat"
    $matmap[[string]$submesh.index] = $vmatPath
    if ( $done.ContainsKey( $matName ) ) { continue }
    $done[$matName] = $true

    # pick the albedo
    $pick = $null
    $candidates = @()
    foreach ( $tex in $submesh.textures ) {
        if ( $tex.w -lt 128 -or $tex.h -lt 16 ) { continue }
        $file = Join-Path $textureRoot ( Split-Path -Leaf ( $tex.path.Replace( '\', '/' ) ) )
        if ( -not (Test-Path -LiteralPath $file) ) { continue }
        $m = if ( $Fast ) { [pscustomobject]@{ W = $tex.w; H = $tex.h; Area = [long]$tex.w * [long]$tex.h; Sat = 1.0; Val = 0.5; GreyPct = 0; OlivePct = 0; BlueZeroPct = 0 } } else { Measure-Texture $file }
        $candidates += [pscustomobject]@{ Hash = $tex.hash; File = $file; W = $m.W; H = $m.H; Area = $m.Area; Sat = $m.Sat; Val = $m.Val; GreyPct = $m.GreyPct; OlivePct = $m.OlivePct; BlueZeroPct = $m.BlueZeroPct; Src = $tex }
    }
    $preferred = $candidates | Where-Object { $_.Hash -eq $AlbedoHash } | Select-Object -First 1
    if ( $preferred ) {
        $pick = $preferred
    } else {
        $pick = $candidates |
            Where-Object { $_.BlueZeroPct -lt 40 -and $_.OlivePct -lt 40 -and $_.Val -gt 0.05 -and $_.Val -lt 0.97 } |
            Sort-Object @{ Expression = { $_.Area }; Descending = $true }, @{ Expression = { $_.Sat }; Descending = $true } |
            Select-Object -First 1
    }
    if ( -not $pick ) {
        # No albedo this material: borrow the model's own biggest atlas instead of another hero's, so a
        # stray submesh blends in rather than showing the wrong character's texture.
        $report += "submesh $($submesh.index) material $matName : no usable albedo, borrowing the model atlas"
        $missing += [pscustomobject]@{ Name = $matName; Vmat = $vmatPath }
        continue
    }
    if ( -not $modelAlbedo -or $pick.Area -gt $modelAlbedo.Area ) { $modelAlbedo = $pick; $modelAlbedoPng = "$matName.png" }

    $pngName = "$matName.png"
    $pngOut = Join-Path $matOut $pngName
    if ( -not $WhatIf ) {
        $img = [System.Drawing.Image]::FromFile( $pick.File )
        $scale = [Math]::Min( 1.0, $MaxSize / [double][Math]::Max( $img.Width, $img.Height ) )
        $w = [Math]::Max( 4, [int]( [Math]::Round( $img.Width * $scale ) ) )
        $h = [Math]::Max( 4, [int]( [Math]::Round( $img.Height * $scale ) ) )
        $bmp = New-Object System.Drawing.Bitmap( $w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb )
        $g = [System.Drawing.Graphics]::FromImage( $bmp )
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.DrawImage( $img, 0, 0, $w, $h )
        $g.Dispose()
        $bmp.Save( $pngOut, [System.Drawing.Imaging.ImageFormat]::Png )
        $bmp.Dispose(); $img.Dispose()

        $vmat = @"
Layer0
{
	shader "standard.vfx"

	g_flModelTintAmount "1.000"
	g_vColorTint "[1.000000 1.000000 1.000000 1.000000]"
	TextureColor "materials/ow/$Model/$pngName"

	g_flMetalness "0.000"
	TextureRoughness "materials/default/default_rough.tga"
	TextureNormal "materials/default/default_normal.tga"
	TextureAmbientOcclusion "materials/default/default_ao.tga"
	g_bFogEnabled "1"
	g_flFadeExponent "1.000"
	g_nScaleTexCoordUByModelScaleAxis "0"
	g_nScaleTexCoordVByModelScaleAxis "0"
	g_vTexCoordOffset "[0.000 0.000]"
	g_vTexCoordScale "[1.000 1.000]"
	g_vTexCoordScrollSpeed "[0.000 0.000]"
}
"@
        Set-Content -LiteralPath (Join-Path $matOut "$matName.vmat") -Value $vmat -Encoding ASCII
    }
    $report += ("submesh {0,2} material {1,-16} albedo {2} {3}x{4} sat={5:F2} olive={6:F0}% -> {7}" -f $submesh.index, $matName, (Split-Path -Leaf $pick.File), $pick.W, $pick.H, $pick.Sat, $pick.OlivePct, $vmatPath)
}

$mapPath = Join-Path $modelOut "$Model.matmap.json"
if ( -not $WhatIf ) {
    # vmats for the materials that had no albedo of their own
    if ( $missing.Count -gt 0 -and $modelAlbedo ) {
        $srcPng = Join-Path $matOut $modelAlbedoPng
        foreach ( $item in $missing ) {
            $target = Join-Path $matOut "$($item.Name).png"
            Copy-Item -LiteralPath $srcPng -Destination $target -Force
            $vmat = @"
Layer0
{
	shader "standard.vfx"

	g_flModelTintAmount "1.000"
	g_vColorTint "[1.000000 1.000000 1.000000 1.000000]"
	TextureColor "materials/ow/$Model/$($item.Name).png"

	g_flMetalness "0.000"
	TextureRoughness "materials/default/default_rough.tga"
	TextureNormal "materials/default/default_normal.tga"
	TextureAmbientOcclusion "materials/default/default_ao.tga"
	g_bFogEnabled "1"
	g_flFadeExponent "1.000"
	g_nScaleTexCoordUByModelScaleAxis "0"
	g_nScaleTexCoordVByModelScaleAxis "0"
	g_vTexCoordOffset "[0.000 0.000]"
	g_vTexCoordScale "[1.000 1.000]"
	g_vTexCoordScrollSpeed "[0.000 0.000]"
}
"@
            Set-Content -LiteralPath (Join-Path $matOut "$($item.Name).vmat") -Value $vmat -Encoding ASCII
        }
    }

    $jsonOut = $matmap | ConvertTo-Json -Depth 4
    Set-Content -LiteralPath $mapPath -Value $jsonOut -Encoding ASCII
}

$report | ForEach-Object { $_ }
Write-Host "matmap -> $mapPath ($($matmap.Count) submeshes)"

