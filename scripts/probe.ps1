. "$PSScriptRoot\common.ps1"
$env:NX_MCP_DLL = "$Build\Probe.dll"
$env:NX_MCP_PROBE = "$Root\artifacts\probe-$(Get-Date -Format yyyyMMdd-HHmmssfff).txt"
Build-NxLibrary $env:NX_MCP_DLL @("$PSScriptRoot\Probe.cs")
try { Invoke-NxJournal "$PSScriptRoot\probe_journal.cs" }
finally { if (Test-Path $env:NX_MCP_PROBE) {Get-Content $env:NX_MCP_PROBE -Encoding UTF8} }
if ((Get-Content $env:NX_MCP_PROBE -Raw) -notmatch '(?s)dll session=.*journal .*bodies=1') {throw 'Verify NX probe log'}
