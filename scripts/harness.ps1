param([ValidateRange(1024,65535)][int]$Port=49528)
. "$PSScriptRoot\common.ps1"
$env:NX_BRIDGE_PORT="$Port"
$env:NX_TEST_ACTIVE="$Build\test-$Port.active"
$env:NX_TEST_DLL="$Build\Harness-$Port.dll"
$files=@((Get-ChildItem "$Root\bridge\*.cs").FullName) + @("$Root\tests\Harness.cs")
Build-NxLibrary $env:NX_TEST_DLL $files
Set-Content $env:NX_TEST_ACTIVE 'Remove this file to end the headless session'
try { Invoke-NxJournal "$Root\tests\start_harness.cs" }
finally { Remove-Item -LiteralPath $env:NX_TEST_ACTIVE -Force -ErrorAction SilentlyContinue }
