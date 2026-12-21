. "$PSScriptRoot\common.ps1"
$csc=Resolve-NxCompiler
& $csc /nologo /codepage:65001 /platform:x64 /t:exe "/out:$build\PathChecks.exe" "$root\bridge\Paths.cs" "$root\tests\PathChecks.cs"
if ($LASTEXITCODE) {throw 'Path check build failed'}
$junction=Get-ChildItem -LiteralPath $env:USERPROFILE -Directory -Force -Attributes ReparsePoint | Where-Object LinkType -eq 'Junction' | Select-Object -First 1
if ($junction){ & "$build\PathChecks.exe" $build $junction.FullName } else { & "$build\PathChecks.exe" $build }
if ($LASTEXITCODE) {throw 'Path validation failed'}
