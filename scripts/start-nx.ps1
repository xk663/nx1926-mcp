param([ValidateRange(1024,65535)][int]$Port=49527)
. "$PSScriptRoot\common.ps1"
Initialize-NxBuild
if (!(Test-Path "$Root\userdir\startup\NxCad.dll")) {throw 'Run install.ps1 first'}
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {throw "Port $Port in use. Use existing NX session or select another port."}
$prevBase=$env:UGII_BASE_DIR
$prevDir=$env:UGII_USER_DIR
$prevPort=$env:NX_BRIDGE_PORT
try {
    $env:UGII_BASE_DIR=$NxBase
    $env:UGII_USER_DIR="$Root\userdir"
    $env:NX_BRIDGE_PORT="$Port"
    $nx=Start-Process -FilePath "$Bin\ugraf.exe" -WorkingDirectory "$Root\artifacts" -PassThru -WindowStyle Normal
    "Interactive NX PID $($nx.Id), port $Port"
} finally {
    $env:UGII_BASE_DIR=$prevBase
    $env:UGII_USER_DIR=$prevDir
    $env:NX_BRIDGE_PORT=$prevPort
}
