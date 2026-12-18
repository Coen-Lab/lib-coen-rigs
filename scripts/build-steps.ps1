# The steps scripts\build.ps1 and scripts\release.ps1 share: the version, a clean worktree, one build, the tests, the
# packages packed into the wheel and its check, and a dev wheel's install. Dot-source it; every
# function throws on a failure. Windows PowerShell 5.1.
$ErrorActionPreference = 'Stop'

# A native command, its output shown, throwing when it exits non-zero.
function Invoke-Native {
    $command, $arguments = $args
    & $command @arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$command $($arguments -join ' ') exited $LASTEXITCODE" }
}

# A native command's output, trimmed, throwing when it exits non-zero.
function Get-Native {
    $command, $arguments = $args
    $out = & $command @arguments
    if ($LASTEXITCODE -ne 0) { throw "$command $($arguments -join ' ') exited $LASTEXITCODE" }
    ($out -join "`n").Trim()
}

# A native command's exit code and all it said, stdout and stderr together, never throwing.
function Get-NativeResult {
    $ErrorActionPreference = 'Continue'  # Windows PowerShell 5.1 turns redirected stderr into errors
    $command, $arguments = $args
    $said = (& $command @arguments 2>&1 | ForEach-Object { "$_" }) -join "`n"
    [pscustomobject]@{ Exit = $LASTEXITCODE; Said = $said.Trim() }
}

# Whether a git remote URL, https or ssh, names the GitHub repo $GitHubRepo (owner/name, any case).
function Test-OriginIs([string]$Url, [string]$GitHubRepo) {
    $Url -match ('^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)' + [regex]::Escape($GitHubRepo) + '(\.git)?/?$')
}

# A release's wheel's file name.
function Get-WheelName([string]$Version) { "coen_rigs-$Version-py3-none-any.whl" }

# $GitHubRepo's GitHub release $Tag: State none, draft or published; Immutable; Digest, its uploaded asset $Name's
# digest ('' when it has none). Throws when gh cannot tell (not signed in, no such repo, offline).
function Get-GitHubRelease([string]$GitHubRepo, [string]$Tag, [string]$Name) {
    $view = Get-NativeResult gh release view $Tag --repo $GitHubRepo --json 'isDraft,isImmutable,assets'
    if ($view.Exit -ne 0) {
        if ($view.Said -match 'release not found') { return [pscustomobject]@{ State = 'none'; Immutable = $false; Digest = '' } }
        throw "gh release view $Tag --repo $GitHubRepo exited $($view.Exit): $($view.Said)"
    }
    $release = $view.Said | ConvertFrom-Json
    $asset = @($release.assets | Where-Object { $_.name -eq $Name -and $_.state -eq 'uploaded' })
    [pscustomobject]@{
        State = $(if ($release.isDraft) { 'draft' } else { 'published' })
        Immutable = [bool]$release.isImmutable
        Digest = $(if ($asset.Count -eq 1 -and $asset[0].digest) { $asset[0].digest } else { '' })
    }
}

# The release after $Released (VERSION on main), MAJOR.MINOR.PATCH with the part $Bump raises: patch for fixes and small
# changes with no new interface (1.8.0 to 1.8.1), minor for new features (1.8.1 to 1.9.0), major for changes that break
# older workflows or rig.yml files (1.9.0 to 2.0.0). 0.0.0, before the first, is followed by 1.0.0 whatever $Bump says.
function Get-NextVersion([string]$Released, [string]$Bump) {
    if ($Released -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "VERSION holds '$Released', not a released MAJOR.MINOR.PATCH (0.0.0 before the first)" }
    $major, $minor, $patch = [int]$Matches[1], [int]$Matches[2], [int]$Matches[3]
    if ($major -eq 0) { return '1.0.0' }
    switch ($Bump) {
        'major' { "$($major + 1).0.0" }
        'minor' { "$major.$($minor + 1).0" }
        'patch' { "$major.$minor.$($patch + 1)" }
        default { throw "-Bump is '$Bump': patch (fixes, small changes, no new interface), minor (new features) or major (breaks older workflows or rig.yml files)" }
    }
}

# NuGet's form of a Python version, as Directory.Build.props and scripts\wheel_check.py write it: a release's
# MAJOR.MINOR.PATCH as it is, a dev build's MAJOR.MINOR.PATCH.dev0+g<sha> as MAJOR.MINOR.PATCH-dev.g<sha>.
function ConvertTo-NuGetVersion([string]$Version) {
    if ($Version -notmatch '^(\d+\.\d+\.\d+)(\.dev0\+(g[0-9a-f]+))?$') { throw "'$Version' is neither a release's MAJOR.MINOR.PATCH nor a dev build's MAJOR.MINOR.PATCH.dev0+g<sha>" }
    $Matches[1] + $(if ($Matches[3]) { '-dev.' + $Matches[3] } else { '' })
}

# The release tags (vMAJOR.MINOR.PATCH) here that origin does not have: what a release stopped between its tag and its push leaves.
# Fetch first.
function Get-LocalOnlyTags([string]$Repo) {
    $remote = @((Get-Native git -C $Repo ls-remote --tags --refs origin) -split "`n" | ForEach-Object { ($_ -split '\s+')[-1] -replace '^refs/tags/', '' })
    @((Get-Native git -C $Repo tag --list 'v[1-9]*') -split "`n" | Where-Object { $_ -and $remote -notcontains $_ })
}

# The last release, else '': the newest release tag when it is on origin/main and VERSION at it is its version. A run
# reads its GitHub state first, to finish it or to stop. Fetch first.
function Get-LastRelease([string]$Repo) {
    $tag = @((Get-Native git -C $Repo tag --list --sort=-v:refname 'v[1-9]*') -split "`n" | Where-Object { $_ })[0]
    if (-not $tag) { return '' }
    & git -C $Repo merge-base --is-ancestor $tag origin/main
    if ($LASTEXITCODE -ne 0) { return '' }
    $version = Get-NativeResult git -C $Repo show "$($tag):VERSION"
    if ($version.Exit -ne 0 -or $version.Said -ne $tag.Substring(1)) { return '' }
    $tag
}

# A release tag's message: the version, and the wheel it built with its sha256, which a resumed release checks.
function Get-TagMessage([string]$Version, [string]$Name, [string]$Digest) { "coen-rigs $Version`n`n$Name $Digest" }

# The wheel's sha256:<hex> a release tag's message records; throws when it records none.
function Get-TagDigest([string]$Repo, [string]$Tag) {
    $message = Get-Native git -C $Repo for-each-ref "refs/tags/$Tag" '--format=%(contents)'
    if ($message -notmatch '\bsha256:[0-9a-f]{64}\b') { throw "$Tag's message records no wheel sha256: '$message'" }
    $Matches[0]
}

# Why the workflow update $Script cannot take a release, one line each, or nothing: its param block must have the
# -LibCoenRigs, -DryRun and -TestWheel this release passes; its clone, fetched here, must be clean and at origin/main.
function Get-UpdateWorkflowsRefusals([string]$Script) {
    $tokens = $errors = $null
    $ast = [Management.Automation.Language.Parser]::ParseFile($Script, [ref]$tokens, [ref]$errors)
    if ($errors) { return "$Script does not parse: $($errors[0].Message)" }
    $names = @(if ($ast.ParamBlock) { $ast.ParamBlock.Parameters | ForEach-Object { $_.Name.VariablePath.UserPath } })
    foreach ($need in 'LibCoenRigs', 'DryRun', 'TestWheel') { if ($names -notcontains $need) { "$Script has no -$need parameter for this release to pass" } }
    $clone = Get-NativeResult git -C (Split-Path -Parent $Script) rev-parse --show-toplevel
    if ($clone.Exit -ne 0) { return "$Script is not in a git clone" }
    $fetch = Get-NativeResult git -C $clone.Said fetch -q origin
    if ($fetch.Exit -ne 0) { return "$($clone.Said) could not fetch origin: $($fetch.Said)" }
    if (Get-Native git -C $clone.Said status --porcelain) { "$($clone.Said) has changes or untracked files" }
    if ((Get-Native git -C $clone.Said rev-parse HEAD) -ne (Get-Native git -C $clone.Said rev-parse origin/main)) {
        "$($clone.Said) is not at origin/main: git pull --ff-only on its main"
    }
}

# The NuGet global-packages folder's coenrigs.*\$Version folders, removed, each named: a build at that version would
# otherwise restore a copy cached by an earlier build of it (a dev build of 2.4.0 left one that a release's LED map compiled against).
function Remove-CachedPackages([string]$Version, [string]$Root = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' })) {
    foreach ($id in Get-ChildItem $Root -Directory -Filter 'coenrigs.*' -ErrorAction SilentlyContinue) {
        $cached = Join-Path $id.FullName $Version
        if (Test-Path $cached) { Remove-Item $cached -Recurse -Force; $cached }
    }
}

# The workflows update-workflows' run for coen-rigs $Version did not move, each "<workflow> (<result>)", read from
# the rows file it names in $Said (its output: "Rows written to <file>"), the block that run started. Throws when $Said
# names no rows file or the file has no block for $Version.
function Get-UnmovedWorkflows([string[]]$Said, [string]$Version) {
    $named = @($Said | ForEach-Object { "$_" } | Where-Object { $_ -match '^\s*Rows written to (.+?)\s*$' } | ForEach-Object { $Matches[1] })
    if (-not $named) { throw 'its output names no rows file' }
    $file = $named[-1]
    $lines = @(Get-Content -LiteralPath $file -Encoding UTF8)
    $start = -1
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match " update-workflows to coen-rigs $([regex]::Escape($Version))$") { $start = $i } }
    if ($start -lt 0) { throw "$file has no run for coen-rigs $Version" }
    $moved = 'up to date', 'updated', 'not Bonsai', 'kept', 'gone', 'would update', 'PR open'
    foreach ($line in @($lines | Select-Object -Skip ($start + 1))) {
        if ($line -notmatch '^  (?<result>[^:]+): (?<workflow>[^:\s]+)') { break }
        if ($Matches.result -in @($moved) + 'finished', 'pin clash') { continue }
        "$($Matches.workflow) ($($Matches.result))"
    }
}

# A file's sha256 as GitHub gives a release asset's digest: sha256:<hex>.
function Get-FileDigest([string]$Path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { 'sha256:' + -join ($sha.ComputeHash([IO.File]::ReadAllBytes($Path)) | ForEach-Object { $_.ToString('x2') }) } finally { $sha.Dispose() }
}

# A fresh worktree of $Commit in the temp folder, so nothing untracked or stale in the checkout reaches a build. With
# -Bonsai, the tree's .bonsai gets the checkout's Bonsai.exe and, as a junction, its Packages: the tests start workflows
# headless from it.
function New-BuildTree([string]$Repo, [string]$Commit, [switch]$Bonsai) {
    $tree = Join-Path ([IO.Path]::GetTempPath()) ('coen-rigs-build-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    Invoke-Native git -C $Repo worktree add --detach $tree $Commit
    if ($Bonsai) { try { Set-BuildTreeBonsai $Repo $Commit $tree } catch { Remove-BuildTree $Repo $tree; throw } }
    $tree
}

# The checkout's Bonsai in the tree: Bonsai.exe copied, Packages a junction, when both have the same Bonsai.config.
function Set-BuildTreeBonsai([string]$Repo, [string]$Commit, [string]$Tree) {
    $from = Join-Path $Repo '.bonsai'
    foreach ($need in 'Bonsai.exe', 'Packages') {
        if (-not (Test-Path (Join-Path $from $need))) { throw "$from has no $($need): run $from\Setup.ps1 first" }
    }
    if ([IO.File]::ReadAllText((Join-Path $from 'Bonsai.config')) -ne [IO.File]::ReadAllText((Join-Path $Tree '.bonsai\Bonsai.config'))) {
        throw "$from\Bonsai.config differs from $Commit's: run $from\Setup.ps1 on a clean checkout first"
    }
    Copy-Item (Join-Path $from 'Bonsai.exe') (Join-Path $Tree '.bonsai')
    $null = New-Item -ItemType Junction -Path (Join-Path $Tree '.bonsai\Packages') -Target (Join-Path $from 'Packages')
}

# The worktree gone: its Packages junction first, alone, so the checkout's packages are never deleted through it.
function Remove-BuildTree([string]$Repo, [string]$Tree) {
    $packages = Join-Path $Tree '.bonsai\Packages'
    if (Test-Path $packages) { [IO.Directory]::Delete($packages, $false) }
    Invoke-Native git -C $Repo worktree remove --force $Tree
}

# Every test: the C# test projects and console checks on the Release build, ruff, pyright and pytest.
function Invoke-Tests {
    Invoke-Native dotnet test CoenRigs.sln -c Release --no-build -nologo --disable-build-servers
    # The console checks are not in the solution, so each builds here (Release, on the solution's build).
    foreach ($harness in 'Records', 'Control', 'LiveView') {
        Invoke-Native dotnet run --project "src\CoenRigs.$harness.Tests" -c Release --disable-build-servers
    }
    Invoke-Native dotnet tool restore
    Invoke-Native uv sync --locked --all-extras
    Invoke-Native uv run ruff check .
    Invoke-Native uv run pyright --level error --project ./pyproject.toml .
    Invoke-Native uv run --all-extras pytest -n auto -q -p no:cacheprovider
}

# $Tree's version: VERSION, and the coen-rigs release the project template pins by default (copier.yml's
# rigs_version), which follows it.
function Set-Version([string]$Tree, [string]$Version) {
    [IO.File]::WriteAllText((Join-Path $Tree 'VERSION'), "$Version`n")
    $copier = Join-Path $Tree 'copier.yml'
    $text = [IO.File]::ReadAllText($copier)
    $default = '(?m)^(rigs_version:\r?\n(?:[ \t]+.*\r?\n)*?[ \t]+default: )"[^"]*"'
    if (-not [regex]::IsMatch($text, $default)) { throw "$copier has no rigs_version default" }
    Set-Text $copier ([regex]::Replace($text, $default, "`${1}`"$Version`""))
}

# In $Tree: VERSION set to $Version (Set-Version), the solution built once (Release), the tests with -Test, every package packed into
# src\coen_rigs\packages with the props file, the wheel built into $Out and checked (scripts\wheel_check.py). Returns
# the wheel's path.
function Build-Wheel([string]$Tree, [string]$Version, [string]$Out, [switch]$Test) {
    Set-Version $Tree $Version
    $packages = Join-Path $Tree 'src\coen_rigs\packages'
    Push-Location $Tree
    try {
        Invoke-Native dotnet build CoenRigs.sln -c Release -nologo -v q --disable-build-servers
        if ($Test) { Invoke-Tests }
        if (Test-Path $packages) { Remove-Item $packages -Recurse -Force }
        Invoke-Native dotnet pack CoenRigs.sln -c Release --no-build -nologo -v q --disable-build-servers "-p:PackageOutputPath=$packages"
        Copy-Item 'src\Directory.Packages.props' $packages
        Invoke-Native uv build --wheel --no-config --out-dir $Out
        $wheel = Join-Path $Out "coen_rigs-$Version-py3-none-any.whl"
        Invoke-Native uv run --no-project python scripts\wheel_check.py $wheel $Version
    } finally { Pop-Location }
    $wheel
}

# Throws unless git status in $Tree lists exactly VERSION and copier.yml: a build or test that rewrote a
# tracked file, or left an unignored one, made a wheel the release commit does not hold.
function Assert-OnlyVersionChanged([string]$Tree) {
    $status = @(& git -C $Tree status --porcelain --untracked-files=all)
    if ($LASTEXITCODE -ne 0) { throw "git status in $Tree exited $LASTEXITCODE" }
    $paths = @($status | ForEach-Object { $_.Substring(3) })
    $stray = @($paths | Where-Object { $_ -notin 'VERSION', 'copier.yml' })
    if ($stray) { throw "the build or its tests changed $($stray -join ', ') in $($Tree): the wheel would not be the release commit's; fix that first" }
    if ($paths.Count -ne 2) { throw "the build left $($paths -join ', ') changed in $Tree, not VERSION and copier.yml" }
}

# A file's text replaced, keeping whether it had a UTF-8 byte order mark.
function Set-Text([string]$Path, [string]$Text) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding $bom))
}

# A workflow repo set to a dev wheel: pyproject's [tool.uv.sources] coen-rigs line a path source to $Wheel, and every
# CoenRigs package Bonsai.config and its csproj files pin (with Bonsai.config's package folders) at the wheel's version.
# Its NuGet.config must already name the coen-rigs package folder in .venv.
function Set-DevPins([string]$Workflow, [string]$Wheel, [string]$Version) {
    $nuget = ConvertTo-NuGetVersion $Version
    $pyproject = Join-Path $Workflow 'pyproject.toml'
    $text = [IO.File]::ReadAllText($pyproject)
    $source = '(?m)^coen-rigs\s*=\s*\{[^}\r\n]*\}'
    if (-not [regex]::IsMatch($text, $source)) { throw "$pyproject has no 'coen-rigs = { ... }' line under [tool.uv.sources]" }
    Set-Text $pyproject ([regex]::Replace($text, $source, "coen-rigs = { path = `"$($Wheel -replace '\\', '/')`" }"))
    $nugetConfig = Join-Path $Workflow '.bonsai\NuGet.config'
    if (-not ((Test-Path $nugetConfig) -and [IO.File]::ReadAllText($nugetConfig) -match 'coen_rigs[\\/]packages')) {
        throw "$nugetConfig does not name ../.venv/Lib/site-packages/coen_rigs/packages/, where the wheel's packages are"
    }
    $config = Join-Path $Workflow '.bonsai\Bonsai.config'
    $text = [IO.File]::ReadAllText($config)
    foreach ($m in [regex]::Matches($text, '<Package id="(CoenRigs\.[A-Za-z]+)" version="([^"]+)"')) {
        $id, $old = $m.Groups[1].Value, $m.Groups[2].Value
        $text = $text.Replace("id=`"$id`" version=`"$old`"", "id=`"$id`" version=`"$nuget`"").Replace("$id.$old/", "$id.$nuget/").Replace("$id.$old\", "$id.$nuget\")
    }
    Set-Text $config $text
    $skip = '\\(\.bonsai|\.venv|\.git|bin|obj)\\'
    foreach ($project in Get-ChildItem $Workflow -Recurse -Filter '*.csproj' -File | Where-Object { $_.FullName.Substring($Workflow.Length) -notmatch $skip }) {
        $text = [IO.File]::ReadAllText($project.FullName)
        Set-Text $project.FullName ([regex]::Replace($text, '(<PackageReference\s+Include="CoenRigs\.[A-Za-z]+"\s+Version=")[^"]*', "`${1}$nuget"))
    }
}
