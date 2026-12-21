param(
    [Parameter(Mandatory=$true)][string]$Source,
    [string]$Name
)
$ErrorActionPreference = 'Stop'
$inputFile=Get-Item -LiteralPath $Source -ErrorAction Stop
if($inputFile.PSIsContainer -or $inputFile.Extension -ine '.prt' -or ($inputFile.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Select a regular local NX drawing sheet template (.prt)'
}
if(!$Name) { $Name=$inputFile.Name }
if($Name -cnotmatch '\A[a-zA-Z0-9_\u4e00-\u9fff-][a-zA-Z0-9_\u4e00-\u9fff -]{0,79}\.prt\z' -or
   $Name -match '\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9]) *\.') {
    throw "Invalid name. Use -Name frame_A3.prt"
}
$targetDir=Join-Path $env:LOCALAPPDATA 'nx-ai-bridge\parts'
foreach ($dir in @($inputFile.Directory,[IO.DirectoryInfo]$targetDir)) {
    for($d=$dir;$null -ne $d;$d=$d.Parent) {
        if($d.Exists -and ($d.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Reparse point in path' }
    }
}
[void][IO.Directory]::CreateDirectory($targetDir)
$target=Join-Path $targetDir $Name
[IO.File]::Copy($inputFile.FullName,$target,$false)
if((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $inputFile.FullName).Hash) {
    throw 'Copy verification failed. Do not use the file.'
}
[pscustomobject]@{template='company';template_file=$Name;path=$target}
