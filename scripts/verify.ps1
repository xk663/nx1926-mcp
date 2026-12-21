param([switch]$Real,[switch]$Performance,[ValidateRange(1024,65535)][int]$Port=49527,[switch]$NativeStudy)
if ($NativeStudy -and $Real) {throw 'Run -NativeStudy and -Real in separate initially empty NX sessions.'}
. "$PSScriptRoot\common.ps1"
$prevPort=$env:NX_BRIDGE_PORT
$prevBase=$env:UGII_BASE_DIR
$env:NX_BRIDGE_PORT="$Port"
Push-Location -LiteralPath $Root
try {
    Test-NxCatalog
    $csc=Resolve-NxCompiler
    & $csc /nologo /codepage:65001 /platform:x64 /t:exe "/out:$Build\Rules.exe" "$Root\bridge\GeometryRules.cs" "$Root\bridge\DesignReview.cs" "$Root\bridge\SessionIds.cs" "$Root\bridge\Operations.g.cs" "$Root\tests\Rules.cs"
    if ($LASTEXITCODE) {throw 'C# rules build failed'}
    & "$Build\Rules.exe" $Build
    if ($LASTEXITCODE) {throw 'C# rules failed'}
    & $Py -B -X utf8 -m pytest -q -p no:cacheprovider tests
    if ($LASTEXITCODE) {throw "Mock tests failed"}
    & "$PSScriptRoot\check-paths.ps1"
    if ($Real -or $NativeStudy) {
        Initialize-NxBuild
        $env:UGII_BASE_DIR=$NxBase
        $cases=@('fem_mesh','acceptance','modeling','drafting','templates','annotations','composite','material_frames','wire','p0','workflow_parts','p1','round_features','brep','datums','drawing_plan','welds','leader_layout','thread_drawing','assembly','occurrences','deep_assembly','parts_list','surfaces','loft','surface_checks','design_checks','modules','drilling','chamfer_milling','static_plate')
        # Each FEM suite needs its own initially empty NX session.
        if ($NativeStudy) { $cases=@('native_static','library_tool') }
        $run=[Guid]::NewGuid().ToString('N')
        $logs=if ($env:NX_TEST_LOG_DIR) { $env:NX_TEST_LOG_DIR } else { "$Root\artifacts" }
        if ($Performance){$cases+='benchmark'}
        foreach ($case in $cases) {
            & $Py -B -X utf8 "tests\$case.py" | Tee-Object -FilePath "$logs\$case-$run.log"
            if ($LASTEXITCODE) {throw "$case failed"}
        }
    }
} finally {
    Pop-Location
    $env:NX_BRIDGE_PORT=$prevPort
    $env:UGII_BASE_DIR=$prevBase
}
