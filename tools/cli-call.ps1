# Calls one sbox-cli MCP tool with JSON arguments read from a file.
#
# Passing JSON through PowerShell's native-argument quoting is unreliable (Windows PowerShell strips
# the quotes and the CLI then rejects the argument), so the JSON always comes from a file and the
# argument line is built by hand for ProcessStartInfo.
#
#   .\cli-call.ps1 -Instance 22304 -Tool search_tools -JsonPath .\lab\call.json
#   .\cli-call.ps1 -Tool editor_status
param(
    [Parameter(Mandatory = $true)][string]$Tool,
    [string]$Instance = "",
    [string]$JsonPath = "",
    [string]$Project = ""
)

$cli = 'C:\Program Files (x86)\Steam\steamapps\common\sbox\bin\managed\sbox-cli.exe'
$json = '{}'
if ( $JsonPath -ne "" ) {
    $json = [System.IO.File]::ReadAllText( (Resolve-Path -LiteralPath $JsonPath).Path )
    $json = $json.Trim()
    if ( $json -eq "" ) { $json = '{}' }
}

$arguments = ''
if ( $Instance -ne "" ) { $arguments += '--connect ' + $Instance + ' ' }
elseif ( $Project -ne "" ) { $arguments += '--project ' + $Project + ' ' }
$arguments += '--call ' + $Tool + ' "' + $json.Replace( '\', '\\' ).Replace( '"', '\"' ) + '"'

$ps = New-Object System.Diagnostics.ProcessStartInfo
$ps.FileName = $cli
$ps.Arguments = $arguments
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
