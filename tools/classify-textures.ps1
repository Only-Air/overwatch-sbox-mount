# Classifies candidate textures of a model's materials: albedo atlases are colourful, normal maps are
# a near constant olive, masks/roughness are grey. Prints one row per texture so a rule can be picked.
#
#   .\classify-textures.ps1 -Matinfo <model.matinfo.json> [-MinSize 256]
param(
    [Parameter(Mandatory = $true)][string]$Matinfo,
    [int]$MinSize = 256
)

Add-Type -AssemblyName System.Drawing

$json = Get-Content -LiteralPath $Matinfo -Raw | ConvertFrom-Json
$modelDir = Split-Path -Parent (Resolve-Path -LiteralPath $Matinfo).Path
# the model's own Materials/Textures live next to the owmdl
$textureRoot = Join-Path $modelDir 'Textures'

function Measure-Texture( $path ) {
    $bmp = [System.Drawing.Bitmap]::FromFile( $path )
    $width = $bmp.Width; $height = $bmp.Height
    $step = [Math]::Max( 1, [int]( [Math]::Floor( $width / 64 ) ) )
    $n = 0; $satSum = 0; $valSum = 0; $hueBins = New-Object 'int[]' 12; $olive = 0; $grey = 0
    $rSum = 0; $gSum = 0; $bSum = 0
    for ( $y = 0; $y -lt $height; $y += $step ) {
        for ( $x = 0; $x -lt $width; $x += $step ) {
            $c = $bmp.GetPixel( $x, $y )
            $r = $c.R / 255.0; $g = $c.G / 255.0; $b = $c.B / 255.0
            $rSum += $r; $gSum += $g; $bSum += $b
            $max = [Math]::Max( $r, [Math]::Max( $g, $b ) ); $min = [Math]::Min( $r, [Math]::Min( $g, $b ) )
            $val = $max; $sat = if ( $max -gt 0 ) { ( $max - $min ) / $max } else { 0 }
            $satSum += $sat; $valSum += $val
            if ( $sat -lt 0.12 ) { $grey++ }
            # OW normal maps: olive base, green channel highest, blue lowest
            if ( $g -gt $r -and $r -gt $b -and $g -gt 0.45 -and $b -lt 0.45 ) { $olive++ }
            $h = 0
            if ( $max -gt 0 ) {
                $d = $max - $min
                if ( $d -eq 0 ) { $h = 0 }
                elseif ( $max -eq $r ) { $h = ( ( $g - $b ) / $d ) % 6 }
                elseif ( $max -eq $g ) { $h = ( ( $b - $r ) / $d ) + 2 }
                else { $h = ( ( $r - $g ) / $d ) + 4 }
            }
            $bin = [Math]::Min( 11, [Math]::Max( 0, [int]( $h * 2 ) ) )
            $hueBins[$bin]++
            $n++
        }
    }
    $bmp.Dispose()
    $usedBins = ( $hueBins | Where-Object { $_ -gt $n * 0.02 } ).Count
    [pscustomobject]@{
        Texture   = Split-Path -Leaf $path
        W         = $width
        H         = $height
        Sat       = [Math]::Round( $satSum / $n, 3 )
        Val       = [Math]::Round( $valSum / $n, 3 )
        Red       = [Math]::Round( $rSum / $n, 3 )
        Green     = [Math]::Round( $gSum / $n, 3 )
        Blue      = [Math]::Round( $bSum / $n, 3 )
        GreyPct   = [Math]::Round( 100 * $grey / $n, 1 )
        OlivePct  = [Math]::Round( 100 * $olive / $n, 1 )
        HueBins   = $usedBins
    }
}

$rows = @()
foreach ( $submesh in $json.submeshes ) {
    foreach ( $tex in $submesh.textures ) {
        if ( $tex.w -lt $MinSize -or $tex.h -lt $MinSize ) { continue }
        $file = Join-Path $textureRoot (Split-Path -Leaf ( $tex.path.Replace( '\', '/' ) ) )
        if ( -not (Test-Path -LiteralPath $file) ) { continue }
        $bmp = [System.Drawing.Image]::FromFile( $file )
        $bmpWidth = $bmp.Width; $bmpHeight = $bmp.Height
        $bmp.Dispose()
        $row = Measure-Texture $file
        $row | Add-Member -NotePropertyName Submesh -NotePropertyValue $submesh.index
        $row | Add-Member -NotePropertyName Hash -NotePropertyValue $tex.hash
        $rows += $row
    }
}

$rows | Select-Object Submesh, Hash, Texture, W, H, Sat, Val, Red, Green, Blue, GreyPct, OlivePct, HueBins |
    Sort-Object Submesh |
    Format-Table -AutoSize | Out-String -Width 200

