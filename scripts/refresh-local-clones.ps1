param(
    # This machine's lib-coen-rigs clone, whose .venv is synced. Empty for the one holding this script.
    [string]$LibCoenRigs = '',
    # The folder of workflow clones, each <Workflows>\<repo>. Empty for UCL-Open beside the lab root (lib's parent).
    [string]$Workflows = '',
    # Each step's time limit; a step over it has its process tree killed and its clone named as failed.
    [double]$TimeoutMinutes = 6,
    # Says what a run would do, from what is on disk now: no fetch, pull, sync or setup, nothing written.
    [switch]$DryRun
)
# Refreshes this machine's own clones after a release, which leaves them stale: release.ps1 runs it last, and it runs
# alone (Windows PowerShell 5.1):
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\refresh-local-clones.ps1 [-DryRun]
# lib's .venv: uv sync --locked --all-extras --reinstall-package coen-rigs (an app's tests may run uv run --project <lib>;
# the reinstall because uv rebuilds lib only when pyproject.toml changes, and its version is read from VERSION). Each workflow clone
# (a git clone with .bonsai\Setup.ps1): git pull --ff-only, then .bonsai\Setup.ps1 (not Setup.cmd, which exits 0
# whatever happened), so .bonsai\Packages and the .venv match the Bonsai.config and uv.lock the release pushed. Only a
# clone on main, clean, not ahead of origin/main and with no Bonsai running from it (for a Bonsai whose path cannot be
# read, another account's, its .bonsai\Bonsai.exe in use, so one that account runs from a different Bonsai.exe does not hold the clone); any other is skipped and named, never touched. No app's environment: their pins move through pull requests, and uv run syncs them.
# One line per clone. Exits 1 when any step failed, 0 otherwise (a skipped clone is not a failure).
$ErrorActionPreference = 'Stop'
# A pull that needs a sign-in fails rather than waits: no terminal prompt, and no Git Credential Manager window either.
$env:GIT_TERMINAL_PROMPT = '0'
$env:GCM_INTERACTIVE = 'never'
if (-not $LibCoenRigs) { $LibCoenRigs = Split-Path -Parent $PSScriptRoot }
$lib = (Resolve-Path -LiteralPath $LibCoenRigs).Path
if (-not $Workflows) { $Workflows = Join-Path (Split-Path -Parent (Split-Path -Parent $lib)) 'UCL-Open' }
$script:failed = $false

# A native command's exit code, its stdout (Said, the only part read as an answer) and its stderr (Err, kept for a
# failure's words: a git warning, an offline home drive's say, must never read as a branch or a change), never throwing.
function Get-Result {
    $ErrorActionPreference = 'Continue'
    $command, $arguments = $args
    $errFile = [IO.Path]::GetTempFileName()
    try {
        $said = (& $command @arguments 2>$errFile | ForEach-Object { "$_" }) -join "`n"
        $code = $LASTEXITCODE
        $err = "$(Get-Content -LiteralPath $errFile -Raw -ErrorAction SilentlyContinue)"
    } finally { Remove-Item -LiteralPath $errFile -ErrorAction SilentlyContinue }
    [pscustomobject]@{ Exit = $code; Said = $said.Trim(); Err = $err.Trim() }
}

# A failed git call's words: its stderr, else its stdout.
function Get-Why($Result) { if ($Result.Err) { $Result.Err } else { $Result.Said } }

# Runs $File $Arguments in $Dir under the time limit, its output in a log; '' when it exits 0, else why (the log kept).
function Invoke-Limited([string]$Dir, [string]$File, [string]$Arguments) {
    $exe = (Get-Command $File -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
    if (-not $exe) { return "$File is not on PATH" }
    $log = Join-Path $env:TEMP "refresh-local-clones-$(Split-Path -Leaf $Dir)-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
    $empty = "$log.in"
    [IO.File]::WriteAllText($empty, '')
    $p = Start-Process -FilePath $exe -ArgumentList $Arguments -WorkingDirectory $Dir -NoNewWindow -PassThru `
        -RedirectStandardInput $empty -RedirectStandardOutput "$log.out" -RedirectStandardError "$log.err"
    $null = $p.Handle  # 5.1 reads ExitCode only through a handle taken before the exit
    $why = ''
    if (-not $p.WaitForExit([int]($TimeoutMinutes * 60000))) {
        $null = Get-Result taskkill /T /F /PID $p.Id
        $null = $p.WaitForExit(30000)
        $why = "timed out after $TimeoutMinutes min, its process tree killed"
    } elseif ($p.ExitCode -ne 0) {
        $last = @(Get-Content "$log.err", "$log.out" -ErrorAction SilentlyContinue | Where-Object { $_.Trim() }) | Select-Object -Last 1
        $why = "exited $($p.ExitCode)$(if ($last) { ": $($last.Trim())" })"
    }
    Remove-Item $empty -ErrorAction SilentlyContinue
    if ($why) { return "$File $Arguments $why (log $log.out, $log.err)" }
    Remove-Item "$log.out", "$log.err" -ErrorAction SilentlyContinue
    ''
}

function Write-Row([string]$Name, [string]$What) { "  $($Name): $What" }
function Write-Failed([string]$Name, [string]$Why) { $script:failed = $true; Write-Row $Name "FAILED, $Why" }

# Every Bonsai.exe's path now, '?' for one whose path cannot be read (another account's). Asked again for each clone, just
# before it is touched: lib's sync and each earlier clone may take minutes (ClaudioVisual on #64). Tests only:
# COEN_RIGS_REFRESH_TEST_BONSAI names a file whose lines stand in for the paths.
function Get-BonsaiPaths {
    if ($env:COEN_RIGS_REFRESH_TEST_BONSAI) { return @(Get-Content -LiteralPath $env:COEN_RIGS_REFRESH_TEST_BONSAI | Where-Object { $_ }) }
    @(try { Get-CimInstance Win32_Process -Filter "Name = 'Bonsai.exe'" | ForEach-Object { if ($_.ExecutablePath) { $_.ExecutablePath } else { '?' } } } catch { '?' })
}

# Whether the clone's own .bonsai\Bonsai.exe is running, whoever runs it: Windows refuses to open a running program's file
# for writing. Opened and closed at once, nothing written.
function Test-BonsaiInUse([string]$Dir) {
    $exe = Join-Path $Dir '.bonsai\Bonsai.exe'
    if (-not (Test-Path -LiteralPath $exe)) { return $false }
    try { [IO.File]::Open($exe, 'Open', 'Write', 'ReadWrite').Dispose(); $false } catch { $true }
}

"Refreshing this machine's own clones$(if ($DryRun) { ' (dry run: nothing is fetched, pulled, synced or set up)' }):"
$name = Split-Path -Leaf $lib
if ($DryRun) { Write-Row $name "would run uv sync --locked --all-extras --reinstall-package coen-rigs in $lib" }
else {
    $why = Invoke-Limited $lib 'uv' 'sync --locked --all-extras --reinstall-package coen-rigs'
    if ($why) { Write-Failed $name $why } else { Write-Row $name 'refreshed (uv sync --locked --all-extras --reinstall-package coen-rigs)' }
}

$clones = @(if (Test-Path -LiteralPath $Workflows) {
    Get-ChildItem -LiteralPath $Workflows -Directory | Where-Object { (Test-Path (Join-Path $_.FullName '.git')) -and (Test-Path (Join-Path $_.FullName '.bonsai\Setup.ps1')) }
})
if (-not $clones.Count) { Write-Row $Workflows 'no workflow clones (a git clone with .bonsai\Setup.ps1) here' }
foreach ($clone in $clones) {
    $dir = $clone.FullName; $name = $clone.Name
    $branch = Get-Result git -C $dir rev-parse --abbrev-ref HEAD
    if ($branch.Exit -ne 0) { Write-Failed $name "git could not read its branch: $(Get-Why $branch)"; continue }
    if ($branch.Said -ne 'main') { Write-Row $name "skipped, on $($branch.Said), not main"; continue }
    $status = Get-Result git -C $dir --no-optional-locks status --porcelain
    if ($status.Exit -ne 0) { Write-Failed $name "git status failed: $(Get-Why $status)"; continue }
    if ($status.Said) { Write-Row $name "skipped, it has changes or untracked files"; continue }
    $counts = Get-Result git -C $dir rev-list --left-right --count 'HEAD...refs/remotes/origin/main'
    if ($counts.Exit -ne 0) { Write-Row $name "skipped, it has no origin/main to compare with"; continue }
    $ahead, $behind = $counts.Said -split '\s+'
    if ($ahead -notmatch '^\d+$' -or $behind -notmatch '^\d+$') { Write-Failed $name "git rev-list gave no counts: $($counts.Said)"; continue }
    if ([int]$ahead) { Write-Row $name "skipped, $ahead commits ahead of origin/main"; continue }
    $bonsais = Get-BonsaiPaths
    if ($bonsais | Where-Object { $_.StartsWith("$dir\", [StringComparison]::OrdinalIgnoreCase) }) { Write-Row $name "skipped, Bonsai is running from it"; continue }
    # A Bonsai whose folder cannot be read skips only the clone whose own Bonsai.exe is in use, not every clone.
    if (($bonsais -contains '?') -and (Test-BonsaiInUse $dir)) { Write-Row $name "skipped, a Bonsai whose folder could not be read is running, and its .bonsai\Bonsai.exe is in use"; continue }
    $setup = Join-Path $dir '.bonsai\Setup.ps1'
    if ($DryRun) { Write-Row $name "would git pull --ff-only ($behind commits behind origin/main as last fetched) and run $setup"; continue }
    $before = (Get-Result git -C $dir rev-parse --short HEAD).Said
    $why = Invoke-Limited $dir 'git' 'pull --ff-only'
    if ($why) { Write-Failed $name $why; continue }
    $after = (Get-Result git -C $dir rev-parse --short HEAD).Said
    $why = Invoke-Limited $dir 'powershell' "-NoProfile -ExecutionPolicy Bypass -File `"$setup`""
    if ($why) { Write-Failed $name "pulled to $after, then $why"; continue }
    Write-Row $name "refreshed ($(if ($before -eq $after) { "already at $after" } else { "pulled $before..$after" }), Setup.ps1 ran)"
}
if ($script:failed) { exit 1 }
