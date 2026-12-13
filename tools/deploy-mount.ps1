# Compiles the mount with the editor's own Roslyn and deploys the DLL where sbox.exe loads it.
#
# Why this exists: a mount deploys as <sbox>/mounts/<ident>/package.local.<ident>.dll and sbox.exe loads
# exactly that file. Saving a .cs file only hotloads a collectible in-memory assembly, and the
# .source2/precompile copy is only written when the editor opens the project, so there is no supported
# "build this mount" button to call while the editor keeps running. build_mount_dll.cs compiles the
# same sources against the same loaded engine assemblies inside the running editor, and this script
# puts the result in place.
#
#   .\deploy-mount.ps1                 # build + deploy to mounts\overwatch
#   .\deploy-mount.ps1 -Instance 22304 # pick the editor that has the mount project open
#   .\deploy-mount.ps1 -SkipBuild      # just re-copy the last build
param(
    [string]$Instance = "22304",
    [string]$Sbox = "C:\Program Files (x86)\Steam\steamapps\common\sbox",
    [switch]$SkipBuild
)

$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $here

if ( -not $SkipBuild ) {
    Write-Host "=== compiling the mount in the editor ==="
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $here "run-csharp.ps1") -Path (Join-Path $root "lab\build_mount_dll.cs") -Instance $Instance
    if ( $LASTEXITCODE -ne 0 ) { throw "compile failed" }
}

$built = Join-Path $Sbox ".source2\manual\package.local.overwatch.dll"
if ( -not (Test-Path $built) ) { throw "no build at $built" }

# A mount also ships compiled assets next to its DLL: mounts/<ident>/Assets. The materials there carry
# their compiled texture, and Assets/models/ow/*.vmdl_c are the models the spawn menu previews and
# spawns (a runtime-built model has no asset path and no skin attributes, so the sandbox prop renderer
# draws nothing for it). Both are rebuilt from the mount project's own Assets.
$assets = Join-Path $root "mount-package\overwatch\Assets"

# The mount folder can be locked by a process that loaded the old DLL (the editor keeps one open if a
# probe used Assembly.LoadFile), so retry briefly and fall back to mounts\overwatch2 - the mount host
# takes the ident from the assembly metadata, not from the folder name.
$targets = @( (Join-Path $Sbox "mounts\overwatch"),
              (Join-Path $Sbox "mounts\overwatch3") )

foreach ( $folder in $targets ) {
    if ( -not (Test-Path $folder) ) { continue }
    for ( $attempt = 0; $attempt -lt 5; $attempt++ ) {
        try {
            Copy-Item $built (Join-Path $folder "package.local.overwatch.dll") -Force -ErrorAction Stop
            Copy-Item (Join-Path $assets "materials") (Join-Path $folder "Assets") -Recurse -Force -ErrorAction Stop
            Copy-Item (Join-Path $assets "models") (Join-Path $folder "Assets") -Recurse -Force -ErrorAction Stop
            Write-Host "deployed dll + assets -> $folder"
            break
        }
        catch {
            Start-Sleep -Seconds 2
        }
    }
}

Write-Host "=== deployed copies ==="
Get-ChildItem (Join-Path $Sbox "mounts") -Filter "overwatch*" -Directory | ForEach-Object {
    $dll = Join-Path $_.FullName "package.local.overwatch.dll"
    if ( Test-Path $dll ) {
        $info = Get-Item $dll
        Write-Host ("{0,-14} {1,8} bytes  {2}" -f $_.Name, $info.Length, $info.LastWriteTime)
    }
}
Write-Host ""
Write-Host "Restart sbox.exe for the game to pick it up; the log line '[overwatch] published 4 resources' confirms it."
