param([switch]$Rebuild)
. "$PSScriptRoot\common.ps1"
Initialize-NxBuild
$Csc=Resolve-NxCompiler
$files=@((Get-ChildItem "$Root\bridge\*.cs" | Sort-Object Name).FullName)
$inputs=$files + @("$PSScriptRoot\common.ps1",$Csc) + @((Get-ChildItem "$Managed\NXOpen*.dll","$Managed\Newtonsoft.Json.dll").FullName)
$stamp="$Build\NxCad.sha256"
$out="$Build\NxCad.dll"
$fingerprint=(Get-FileHash -LiteralPath $inputs -Algorithm SHA256).Hash -join '-'
$cached=Test-Path -LiteralPath $out
if($cached) { $signature=$fingerprint+'-'+(Get-FileHash -LiteralPath $out).Hash }
if ($Rebuild -or !$cached -or !(Test-Path $stamp) -or (Get-Content -Raw $stamp) -ne $signature) {
    Build-NxLibrary $out $files
    [IO.File]::WriteAllText($stamp,$fingerprint+'-'+(Get-FileHash -LiteralPath $out).Hash)
} else {Test-NxCatalog}
Get-Item $out | Select-Object FullName,Length,LastWriteTime
