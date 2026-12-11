param(
    # Everything but the release itself: the checks (a refusal is said, not thrown), the build, every test, the wheel
    # and its check, and the version commit in the throwaway worktree. No tag, no push, no GitHub release, no workflow update.
    [switch]$DryRun,
    # Releases within 90 minutes of the last release, and is passed to update-workflows. Only on the release owner's word.
    [switch]$Force,
    # One-off, for the first CoenRigs release: passed to update-workflows, which runs its restructure of the workflow repos
    # (its workflows\to-coen-rigs.ps1, driven by this repo's scripts\to-coen-rigs.json).
    [switch]$ToCoenRigs,
    # The workflow update that takes the release to the workflows. Empty for the one in the setup tool's sibling clone.
    [string]$UpdateWorkflows = ''
)
# One release of coen-rigs, Python and C# together, at the next 1.N.0 (plan section 1.4). From a clean main equal to
# origin/main, at most once every 90 minutes:
#   1. the checks; 2. in a fresh worktree, VERSION set, one build, every test; 3. the packages packed into the wheel;
#   4. the wheel's contents checked and the version committed there, the tree removed; 5. the commit tagged v1.N.0,
#   main and the tag pushed atomically;
#   6. the GitHub release made with the wheel, its digest checked; 7. update-workflows run.
# The commit goes straight to main, so it needs the ruleset bypass (the release owner). Windows PowerShell 5.1:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release.ps1 [-DryRun] [-Force] [-ToCoenRigs]
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'build-steps.ps1')
(Get-Process -Id $PID).PriorityClass = 'BelowNormal'  # the builds and tests inherit it
$repo = Split-Path -Parent $PSScriptRoot
$GitHubRepo = 'Coen-Lab/lib-coen-rigs'  # every gh call names it: the clone also has upstream, and no gh default repo
$updateWorkflows = if ($UpdateWorkflows) { $UpdateWorkflows } else { Join-Path (Split-Path -Parent $repo) 'app-rig-setup\workflows\update-workflows.ps1' }
function Stop-Release([string]$why) { if ($DryRun) { "Dry run: a release would stop here: $why" } else { throw $why } }

# 1. The checks.
Invoke-Native git -C $repo fetch --tags origin
if (Get-Native git -C $repo status --porcelain) { throw "$repo has changes or untracked files: release from a clean checkout" }
$branch = Get-Native git -C $repo rev-parse --abbrev-ref HEAD
if ($branch -ne 'main') { Stop-Release "$repo is on $branch, not main" }
$head = Get-Native git -C $repo rev-parse HEAD
if ($head -ne (Get-Native git -C $repo rev-parse origin/main)) { Stop-Release "HEAD is not origin/main: pull or push first" }
$origin = Get-Native git -C $repo config --get remote.origin.url
if (-not (Test-OriginIs $origin $GitHubRepo)) { Stop-Release "origin is $origin, not $($GitHubRepo): the repo must be renamed first, then git remote set-url origin https://github.com/$GitHubRepo" }
$refusal = Get-ReleaseRefusal -Repo $repo
if ($refusal -and $Force) { "-Force: $refusal" } elseif ($refusal) { Stop-Release $refusal }
if (-not (Test-Path $updateWorkflows)) { Stop-Release "no $updateWorkflows to take the release to the workflows" }
$released = Get-Native git -C $repo show HEAD:VERSION
$next = Get-NextVersion $released
$tags = @((Get-Native git -C $repo tag --list 'v[1-9]*') -split "`n" | Where-Object { $_ })
if ($released -eq '0.0.0') {
    if ($tags.Count) { throw "VERSION is 0.0.0, yet release tags exist ($($tags -join ', '))" }
} else {
    if ($tags -contains "v$released") { & git -C $repo merge-base --is-ancestor "v$released" HEAD }
    if (-not ($tags -contains "v$released") -or $LASTEXITCODE -ne 0) { throw "VERSION is $released, and v$released is not a tag HEAD comes from" }
}
if (($tags -contains "v$next") -or (Get-Native git -C $repo ls-remote --tags origin "refs/tags/v$next")) { throw "v$next already exists" }
$auth = Get-NativeResult gh auth status --hostname github.com
if ($auth.Exit -ne 0) { Stop-Release "gh is not signed in to github.com (gh auth login): $($auth.Said)" }
try { if (Test-GitHubRelease $GitHubRepo "v$next") { Stop-Release "$GitHubRepo already has a GitHub release v$next" } } catch { Stop-Release "$_" }
"Releasing coen-rigs $next (after $released) from $head"

# 2 to 4. Build, test, pack, wheel and its check, in a fresh worktree, and the version committed there. The wheel goes
# to the checkout's dist\ and the commit is in the shared object store, so the tree goes before anything is pushed.
$tree = New-BuildTree $repo $head -Bonsai
try {
    $wheel = Build-Wheel -Tree $tree -Version $next -Out (Join-Path $repo 'dist') -Test
    Invoke-Native git -C $tree commit -q -m "Release $next" -- VERSION
    $commit = Get-Native git -C $tree rev-parse HEAD
} finally {
    try { Remove-BuildTree $repo $tree } catch { Write-Warning "the build worktree stays ($_): git worktree remove --force $tree once nothing holds it" }
}
$digest = Get-FileDigest $wheel
$name = Split-Path -Leaf $wheel
$url = "https://github.com/$GitHubRepo/releases/download/v$next/$name"
$flags = @(); if ($Force) { $flags += '-Force' }; if ($ToCoenRigs) { $flags += '-ToCoenRigs' }
if ($DryRun) {
    "Dry run: built, tested and checked $wheel ($digest); committed VERSION $next as $commit in the worktree, now removed."
    "Dry run: a release would now tag v$next, push main and the tag, create the GitHub release with $name, and run $updateWorkflows $($flags -join ' ')."
    return
}

# 5. The version tagged, main and the tag pushed atomically from the checkout. After the push only the GitHub release,
# its digest check and the workflow update remain; anything else warns and goes on.
Invoke-Native git -C $repo tag -a "v$next" -m "coen-rigs $next" $commit
Invoke-Native git -C $repo push --atomic origin "$($commit):refs/heads/main" "refs/tags/v$next"
$merge = Get-NativeResult git -C $repo merge -q --ff-only $commit
if ($merge.Exit -ne 0) { Write-Warning "the checkout stays behind the release commit ($($merge.Said)): git pull --ff-only" }

# 6. The GitHub release, its asset checked against the wheel built here.
Invoke-Native gh release create "v$next" $wheel --repo $GitHubRepo --verify-tag --title "coen-rigs $next" --notes "Pin it under [tool.uv.sources]: coen-rigs = { url = '$url' }. Wheel $digest"
$published = @((Get-Native gh api "repos/$GitHubRepo/releases/tags/v$next" | ConvertFrom-Json).assets | Where-Object { $_.name -eq $name } | ForEach-Object { $_.digest })
if ($published.Count -ne 1 -or $published[0] -ne $digest) { throw "v$next's asset $name has digest '$published', not the local $($digest): delete nothing; find out why" }
"Released coen-rigs $($next): $url"

# 7. The workflows.
& powershell -NoProfile -ExecutionPolicy Bypass -File $updateWorkflows @flags
if ($LASTEXITCODE -ne 0) { throw "update-workflows exited $LASTEXITCODE; v$next is out: run $updateWorkflows $($flags -join ' ') again" }
