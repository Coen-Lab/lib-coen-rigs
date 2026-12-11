"""scripts/build-steps.ps1's pieces and scripts/release.ps1's checks, without building or releasing anything: the next
version, NuGet's form of it, the 90-minute rule, a dev wheel's pins in a workflow, the origin check, and the refusals before
a build."""

import os
import shutil
import subprocess
import sys
from pathlib import Path

import pytest
import wheel_check

ROOT = Path(__file__).parents[1]
STEPS = ROOT / "scripts" / "build-steps.ps1"
GITHUB = "https://github.com/Coen-Lab/lib-coen-rigs.git"

pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="the release scripts are Windows PowerShell")


def ps(command: str, cwd: Path = ROOT) -> subprocess.CompletedProcess:
    return subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command", f". '{STEPS}'; {command}"],
                          cwd=cwd, stdin=subprocess.DEVNULL, capture_output=True, text=True)


def out(command: str, cwd: Path = ROOT) -> str:
    run = ps(command, cwd)
    assert run.returncode == 0, run.stdout + run.stderr
    return run.stdout.strip()


def git(repo: Path, *args: str, date: str = "") -> str:
    env = {**os.environ, "GIT_COMMITTER_DATE": date, "GIT_AUTHOR_DATE": date} if date else None
    return subprocess.run(["git", "-C", str(repo), *args], capture_output=True, text=True, check=True, env=env).stdout.strip()


def test_the_next_version_and_its_nuget_form():
    assert out("Get-NextVersion '0.0.0'; Get-NextVersion '1.0.0'; Get-NextVersion '1.9.0'").split() == ["1.0.0", "1.1.0", "1.10.0"]
    for wrong in ("1.1.1", "1.1.0.dev0+gab12cd3", ""):
        assert ps(f"Get-NextVersion '{wrong}'").returncode != 0, wrong
    for version in ("1.4.0", "1.5.0.dev0+gab12cd3"):
        assert out(f"ConvertTo-NuGetVersion '{version}'") == wheel_check.nuget_version(version)
    assert ps("ConvertTo-NuGetVersion '1.5.0-dev.gab12cd3'").returncode != 0


def test_a_release_within_90_minutes_of_the_last_is_refused_until_its_time(tmp_path):
    git(tmp_path, "init", "-q")
    git(tmp_path, "commit", "-q", "--allow-empty", "-m", "a")
    git(tmp_path, "tag", "-a", "v0.1.0", "-m", "upstream's, not a release", date="2026-12-12T09:00:00Z")
    refusal = "Get-ReleaseRefusal -Repo '{}' -NowUtc ([datetime]::Parse('{}').ToUniversalTime())"
    assert out(refusal.format(tmp_path, "2026-12-12T09:10:00Z")) == "", "v0.1.0 is not a release"
    git(tmp_path, "tag", "-a", "v1.0.0", "-m", "1.0.0", date="2026-12-12T10:00:00Z")
    said = out(refusal.format(tmp_path, "2026-12-12T11:29:00Z"))
    assert said.startswith("v1.0.0 went out less than 90 minutes ago") and "11:30 UK time" in said, said
    assert out(refusal.format(tmp_path, "2026-12-12T11:30:00Z")) == ""
    # BST: 30 June, 10:00 UTC + 90 min is 12:30 in the UK.
    git(tmp_path, "tag", "-a", "v1.1.0", "-m", "1.1.0", date="2027-06-30T10:00:00Z")
    assert "12:30 UK time" in out(refusal.format(tmp_path, "2027-06-30T10:01:00Z"))


def test_a_file_s_digest_is_github_s_form_of_its_sha256(tmp_path):
    (tmp_path / "w.whl").write_bytes(b"abc")
    assert out(f"Get-FileDigest '{tmp_path / 'w.whl'}'") == "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"


def workflow_repo(tmp_path: Path) -> Path:
    repo = tmp_path / "workflow-x"
    (repo / ".bonsai").mkdir(parents=True)
    (repo / "pyproject.toml").write_text('[project]\nname = "x"\ndependencies = ["coen-rigs"]\n\n[tool.uv.sources]\n'
                                         "coen-rigs = { url = 'https://github.com/Coen-Lab/lib-coen-rigs/releases/download/v1.2.0/coen_rigs-1.2.0-py3-none-any.whl' }\n",
                                         encoding="utf-8")
    (repo / ".bonsai" / "NuGet.config").write_text('<configuration><packageSources><add key="coen-rigs" '
                                                   'value="../.venv/Lib/site-packages/coen_rigs/packages/" /></packageSources></configuration>')
    (repo / ".bonsai" / "Bonsai.config").write_text(
        '<Packages><Package id="CoenRigs.Core" version="1.2.0" /><Package id="Bonsai.Core" version="2.9.0" /></Packages>\n'
        '<AssemblyLocation location="Packages/CoenRigs.Core.1.2.0/lib/net472/CoenRigs.Core.dll" />', encoding="utf-8-sig")
    (repo / "src").mkdir()
    (repo / "src" / "Extensions.csproj").write_text('<PackageReference Include="CoenRigs.Trials" Version="1.2.0" />'
                                                    '<PackageReference Include="YamlDotNet" Version="17.1.0" />', encoding="utf-8")
    return repo


def test_a_dev_wheel_s_pins_reach_pyproject_bonsai_config_and_the_csproj_files(tmp_path):
    repo = workflow_repo(tmp_path)
    wheel = r"C:\lib\dist\coen_rigs-1.3.0.dev0+gab12cd3-py3-none-any.whl"
    out(f"Set-DevPins -Workflow '{repo}' -Wheel '{wheel}' -Version '1.3.0.dev0+gab12cd3'")
    assert 'coen-rigs = { path = "C:/lib/dist/coen_rigs-1.3.0.dev0+gab12cd3-py3-none-any.whl" }' in (repo / "pyproject.toml").read_text(encoding="utf-8")
    config = (repo / ".bonsai" / "Bonsai.config").read_bytes()
    assert config.startswith(b"\xef\xbb\xbf"), "its byte order mark kept"
    assert b'id="CoenRigs.Core" version="1.3.0-dev.gab12cd3"' in config and b"Packages/CoenRigs.Core.1.3.0-dev.gab12cd3/lib" in config
    assert b'id="Bonsai.Core" version="2.9.0"' in config
    csproj = (repo / "src" / "Extensions.csproj").read_text(encoding="utf-8")
    assert 'Include="CoenRigs.Trials" Version="1.3.0-dev.gab12cd3"' in csproj and 'Include="YamlDotNet" Version="17.1.0"' in csproj
    # A workflow whose NuGet.config does not name the wheel's packages would restore some other build: refused.
    (repo / ".bonsai" / "NuGet.config").write_text("<configuration />")
    run = ps(f"Set-DevPins -Workflow '{repo}' -Wheel '{wheel}' -Version '1.3.0.dev0+gab12cd3'")
    assert run.returncode != 0 and "does not name ../.venv/Lib/site-packages/coen_rigs/packages/" in run.stderr


def test_origin_must_name_the_github_repo_in_either_form():
    test = "if (Test-OriginIs '{}' 'Coen-Lab/lib-coen-rigs') {{ 'yes' }} else {{ 'no' }}"
    for url in (GITHUB, "https://github.com/coen-lab/LIB-COEN-RIGS", "git@github.com:Coen-Lab/lib-coen-rigs.git",
                "ssh://git@github.com/Coen-Lab/lib-coen-rigs.git"):
        assert out(test.format(url)) == "yes", url
    for url in ("https://github.com/Coen-Lab/lib-open-rigs.git", "https://github.com/open-rigs/open-rigs.git",
                "https://github.com/Coen-Lab/lib-coen-rigs-old.git", r"C:\origin.git"):
        assert out(test.format(url)) == "no", url


@pytest.fixture
def lib(tmp_path) -> Path:
    """A lib clone holding the release scripts and VERSION 0.0.0, on main = origin/main. Its origin is the GitHub repo's
    URL, which git reads as a local bare repo (url.<bare>.insteadOf)."""
    origin, repo = tmp_path / "origin.git", tmp_path / "lib-coen-rigs"
    git(tmp_path, "init", "-q", "--bare", "-b", "main", str(origin))
    git(tmp_path, "clone", "-q", str(origin), str(repo))
    git(repo, "config", f"url.{origin.as_posix()}.insteadOf", GITHUB)
    git(repo, "config", "remote.origin.url", GITHUB)
    shutil.copytree(ROOT / "scripts", repo / "scripts", ignore=shutil.ignore_patterns("__pycache__"))
    (repo / "VERSION").write_text("0.0.0\n", encoding="utf-8")
    git(repo, "add", ".")
    git(repo, "commit", "-q", "-m", "lib")
    git(repo, "push", "-q", "origin", "HEAD:main")
    return repo


def release(repo: Path, *flags: str) -> subprocess.CompletedProcess:
    return subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(repo / "scripts" / "release.ps1"), *flags],
                          stdin=subprocess.DEVNULL, capture_output=True, text=True)


def test_a_release_refuses_before_building_off_a_clean_main_equal_to_origin(lib):
    run = release(lib)
    assert run.returncode != 0 and "update-workflows.ps1 to take the release" in run.stderr, run.stdout + run.stderr
    (lib / "stray.txt").write_text("x")
    assert "has changes or untracked files" in release(lib).stderr
    (lib / "stray.txt").unlink()
    git(lib, "commit", "-q", "--allow-empty", "-m", "unpushed")
    assert "HEAD is not origin/main" in release(lib).stderr
    git(lib, "switch", "-q", "-c", "work")
    assert "is on work, not main" in release(lib).stderr
    git(lib, "switch", "-q", "main")
    git(lib, "reset", "-q", "--hard", "origin/main")
    old = "https://github.com/Coen-Lab/lib-open-rigs.git"
    git(lib, "config", "--add", f"url.{(lib.parent / 'origin.git').as_posix()}.insteadOf", old)
    git(lib, "config", "remote.origin.url", old)
    assert "the repo must be renamed first" in release(lib).stderr
    git(lib, "config", "remote.origin.url", GITHUB)
    git(lib, "switch", "-q", "work")
    # A dry run says each refusal and goes on, here to the build, which needs the checkout's Bonsai.
    run = release(lib, "-DryRun")
    assert "Dry run: a release would stop here:" in run.stdout and "is on work, not main" in run.stdout
    assert "Releasing coen-rigs 1.0.0 (after 0.0.0)" in run.stdout and "has no Bonsai.exe" in run.stderr, run.stdout + run.stderr
    assert "coen-rigs-build-" not in git(lib, "worktree", "list"), "the build's worktree removed"


def test_a_release_refuses_a_version_its_tags_do_not_back(lib):
    git(lib, "tag", "-a", "v1.0.0", "-m", "1.0.0")
    run = release(lib, "-DryRun")
    assert "VERSION is 0.0.0, yet release tags exist (v1.0.0)" in run.stderr, run.stdout + run.stderr
    (lib / "VERSION").write_text("1.1.0\n", encoding="utf-8")
    git(lib, "commit", "-q", "-am", "1.1.0 by hand")
    assert "VERSION is 1.1.0, and v1.1.0 is not a tag HEAD comes from" in release(lib, "-DryRun").stderr
