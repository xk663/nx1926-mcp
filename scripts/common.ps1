$ErrorActionPreference = 'Stop'
$Root = Split-Path $PSScriptRoot -Parent
$Py = "$Root\.venv\Scripts\python.exe"
$Build = Join-Path $Root build
New-Item -ItemType Directory -Force -Path $Build | Out-Null
function Resolve-NxCompiler {
    if ($env:NX_CSC) {return (Get-Item -LiteralPath $env:NX_CSC).FullName}
    $runtime = [Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()
    $candidates = @((Join-Path $runtime 'csc.exe'), "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe")
    $command = Get-Command csc.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { $candidates += $command.Source }
    foreach ($path in $candidates) { if (Test-Path -LiteralPath $path -PathType Leaf) { return $path } }
    throw 'Set NX_CSC to the .NET Framework C# compiler (csc.exe).'
}
function Resolve-NxInstallation {
    $bases = @($env:UGII_BASE_DIR)
    if ($env:UGII_ROOT_DIR) { $bases += Split-Path -Parent $env:UGII_ROOT_DIR.TrimEnd('\') }
    $bases += @("$env:ProgramFiles\Siemens\NX1926", "$env:ProgramFiles\Siemens\NX 1926")
    if ($env:NX1926_ROOT) { $bases = @($env:NX1926_ROOT) }
    foreach ($path in $bases) {
        if (!$path) {continue}
        $base=$path.TrimEnd('\','/')
        if ((Split-Path -Leaf $base) -ieq 'NXBIN') { $base=Split-Path -Parent $base }
        $assembly=Get-Item -LiteralPath "$base\NXBIN\managed\NXOpen.dll" -ErrorAction SilentlyContinue
        if ($assembly -and $assembly.VersionInfo.FileMajorPart -eq 1926) {return (Resolve-Path -LiteralPath $base).Path}
    }
    throw 'Set NX1926_ROOT or UGII_BASE_DIR to an NX 1926 installation with NXBIN\managed\NXOpen.dll.'
}
function Initialize-NxBuild {
    $script:NxBase=Resolve-NxInstallation
    $script:Bin=Join-Path $script:NxBase 'NXBIN'
    $script:Managed=Join-Path $script:Bin 'managed'
    New-Item -ItemType Directory -Force -Path "$Root\artifacts" | Out-Null
}
function Test-NxCatalog {
    if (!(Test-Path -LiteralPath $Py -PathType Leaf)) {throw 'Run scripts/install.ps1 to prepare Python 3.12.'}
    & $Py -B -X utf8 "$PSScriptRoot\catalog.py" --check
    if ($LASTEXITCODE) {throw 'Contract validation failed'}
}
function Build-NxLibrary([string]$OutFile,[string[]]$Files) {
    Initialize-NxBuild
    $Csc=Resolve-NxCompiler
    if ($Files -contains "$Root\bridge\Cad.cs") {Test-NxCatalog}
    $refs = foreach ($lib in 'NXOpen','NXOpen.UF','NXOpenUI','NXOpen.Utilities','Newtonsoft.Json') {
        $dll = Get-Item -LiteralPath "$Managed\$lib.dll"
        if ($lib -like 'NXOpen*' -and $dll.VersionInfo.FileMajorPart -ne 1926) {throw "Expected NX 1926: $dll"}
        "/reference:$dll"
    }
    if ($OutFile -like "*Harness-*.dll") { $refs += "/define:TEST_HARNESS" }
    & $Csc /nologo /t:library /platform:x64 /optimize+ /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$OutFile" @refs @Files
    if ($LASTEXITCODE) { throw 'C# build failed' }
}
function Invoke-NxJournal([string]$File) {
    Initialize-NxBuild
    $oldBase=$env:UGII_BASE_DIR
    $oldPath=$env:PATH
    try {
        $env:UGII_BASE_DIR=$NxBase
        $env:PATH = "$Bin;$Managed;$oldPath"
        & "$Bin\run_journal.exe" $File
        if ($LASTEXITCODE) { throw "run_journal failed $LASTEXITCODE" }
    } finally { $env:UGII_BASE_DIR=$oldBase; $env:PATH=$oldPath }
}
