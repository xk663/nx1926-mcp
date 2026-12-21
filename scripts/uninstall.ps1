param([switch]$RemoveToken)
$ErrorActionPreference='Stop'
$Root=Split-Path -Parent $PSScriptRoot
foreach ($sub in 'userdir\startup\NxCad.dll','build\codex.toml','build\codex-compact.toml','build\mcp.json') {
    $file=Join-Path $Root $sub
    if (Test-Path -LiteralPath $file -PathType Leaf) {
        if ((Get-Item -LiteralPath $file).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw "Refusing link: $file"}
        Remove-Item -LiteralPath $file
    }
}
if ($RemoveToken) {
    $folder=Join-Path $env:APPDATA 'nx-ai-bridge'
    $file=Join-Path $folder 'token'
    if (Test-Path -LiteralPath $file -PathType Leaf) {
        if (((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            ((Get-Item -LiteralPath $file).Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw 'Unexpected token path'}
        Remove-Item -LiteralPath $file
    }
}
'Bridge deployment and generated config samples removed. Existing parts, logs, .venv and host settings retained.'
