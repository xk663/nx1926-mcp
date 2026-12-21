param([string[]] $Queries)
. "$PSScriptRoot\common.ps1"
Initialize-NxBuild
$dir = $Managed
$libs = foreach ($name in 'NXOpen.Utilities','NXOpen','NXOpen.UF','NXOpenUI') {
    [Reflection.Assembly]::LoadFrom("$dir\$name.dll")
}
foreach ($q in $Queries) {
    $name,$pattern = $q -split ':',2
    foreach ($lib in $libs) {
        $type = $lib.GetType("NXOpen.$name")
        if ($type) {
            "<$name>"
            if ($type.IsEnum) { [Enum]::GetNames($type) -join ','; continue }
            $type.GetMembers() | Where-Object { $_.Name -match $pattern -and $_.Name -notmatch '^(get_|set_)' } | ForEach-Object ToString
        }
    }
}
if (!$Queries) {
    $libs[1].CustomAttributes | Where-Object AttributeType -Match TargetFramework | ForEach-Object ToString
    $libs[1].GetReferencedAssemblies() | ForEach-Object FullName
}
