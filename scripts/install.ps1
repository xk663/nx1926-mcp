param([ValidateRange(1024,65535)][int]$Port=49527, [ValidateSet('full','compact')][string]$ToolMode='full', [string]$Wheelhouse)
. "$PSScriptRoot\common.ps1"
Initialize-NxBuild
$useUv=Get-Command uv -CommandType Application -ErrorAction SilentlyContinue
if (!(Test-Path -LiteralPath $Py)) {
    if ($useUv) { & $useUv.Source venv --python 3.12 "$Root\.venv" }
    else { py -3.12 -m venv "$Root\.venv" }
    if ($LASTEXITCODE) {throw 'Python 3.12 required'}
}
& $Py -B -c "import sys; sys.exit(sys.version_info[:2] != (3,12) or sys.maxsize < 2**32)"
if ($LASTEXITCODE) {throw 'Expected CPython 3.12 x64 in .venv'}
$flags=@('--require-hashes','--only-binary=:all:')
if ($Wheelhouse) { $flags += @('--no-index','--find-links',(Resolve-Path -LiteralPath $Wheelhouse).Path) }
if ($useUv) { & $useUv.Source pip sync --python $Py @flags "$Root\requirements.lock" }
else {
    & $Py -m ensurepip --upgrade
    if ($LASTEXITCODE) {throw 'pip bootstrap failed'}
    & $Py -m pip install @flags -r "$Root\requirements.lock"
}
if ($LASTEXITCODE) {throw 'Python setup failed'}
& "$PSScriptRoot\build.ps1"
$SecretDir=Join-Path $env:APPDATA 'nx-ai-bridge'
$Token=Join-Path $SecretDir 'token'
New-Item -ItemType Directory -Force -Path $SecretDir | Out-Null
if ((Get-Item $SecretDir).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Reparse point in token directory'}
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
$acl=Get-Acl -LiteralPath $SecretDir
foreach($entry in $acl.Access){ $acl.RemoveAccessRuleAll($entry) }
$acl.SetAccessRuleProtection($true,$false)
$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
if ($PSVersionTable.PSEdition -eq "Core") { [IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]$SecretDir,$acl) } else { [IO.Directory]::SetAccessControl($SecretDir,$acl) }
if (!(Test-Path -LiteralPath $Token)) {
    $bytes=New-Object byte[] 32
    $rng=[Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    [IO.File]::WriteAllText($Token,([BitConverter]::ToString($bytes)).Replace('-','').ToLowerInvariant())
}
if ((Get-Item -LiteralPath $Token).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Invalid token file'}
$fileAcl=Get-Acl -LiteralPath $Token
foreach($entry in $fileAcl.Access){ $fileAcl.RemoveAccessRuleAll($entry) }
$fileAcl.SetAccessRuleProtection($true,$false)
$fileAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'FullControl','Allow'))
if ($PSVersionTable.PSEdition -eq "Core") { [IO.FileSystemAclExtensions]::SetAccessControl([IO.FileInfo]$Token,$fileAcl) } else { [IO.File]::SetAccessControl($Token,$fileAcl) }
if ([IO.File]::ReadAllText($Token).Trim() -notmatch '^[0-9a-f]{64}$') {throw 'Token is invalid'}
$startup="$Root\userdir\startup"
New-Item -ItemType Directory -Path $startup -Force | Out-Null
$deployed=Join-Path $startup 'NxCad.dll'
if (!(Test-Path -LiteralPath $deployed) -or (Get-FileHash $deployed).Hash -ne (Get-FileHash "$Build\NxCad.dll").Hash) {
    Copy-Item -LiteralPath "$Build\NxCad.dll" -Destination $deployed -Force
}
$server="$Root\mcp_server\server.py"
$timeouts=Get-Content -LiteralPath "$Root\mcp_server\timeouts.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$pyLiteral=ConvertTo-Json -InputObject $Py -Compress
$serverLiteral=ConvertTo-Json -InputObject $server -Compress
$config=@"
[mcp_servers.nx1926]
command = $pyLiteral
args = [$serverLiteral]
startup_timeout_sec = $($timeouts.status)
tool_timeout_sec = $($timeouts.host)
env = { NX_BRIDGE_PORT = "$Port", NX_TOOL_MODE = "$ToolMode", PYTHONUTF8 = "1", PYTHONDONTWRITEBYTECODE = "1" }
"@
[IO.File]::WriteAllText("$Build\codex.toml",$config)
[IO.File]::WriteAllText("$Build\codex-compact.toml",$config.Replace('NX_TOOL_MODE = "full"','NX_TOOL_MODE = "compact"'))
$json=@{mcpServers=@{nx1926=@{command=$Py;args=@($server);env=@{NX_BRIDGE_PORT="$Port";NX_TOOL_MODE=$ToolMode;PYTHONUTF8="1";PYTHONDONTWRITEBYTECODE="1"}}}} | ConvertTo-Json -Depth 6
[IO.File]::WriteAllText("$Build\mcp.json",$json)
$config


