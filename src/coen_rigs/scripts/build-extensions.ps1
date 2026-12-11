param(
    # The workflow repository: src\Extensions.csproj, and .bonsai\ with its packages restored.
    [Parameter(Mandatory)][string]$Repo,
    # Where the build goes. Left out, Extensions.dll alone is put in .bonsai\Extensions, where Bonsai loads it at start.
    [string]$Out = ''
)
# The workflow's C# built ahead of time, one copy for every workflow: setup-bonsai.ps1, check-workflow.ps1 and a
# launcher run it from the coen-rigs a workflow pins. Bonsai compiles the scripts itself only when
# src\Extensions\ and src\Extensions.csproj both sit beside the workflow, and that took ~15 s of every start
# (measured on a rig, 30 Nov 2026), so a workflow keeps them in src\TaskLogic\ and Bonsai loads this build instead.
# Exit 0 when built, or when there is nothing to build; 1 when the build failed.
$ErrorActionPreference = 'Stop'
$Repo = (Resolve-Path $Repo).Path
$project = Join-Path $Repo 'src\Extensions.csproj'
$bonsaiDir = Join-Path $Repo '.bonsai'
$installed = Join-Path $bonsaiDir 'Extensions\Extensions.dll'
if (-not (Test-Path $project)) { "build-extensions: no src\Extensions.csproj, nothing to build"; exit 0 }
function Test-CSharp([string]$folder) { @(Get-ChildItem (Join-Path $Repo $folder) -Filter *.cs -Recurse -File -ErrorAction SilentlyContinue).Count -gt 0 }
# Never an old build left behind, whatever happens next: a session would run on the logic it holds, not the source's.
if (-not $Out -and (Test-Path $installed)) { Remove-Item $installed -Force }
$scripts = Test-CSharp 'src\Extensions'
if ($scripts -and (Test-CSharp 'src\TaskLogic')) {
    "build-extensions: both src\Extensions and src\TaskLogic hold C#; keep it in src\TaskLogic only"
    exit 1
}
# Still in src\Extensions: Bonsai compiles it at every start, and a build beside it would clash with the scripts.
if ($scripts -and -not $Out) {
    "build-extensions: Bonsai compiles src\Extensions at each start; move it to src\TaskLogic to build it once here"
    exit 0
}
# NuGet sources: nuget.org and every local folder .bonsai\NuGet.config lists (the lab's packages, in the coen-rigs the
# workflow pins: ..\.venv\Lib\site-packages\coen_rigs\packages), so a lab package new to this machine's NuGet cache is found.
$sources = @('https://api.nuget.org/v3/index.json')
$nugetConfig = Join-Path $bonsaiDir 'NuGet.config'
if (Test-Path $nugetConfig) {
    foreach ($a in ([xml](Get-Content $nugetConfig -Raw)).configuration.packageSources.add) {
        $v = $a.value; if ($v -notmatch '^https?:') { $sources += $(if ([IO.Path]::IsPathRooted($v)) { $v } else { [IO.Path]::GetFullPath((Join-Path $bonsaiDir $v)) }) }
    }
}
$sourceArgs = @($sources | Select-Object -Unique | ForEach-Object { '--source'; $_ })
$bin = if ($Out) { $Out } else { Join-Path ([IO.Path]::GetTempPath()) ('build-extensions-' + (Split-Path $Repo -Leaf)) }
Remove-Item $bin -Recurse -Force -ErrorAction SilentlyContinue
$null = New-Item -ItemType Directory $bin -Force
# C# 5, the language Bonsai compiles the scripts with, so the code still runs as scripts in a workflow that has them.
$log = & { $ErrorActionPreference = 'Continue'; & dotnet build $project -o $bin -nologo -v q -p:LangVersion=5 @sourceArgs 2>&1 | ForEach-Object { "$_" } }
if ($LASTEXITCODE -ne 0) {
    $log | Where-Object { $_ -match 'error' } | Select-Object -Unique | ForEach-Object { "  $_" }
    "build-extensions: src\Extensions.csproj did not build"
    exit 1
}
if (-not $Out) {
    $null = New-Item -ItemType Directory (Split-Path $installed) -Force
    Copy-Item (Join-Path $bin 'Extensions.dll') $installed -Force
    Remove-Item $bin -Recurse -Force -ErrorAction SilentlyContinue
    "build-extensions: built .bonsai\Extensions\Extensions.dll"
}
exit 0
