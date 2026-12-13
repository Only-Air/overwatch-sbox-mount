# Scans .owmdl files and prints bones / meshes / size, so the real body model of a hero can be found
# without converting every candidate. Reads only the header of the format OwObj writes.
#
#   .\scan-models.ps1 -Root <export\hero> [-Sort Meshes] [-Top 20]
param(
    [Parameter(Mandatory = $true)][string]$Root,
    [int]$Top = 25
)

function Read-Leb128( $reader ) {
    $value = 0; $shift = 0
    while ( $true ) {
        $b = $reader.ReadByte()
        $value = $value -bor ( ( $b -band 0x7F) -shl $shift )
        if ( ( $b -band 0x80 ) -eq 0 ) { break }
        $shift += 7
    }
    return $value
}

function Read-String( $reader ) {
    $length = Read-Leb128 $reader
    $bytes = $reader.ReadBytes( $length )
    return [System.Text.Encoding]::ASCII.GetString( $bytes )
}

$rows = @()
foreach ( $file in Get-ChildItem -LiteralPath $Root -Recurse -Filter '*.owmdl' ) {
    $stream = [System.IO.File]::OpenRead( $file.FullName )
    $reader = New-Object System.IO.BinaryReader( $stream )
    try {
        $major = $reader.ReadUInt16(); $minor = $reader.ReadUInt16()
        $look = Read-String $reader
        $name = Read-String $reader
        $index = $reader.ReadUInt32()
        $bones = $reader.ReadUInt16()
        $meshes = $reader.ReadUInt32()
        $hardpoints = $reader.ReadUInt32()
        $rows += [pscustomobject]@{
            Bones = $bones; Meshes = $meshes; Hardpoints = $hardpoints
            KB = [int]( $file.Length / 1kb )
            Name = $file.BaseName
            Path = $file.FullName.Substring( (Resolve-Path -LiteralPath $Root).Path.Length + 1 )
        }
    } catch { }
    finally { $reader.Dispose(); $stream.Dispose() }
}

$rows | Sort-Object -Property @{ Expression = 'Meshes'; Descending = $true }, @{ Expression = 'Bones'; Descending = $true } |
    Select-Object -First $Top Bones, Meshes, Hardpoints, KB, Name, Path |
    Format-Table -AutoSize | Out-String -Width 220
