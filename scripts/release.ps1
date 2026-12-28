param(
    # Which part of MAJOR.MINOR.PATCH this release raises, always said: patch for fixes and small changes with no new
    # interface (1.8.0 to 1.8.1), minor for new features (1.8.1 to 1.9.0), major for changes that break older workflows
    # or rig.yml files (1.9.0 to 2.0.0). Still required on a run that finishes a pushed release, which ignores it and keeps
    # that release's number.
    [ValidateSet('patch', 'minor', 'major')][string]$Bump = '',
    # Everything but the release itself: the checks (a refusal is said, not thrown), the build, every test, the wheel
    # and its check, the version commit in the throwaway worktree, then update-workflows' own rehearsal against that wheel
    # (-DryRun -TestWheel: every workflow's checks and tests, about 15 minutes, nothing committed, pushed or written on
    # the share), the way to try a release by hand, and the refresh's plan (refresh-local-clones.ps1 -DryRun). No tag,
    # no push, no GitHub release, no workflow update.
    [switch]$DryRun,
    # Publishes without the workflow update: no check of update-workflows and no call after the publish.
    # The run ends by printing the update-workflows line to run later. For a release the consumer apps must lock before
    # the workflows move.
    [switch]$PublishOnly,
    # The workflow update that takes the release to the workflows. Empty for the one in the setup tool's sibling clone.
    [string]$UpdateWorkflows = ''
)
# One release of coen-rigs, Python and C# together, at the next MAJOR.MINOR.PATCH (-Bump). From a clean main equal to
# origin/main:
#   1. the checks, then NuGet's cached coenrigs.* packages at the new version removed; 2. in a fresh worktree, VERSION
#   set, one build, every test; 3. the packages packed into the wheel; 4. the wheel's contents checked and the version
#   committed there, the tree removed (-DryRun: then update-workflows rehearsed on the wheel, -DryRun -TestWheel);
#   5. the commit tagged vM.M.P (the wheel's sha256 in the tag's message), main and the tag pushed atomically;
#   6. the GitHub release made with the wheel, its digest checked; 7. update-workflows run (-PublishOnly: its line
#   printed), which checks each workflow and leaves one that fails unmoved: the run then ends non-zero naming each;
#   8. this machine's own clones refreshed (scripts\refresh-local-clones.ps1: lib's .venv and the workflow clones beside
#      the lab root, which the release leaves stale); a failure there is said with the line to rerun, never thrown.
# Everything that can fail before the publish happens before the push; a failed push leaves the checkout as it was.
# A run reads the last release's GitHub state first. Pushed but with no GitHub release, or published without its wheel:
# this run finishes it with dist\'s wheel when its sha256 is the tag's, then checks the digest and runs update-workflows.
# A leftover draft, or an asset whose digest is not the tag's: refused, with what to do. Published with the tag's digest
# and HEAD at its tag: nothing to release (the refusal names the update-workflows line to rerun).
# The commit goes straight to main, so it needs the ruleset bypass (the release owner). Windows PowerShell 5.1:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release.ps1 -Bump patch|minor|major [-DryRun] [-PublishOnly]
$ErrorActionPreference = 'Stop'
if (-not $Bump) { throw '-Bump is required: patch (fixes and small changes, no new interface), minor (new features) or major (breaks older workflows or rig.yml files)' }
. (Join-Path $PSScriptRoot 'build-steps.ps1')
(Get-Process -Id $PID).PriorityClass = 'BelowNormal'  # the builds and tests inherit it
$repo = Split-Path -Parent $PSScriptRoot
# Step 8's refresh of this machine's own clones (refresh-local-clones.ps1, told this clone); its exit code. The tests' stub replaces it.
$refreshLine = "powershell -NoProfile -ExecutionPolicy Bypass -File $(Join-Path $PSScriptRoot 'refresh-local-clones.ps1') -LibCoenRigs $repo"
function Invoke-LocalRefresh {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'refresh-local-clones.ps1') -LibCoenRigs $repo | Out-Host
    $LASTEXITCODE
}
$GitHubRepo = 'Coen-Lab/lib-coen-rigs'  # every gh call names it: a clone may still have an upstream remote, and no gh default repo
# Tests only (tests\test_release_scripts.py): COEN_RIGS_RELEASE_TEST_STUB names a script, dot-sourced here, that stands
# in for the build. Taken only when origin pushes to a path that is not GitHub and the gh first on the PATH sits beside
# the script, so a stub build can never reach GitHub.
if ($env:COEN_RIGS_RELEASE_TEST_STUB) {
    $stub = $env:COEN_RIGS_RELEASE_TEST_STUB
    $pushUrl = Get-Native git -C $repo remote get-url --push origin
    $gh = (Get-Command gh -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if ($pushUrl -match 'github\.com' -or -not $gh -or (Split-Path -Parent $gh) -ne (Split-Path -Parent $stub)) {
        throw "COEN_RIGS_RELEASE_TEST_STUB is set (origin pushes to $pushUrl, gh is $gh): it is for the tests only; unset it"
    }
    . $stub
}
$updateWorkflows = if ($UpdateWorkflows) { $UpdateWorkflows } else { Join-Path (Split-Path -Parent $repo) 'app-rig-setup\workflows\update-workflows.ps1' }
# Passed to update-workflows: this clone, so it reads the lib that released, not the one beside it.
$flags = @('-LibCoenRigs', $repo)
$updateLine = (@('powershell -NoProfile -ExecutionPolicy Bypass -File', $updateWorkflows) + $flags) -join ' '
$update = if ($PublishOnly) { 'print the workflow update line' } else { "run $updateWorkflows $($flags -join ' '), then refresh this machine's own clones" }
function Stop-Release([string]$why) { if ($DryRun) { "Dry run: a release would stop here: $why" } else { throw $why } }
# GitHub's release $tag (Get-GitHubRelease); $null, said, when gh cannot tell in a dry run.
function Get-Release([string]$tag) { try { Get-GitHubRelease $GitHubRepo $tag (Get-WheelName $tag.Substring(1)) } catch { Stop-Release "$_" | Out-Host; $null } }

# 1. The checks, the local ones first.
Invoke-Native git -C $repo fetch --tags origin
if (Get-Native git -C $repo status --porcelain) { throw "$repo has changes or untracked files: release from a clean checkout" }
$branch = Get-Native git -C $repo rev-parse --abbrev-ref HEAD
if ($branch -ne 'main') { Stop-Release "$repo is on $branch, not main" }
$head = Get-Native git -C $repo rev-parse HEAD
if ($head -ne (Get-Native git -C $repo rev-parse origin/main)) { Stop-Release "HEAD is not origin/main: pull or push first" }
$origin = Get-Native git -C $repo config --get remote.origin.url
if (-not (Test-OriginIs $origin $GitHubRepo)) { Stop-Release "origin is $origin, not $($GitHubRepo): git remote set-url origin https://github.com/$GitHubRepo" }
if (-not $PublishOnly) {
    if (-not (Test-Path $updateWorkflows)) { Stop-Release "no $updateWorkflows to take the release to the workflows" }
    else { foreach ($why in Get-UpdateWorkflowsRefusals $updateWorkflows) { Stop-Release $why } }
}
foreach ($tag in Get-LocalOnlyTags -Repo $repo) { Stop-Release "$tag is a tag here but not on origin, left by a release stopped before its push: git tag -d $tag" }
# The active account only: without --active, any bad stored account fails the check.
$auth = Get-NativeResult gh auth status --active --hostname github.com
if ($auth.Exit -ne 0) { Stop-Release "gh's active account is not signed in to github.com (gh auth login): $($auth.Said)" }
# The last release's GitHub state first: one pushed but not fully published is finished (create or upload), a draft or a
# wrong asset stops the run, and a published one with its tag's digest is done.
$last = Get-LastRelease $repo
$finish = ''
$state = if ($last) { Get-Release $last }
if ($state) {
    $tagDigest = Get-TagDigest -Repo $repo -Tag $last
    $lastName = Get-WheelName $last.Substring(1)
    $never = "never run update-workflows for $last"
    if ($state.State -eq 'none') { $finish = 'create'; "$last is on origin's main with no GitHub release: finishing it" }
    elseif ($state.State -eq 'draft') {
        Stop-Release "GitHub has a draft release $last, left by a failed publish: delete it with gh release delete $last --repo $GitHubRepo --yes (not --cleanup-tag: the tag stays), then run this again"
        $finish = 'create'
    } elseif (-not $state.Digest -and $state.Immutable) {
        Stop-Release "$last is published without $lastName and is immutable; GitHub's docs do not say an immutable release takes a new asset. Try gh release upload $last dist\$lastName --repo $GitHubRepo by hand, then run this again. If GitHub refuses, $last cannot carry its wheel: $never"
    } elseif (-not $state.Digest) { $finish = 'upload'; "$last is published without $($lastName): finishing it" }
    elseif ($state.Digest -ne $tagDigest) {
        Stop-Release "$last's asset $lastName has digest $($state.Digest), not the $tagDigest its tag records: $never; delete nothing and find out why"
    } elseif ((Get-Native git -C $repo rev-parse "$last^{commit}") -eq $head) {
        Stop-Release "HEAD is $last, released with its tag's digest: nothing new to release (to take it to the workflows, run on its own: $updateLine)"
    }
}
if ($finish) {
    # Only the wheel the release built may finish it (a rebuild is not the same bytes).
    $next = $last.Substring(1)
    $wheel = Join-Path $repo "dist\$lastName"
    $digest = $tagDigest
    if (-not (Test-Path $wheel)) { Stop-Release "no $wheel, the wheel $last built ($digest): put it there; a rebuild is not the same bytes" }
    elseif ((Get-FileDigest $wheel) -ne $digest) { Stop-Release "$wheel is $(Get-FileDigest $wheel), not the $digest $last's tag records: put the wheel $last built there; a rebuild is not the same bytes" }
} else {
    $released = Get-Native git -C $repo show HEAD:VERSION
    $next = Get-NextVersion $released $Bump
    $tags = @((Get-Native git -C $repo tag --list --sort=-v:refname 'v[1-9]*') -split "`n" | Where-Object { $_ })
    if ($released -eq '0.0.0') {
        if ($tags.Count) { throw "VERSION is 0.0.0, yet release tags exist ($($tags -join ', ')): set VERSION to the newest release tag's version, $($tags[0].Substring(1))" }
    } else {
        if ($tags -contains "v$released") { & git -C $repo merge-base --is-ancestor "v$released" HEAD }
        if (-not ($tags -contains "v$released") -or $LASTEXITCODE -ne 0) { throw "VERSION is $released, and v$released is not a tag HEAD comes from" }
    }
    if (($tags -contains "v$next") -or (Get-Native git -C $repo ls-remote --tags origin "refs/tags/v$next")) { throw "v$next already exists" }
    $taken = Get-Release "v$next"
    if ($taken -and $taken.State -ne 'none') { Stop-Release "$GitHubRepo already has a GitHub release v$next ($($taken.State))" }
    "Releasing coen-rigs $next (after $released) from $head"

    # 2 to 4. Build, test, pack, wheel and its check, in a fresh worktree, and the version committed there. The wheel goes
    # to the checkout's dist\ and the commit is in the shared object store, so the tree goes before anything is pushed.
    foreach ($cached in Remove-CachedPackages $next) { "Removed NuGet's cached $cached, so the build restores its own packages" }
    # Every test runs: one that needs what a rig has (the Spinnaker SDK, a display with OpenGL 3.3, ffmpeg) fails here
    # where CI skips it (CoenRigs.Tests' RequiredHardware, the Python video tests' ffmpeg_missing), so a release never
    # passes on tests that did not run.
    $env:COENRIGS_REQUIRE_HARDWARE = '1'
    $tree = New-BuildTree $repo $head -Bonsai
    try {
        $wheel = Build-Wheel -Tree $tree -Version $next -Out (Join-Path $repo 'dist') -Test
        Assert-OnlyVersionChanged $tree
        Invoke-Native git -C $tree commit -q -m "Release $next" -- VERSION copier.yml
        $commit = Get-Native git -C $tree rev-parse HEAD
    } finally {
        try { Remove-BuildTree $repo $tree } catch { Write-Warning "the build worktree stays ($_): git worktree remove --force $tree once nothing holds it" }
    }
    $digest = Get-FileDigest $wheel
    # 4b. A dry run only: the workflow update rehearsed on this wheel (about 15 minutes, and the network). A real release
    # does not: its update checks each workflow again and leaves one that fails unmoved (step 7).
    if ($DryRun -and -not $PublishOnly -and (Test-Path $updateWorkflows)) {
        & powershell -NoProfile -ExecutionPolicy Bypass -File $updateWorkflows -DryRun -TestWheel $wheel -LibCoenRigs $repo | Out-Host
        if ($LASTEXITCODE -ne 0) { "Dry run: update-workflows' rehearsal on $(Split-Path -Leaf $wheel) exited $LASTEXITCODE (above): a release would leave the workflows that fail unmoved" }
    }
}
$name = Split-Path -Leaf $wheel
$url = "https://github.com/$GitHubRepo/releases/download/v$next/$name"
if ($DryRun) {
    if ($finish) { "Dry run: a release would now $(if ($finish -eq 'create') { 'create the GitHub release' } else { 'upload to the GitHub release' }) $last with $wheel ($digest), check its digest and $update." }
    else {
        "Dry run: built, tested and checked $wheel ($digest); committed VERSION $next as $commit in the worktree, now removed."
        "Dry run: a release would now tag v$next, push main and the tag, create the GitHub release with $name, and $update."
    }
    if (-not $PublishOnly) { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'refresh-local-clones.ps1') -LibCoenRigs $repo -DryRun | Out-Host }
    return
}

# 5. The version tagged with the wheel's digest, main and the tag pushed atomically from the checkout. A failed push
# deletes the tag, so the checkout is as it started. After the push only the GitHub release, its digest check and the
# workflow update remain; anything else warns and goes on.
if (-not $finish) {
    Invoke-Native git -C $repo tag -a "v$next" -m (Get-TagMessage $next $name $digest) $commit
    try { Invoke-Native git -C $repo push --atomic origin "$($commit):refs/heads/main" "refs/tags/v$next" }
    catch {
        Invoke-Native git -C $repo tag -d "v$next"
        throw "the push failed ($_); v$next is deleted here and main is untouched: run this again. If the push reached GitHub after all, git pull --ff-only first: the run then finishes v$next."
    }
    $merge = Get-NativeResult git -C $repo merge -q --ff-only $commit
    if ($merge.Exit -ne 0) { Write-Warning "the checkout stays behind the release commit ($($merge.Said)): git pull --ff-only" }
}

# 6. The GitHub release (gh makes a draft, uploads, then publishes), its asset checked against the tag's digest.
try {
    if ($finish -eq 'upload') { Invoke-Native gh release upload "v$next" $wheel --repo $GitHubRepo }
    else { Invoke-Native gh release create "v$next" $wheel --repo $GitHubRepo --verify-tag --title "coen-rigs $next" --notes "Pin it under [tool.uv.sources]: coen-rigs = { url = '$url' }. Wheel $digest" }
} catch { throw "the publish failed ($_): run this again; it reads v$next's GitHub state and finishes it or says what to do" }
$published = Get-GitHubRelease $GitHubRepo "v$next" $name
$digest = Get-TagDigest -Repo $repo -Tag "v$next"
if ($published.State -ne 'published' -or $published.Digest -ne $digest) {
    throw "v$next on GitHub is $($published.State) with $name at digest '$($published.Digest)', not the $digest its tag records: never run update-workflows for v$next; delete nothing and find out why"
}
"Released coen-rigs $next, its digest checked: $url"

# 7. The workflows, or with -PublishOnly the line that takes the release to them later.
if ($PublishOnly) {
    "-PublishOnly: the workflows are not updated. To take v$next to them, run: $updateLine"
    "Then refresh this machine's own clones: $refreshLine"
    return
}
# Its output shown and kept: a failed run names its rows file, whose rows say which workflows it left unmoved.
& powershell -NoProfile -ExecutionPolicy Bypass -File $updateWorkflows @flags | Tee-Object -Variable updateSaid | Out-Host
$updateExit = $LASTEXITCODE

# 8. lib's .venv and the workflow clones beside the lab root, which the release just made stale, also after a failed
# update (the workflows it moved are stale here too). A failure here is said, never thrown: the release is out.
$refreshed = try { Invoke-LocalRefresh } catch { "$_" | Out-Host; 1 }
if ($refreshed -ne 0) { Write-Warning "v$next is out, but this machine's own clones were not all refreshed (above): run it again on its own: $refreshLine" }

# Last, a workflow the update left unmoved: the run ends non-zero, its last line naming each. A held branch (<workflow>@<branch>)
# means another failed, so update-workflows pushed nothing and left lab-package-versions.json as it was (since 19 Dec 2026).
# A held app (no @) says only that its pin pull request waits for the workflows, some of which may have been pushed.
if ($updateExit -ne 0) {
    $unmoved = try { @(Get-UnmovedWorkflows $updateSaid $next) } catch { @() }
    if ($unmoved -like '*@* (held)') { "v$next is out, but update-workflows did not move $($unmoved.Count) to it (rows above): $($unmoved -join ', '). The held ones moved nothing because another failed: nothing was pushed and lab-package-versions.json was left as it was. Fix the failed one (a patch release, scripts\release.ps1 -Bump patch, or the workflow), then run the update again on its own: $updateLine" }
    elseif ($unmoved) { "v$next is out, but update-workflows did not move $($unmoved.Count) to it (rows above): $($unmoved -join ', ').$(if ($unmoved -like '* (held)') { ' A held app gets its pin pull request once every workflow has moved.' }) Where a check or test failed, fix it and release a patch: scripts\release.ps1 -Bump patch. Where a push, a sync or the record failed, run the update again on its own: $updateLine" }
    else { "v$next is out, but update-workflows exited $updateExit (above) and its rows name no workflow left unmoved: fix what it says, then run it again on its own: $updateLine" }
    exit 1
}
