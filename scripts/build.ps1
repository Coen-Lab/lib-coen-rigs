param(
    # A workflow repo to try the build in: its pyproject's coen-rigs source becomes a path source to this dev wheel, its
    # CoenRigs pins move to the wheel's version, and it is relocked. Then run its .bonsai\Setup.ps1.
    [string]$Install = '',
    # Runs every test on the build first, as a release does.
    [switch]$Test
)
# A dev build of the committed HEAD: the next release's number with the commit, 1.N.0.dev0+g<sha> (NuGet 1.N.0-dev.g<sha>),
# so it can never equal a release. Builds, packs and checks the wheel in a fresh worktree (scripts\build-steps.ps1), writing
# VERSION only there, and leaves it in dist\. Pushes nothing. Windows PowerShell 5.1:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 [-Install <workflow repo>] [-Test]
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'build-steps.ps1')
(Get-Process -Id $PID).PriorityClass = 'BelowNormal'  # the builds and tests inherit it
$repo = Split-Path -Parent $PSScriptRoot
if (Get-Native git -C $repo status --porcelain --untracked-files=no) { throw "$repo has uncommitted changes: a dev build is of HEAD, named by its commit; commit first" }
$sha = Get-Native git -C $repo rev-parse --short=7 HEAD
$version = "$(Get-NextVersion (Get-Native git -C $repo show HEAD:VERSION)).dev0+g$sha"
"Building coen-rigs $version"
$tree = New-BuildTree $repo $sha -Bonsai:$Test
try { $wheel = Build-Wheel -Tree $tree -Version $version -Out (Join-Path $repo 'dist') -Test:$Test }
finally { Remove-BuildTree $repo $tree }
"Built $wheel"
if ($Install) {
    $workflow = (Resolve-Path $Install).Path
    Set-DevPins -Workflow $workflow -Wheel $wheel -Version $version
    Invoke-Native uv lock --project $workflow
    "$workflow now pins coen-rigs $version (a path source: update-workflows and the push refuse it on main). Run $workflow\.bonsai\Setup.ps1."
}
