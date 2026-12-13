# Run a C# snippet inside the running s&box editor through sbox-cli (Windows PowerShell 5.1 safe).
# The JSON payload has to reach the CLI with its quotes intact, so the argument line is built by
# hand and the process is started through ProcessStartInfo instead of the shell.
# NB: $Pid is a read-only automatic variable in PowerShell, so the parameter is called -Instance.
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [string]$Instance = "2464",
    [string]$Tool = "run_csharp",
    [string]$Json = $null
)

$cli = 'C:\Program Files (x86)\Steam\steamapps\common\sbox\bin\managed\sbox-cli.exe'
$full = (Resolve-Path -LiteralPath $Path).Path
if ( $null -eq $Json -or $Json -eq "" ) {
    $Json = '{"path":"' + $full.Replace( '\', '/' ) + '"}'
}

$ps = New-Object System.Diagnostics.ProcessStartInfo
$ps.FileName = $cli
$ps.Arguments = '--connect ' + $Instance + ' --call ' + $Tool + ' "' + $Json.Replace( '"', '\"' ) + '"'
$ps.RedirectStandardOutput = $true
$ps.RedirectStandardError = $true
$ps.UseShellExecute = $false
$ps.StandardOutputEncoding = [System.Text.Encoding]::UTF8
$ps.StandardErrorEncoding = [System.Text.Encoding]::UTF8

$proc = [System.Diagnostics.Process]::Start( $ps )
$out = $proc.StandardOutput.ReadToEnd()
$err = $proc.StandardError.ReadToEnd()
$proc.WaitForExit()

if ( $out ) { Write-Output $out.TrimEnd() }
if ( $err ) { Write-Host $err.TrimEnd() -ForegroundColor DarkYellow }
exit $proc.ExitCode
