"""scripts/build-steps.ps1's pieces and scripts/release.ps1's checks, without building or releasing anything: the next
version, NuGet's form of it, a dev wheel's pins in a workflow, the origin check, and the refusals before
a build."""

import hashlib
import json
import os
import re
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


@pytest.fixture(autouse=True)
def git_identity(monkeypatch):
    """These tests commit, and CI's runner has no git user ("Author identity unknown"): one for every git they start,
    the release scripts' own included."""
    for name in ("GIT_AUTHOR", "GIT_COMMITTER"):
        monkeypatch.setenv(f"{name}_NAME", "Release Test")
        monkeypatch.setenv(f"{name}_EMAIL", "release-test@example.invalid")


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


def test_the_next_version_raises_the_part_bump_names_and_has_a_nuget_form():
    nexts = {("0.0.0", "patch"): "1.0.0", ("0.0.0", "major"): "1.0.0", ("1.8.0", "patch"): "1.8.1", ("1.8.1", "patch"): "1.8.2",
             ("1.8.1", "minor"): "1.9.0", ("1.9.0", "minor"): "1.10.0", ("1.8.1", "major"): "2.0.0"}
    for (released, bump), want in nexts.items():
        assert out(f"Get-NextVersion '{released}' {bump}") == want, (released, bump)
    for released, bump in (("1.1.0.dev0+gab12cd3", "patch"), ("1.1", "patch"), ("", "minor"), ("1.1.0", ""), ("1.1.0", "micro")):
        assert ps(f"Get-NextVersion '{released}' '{bump}'").returncode != 0, (released, bump)
    for version in ("1.4.0", "1.8.1", "1.5.0.dev0+gab12cd3", "1.8.2.dev0+gab12cd3"):
        assert out(f"ConvertTo-NuGetVersion '{version}'") == wheel_check.nuget_version(version)
    assert ps("ConvertTo-NuGetVersion '1.5.0-dev.gab12cd3'").returncode != 0


def test_the_version_reaches_version_and_the_template_s_default(tmp_path):
    copier = (ROOT / "copier.yml").read_text(encoding="utf-8")
    (tmp_path / "copier.yml").write_text(copier, encoding="utf-8")
    out(f"Set-Version '{tmp_path}' '1.3.0.dev0+gab12cd3'")
    assert (tmp_path / "VERSION").read_text(encoding="utf-8") == "1.3.0.dev0+gab12cd3\n"
    changed = (tmp_path / "copier.yml").read_text(encoding="utf-8")
    assert 'default: "1.3.0.dev0+gab12cd3"' in changed and changed.count("1.3.0.dev0+gab12cd3") == 1
    assert len(changed.splitlines()) == len(copier.splitlines())


def test_a_build_tree_may_change_only_version_and_the_template_s_default(tmp_path):
    for path in ("VERSION", "copier.yml", "tracked.py"):
        (tmp_path / path).write_text("a\n")
    (tmp_path / ".gitignore").write_text("ignored/\n")
    git(tmp_path, "init", "-q")
    git(tmp_path, "add", ".")
    git(tmp_path, "commit", "-q", "-m", "a")
    check = f"Assert-OnlyVersionChanged '{tmp_path}'"
    (tmp_path / "VERSION").write_text("b\n")
    assert "not VERSION and copier.yml" in ps(check).stderr
    (tmp_path / "copier.yml").write_text("b\n")
    (tmp_path / "ignored").mkdir()
    (tmp_path / "ignored" / "x").write_text("x")
    out(check)
    (tmp_path / "tracked.py").write_text("b\n")
    (tmp_path / "new.txt").write_text("b\n")
    said = " ".join(ps(check).stderr.split())
    assert "changed tracked.py, new.txt in" in said and "the wheel would not be the release commit's" in said, said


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


def test_a_test_says_hardware_is_missing_only_when_it_is():
    # RequiredHardware.Missing fails a release saying to run the test on a PC that has the hardware. A window that did not
    # load or run on a display with hardware OpenGL is a failure of its own, said as one (audit, 24 Dec 2026).
    absent = re.compile(r"if \((DisplayDevice\.GetDisplay\(DisplayIndex\.First\) == null|software != null|ffmpeg == null"
                        r"|!File\.Exists\(ffprobe\)|problem != null)\) RequiredHardware\.Missing\(")
    calls = []
    for cs in (ROOT / "src").glob("*.Tests/*.cs"):
        if cs.name == "RequiredHardwareTests.cs":
            continue
        lines = cs.read_text(encoding="utf-8").splitlines()
        for i, line in enumerate(lines):
            if "RequiredHardware.Missing(" not in line:
                continue
            spinnaker = "problem != null" not in line or "WorkflowPieces.SpinnakerProblem()" in lines[i - 1]
            calls.append((f"{cs.name}:{i + 1}", bool(absent.search(line)) and spinnaker))
    assert len(calls) > 10, calls
    assert [where for where, ok in calls if not ok] == []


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
    # The template's default at 0.0.0, as VERSION: ROOT's may already hold the version a test releases (a release's own
    # build tree, or any checkout after v1.0.0), and then a release here would change only VERSION.
    copier, n = re.subn(r'(?m)^(rigs_version:\r?\n(?:[ \t]+.*\r?\n)*?[ \t]+default: )"[^"]*"', r'\g<1>"0.0.0"',
                        (ROOT / "copier.yml").read_bytes().decode("utf-8"))
    assert n == 1, "copier.yml has no rigs_version default"
    (repo / "copier.yml").write_bytes(copier.encode("utf-8"))
    (repo / ".gitignore").write_text("dist/\n")
    (repo / "VERSION").write_text("0.0.0\n", encoding="utf-8")
    git(repo, "add", ".")
    git(repo, "commit", "-q", "-m", "lib")
    git(repo, "push", "-q", "origin", "HEAD:main")
    # A stand-in gh, first on the PATH, keeping GitHub's releases in gh.json.
    (tmp_path / "bin").mkdir()
    (tmp_path / "bin" / "gh.py").write_text(GH, encoding="utf-8")
    (tmp_path / "bin" / "gh.cmd").write_text(f'@"{sys.executable}" "{tmp_path / "bin" / "gh.py"}" %*\r\n@exit /b %ERRORLEVEL%\r\n')
    gh_state(repo, origin=str(origin), releases={})
    return repo


# The stand-in gh: auth status (exit "auth"); release view --json isDraft,isImmutable,assets; release create (as "create"
# says: ok, fail leaving nothing, draft left without its asset, bad asset digest), with --verify-tag checking the tag is
# on origin; release upload. Every call is kept in "calls".
GH = r'''
import hashlib, json, os, subprocess, sys
path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "gh.json")
state = json.load(open(path))
args = sys.argv[1:]
state["calls"] = state.get("calls", []) + [args]
releases = state["releases"]
def digest(f):
    return "sha256:" + hashlib.sha256(open(f, "rb").read()).hexdigest()
code = 0
if args[:2] == ["auth", "status"]:
    code = state.get("auth", 0)
elif args[:2] == ["release", "view"]:
    r = releases.get(args[2])
    if args[3:] != ["--repo", "Coen-Lab/lib-coen-rigs", "--json", "isDraft,isImmutable,assets"]:
        print("accepts at most 1 arg(s), received " + str(len(args) - 4), file=sys.stderr)
        code = 1
    elif r is None:
        print("release not found", file=sys.stderr)
        code = 1
    else:
        print(json.dumps({"isDraft": r["draft"], "isImmutable": r.get("immutable", False),
                          "assets": [{"name": n, "digest": d, "state": "uploaded"} for n, d in r["assets"].items()]}))
elif args[:2] == ["release", "create"]:
    mode, tag, wheel = state.get("create", "ok"), args[2], args[3]
    if subprocess.run(["git", "-C", state["origin"], "rev-parse", "-q", "--verify", "refs/tags/" + tag], capture_output=True).returncode:
        code = 1
    elif mode == "fail":
        code = 1
    else:
        name = os.path.basename(wheel)
        bad = "sha256:" + "0" * 64
        releases[tag] = {"draft": mode == "draft", "assets": {} if mode == "draft" else {name: bad if mode == "bad" else digest(wheel)}}
        code = 1 if mode == "draft" else 0
elif args[:2] == ["release", "upload"]:
    releases[args[2]]["assets"][os.path.basename(args[3])] = digest(args[3])
else:
    code = 2
json.dump(state, open(path, "w"))
sys.exit(code)
'''


def gh_state(repo: Path, **change) -> dict:
    """The stand-in gh's state, changed by $change."""
    path = repo.parent / "bin" / "gh.json"
    state = {**(json.loads(path.read_text()) if path.exists() else {}), **change}
    path.write_text(json.dumps(state))
    return state


def release(repo: Path, *flags: str, **env: str) -> subprocess.CompletedProcess:
    """release.ps1 with flags, -Bump minor unless they say -Bump (or NO_BUMP is passed), its NuGet cache in nuget beside lib."""
    env = {**os.environ, "PATH": f"{repo.parent / 'bin'}{os.pathsep}{os.environ['PATH']}", "NUGET_PACKAGES": str(repo.parent / "nuget"), **env}
    bump = () if "-Bump" in flags or env.pop("NO_BUMP", "") else ("-Bump", "minor")
    return subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(repo / "scripts" / "release.ps1"), *bump, *flags],
                          stdin=subprocess.DEVNULL, capture_output=True, text=True, env=env)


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
    assert "not Coen-Lab/lib-coen-rigs: git remote set-url origin https://github.com/Coen-Lab/lib-coen-rigs" in " ".join(release(lib).stderr.split())
    git(lib, "config", "remote.origin.url", GITHUB)
    git(lib, "switch", "-q", "work")
    # A dry run says each refusal and goes on, here to the build, which needs the checkout's Bonsai.
    run = release(lib, "-DryRun")
    assert "Dry run: a release would stop here:" in run.stdout and "is on work, not main" in run.stdout
    assert "Releasing coen-rigs 1.0.0 (after 0.0.0)" in run.stdout and "has no Bonsai.exe" in run.stderr, run.stdout + run.stderr
    assert "coen-rigs-build-" not in git(lib, "worktree", "list"), "the build's worktree removed"


def test_a_release_must_say_which_part_it_raises(lib):
    run = release(lib, "-DryRun", NO_BUMP="1")
    assert run.returncode != 0 and "-Bump is required: patch" in run.stderr and "Releasing" not in run.stdout, run.stdout + run.stderr
    run = release(lib, "-DryRun", "-Bump", "micro")
    assert run.returncode != 0 and "micro" in run.stderr and "Releasing" not in run.stdout, run.stdout + run.stderr


def test_a_release_refuses_a_version_its_tags_do_not_back(lib):
    git(lib, "tag", "-a", "v1.0.0", "-m", "1.0.0")
    run = release(lib, "-DryRun")
    assert "v1.0.0 is a tag here but not on origin" in run.stdout and "git tag -d v1.0.0" in run.stdout, run.stdout + run.stderr
    git(lib, "push", "-q", "origin", "v1.0.0")
    run = release(lib, "-DryRun")
    assert "VERSION is 0.0.0, yet release tags exist (v1.0.0): set VERSION to the newest release tag's version, 1.0.0" in " ".join(run.stderr.split()), run.stdout + run.stderr
    (lib / "VERSION").write_text("1.1.0\n", encoding="utf-8")
    git(lib, "commit", "-q", "-am", "1.1.0 by hand")
    assert "VERSION is 1.1.0, and v1.1.0 is not a tag HEAD comes from" in release(lib, "-DryRun").stderr


def setup_clone(tmp_path: Path, params: str = "[string]$LibCoenRigs = ''") -> Path:
    """The setup tool's clone, clean at origin/main, with a workflow update taking $params; returns the script. The
    update writes the -LibCoenRigs it was given to updated.txt beside the clone, names rows.log beside it as its rows file
    when there is one, and exits 3 when UPDATE_WORKFLOWS_FAIL is set.
    Its rehearsal (-DryRun -TestWheel) writes what it was given to rehearsed.txt instead, and exits 1 when REHEARSAL_FAIL is set."""
    origin, clone = tmp_path / "setup.git", tmp_path / "setup-tool"
    git(tmp_path, "init", "-q", "--bare", "-b", "main", str(origin))
    git(tmp_path, "clone", "-q", str(origin), str(clone))
    script = clone / "workflows" / "update-workflows.ps1"
    script.parent.mkdir()
    script.write_text(f"param(\n    [string]$Work = '',\n    [switch]$DryRun,\n    [string]$TestWheel = '',\n    {params}\n)\n"
                      f"if ($DryRun) {{ \"TestWheel=$TestWheel Lib=$LibCoenRigs\" | Set-Content '{tmp_path / 'rehearsed.txt'}'; "
                      "if ($env:REHEARSAL_FAIL) { 'a workflow FAILED its checks'; exit 1 }; exit 0 }\n"
                      f"\"Lib=$LibCoenRigs\" | Set-Content '{tmp_path / 'updated.txt'}'\n"
                      f"if (Test-Path '{tmp_path / 'rows.log'}') {{ 'Rows written to {tmp_path / 'rows.log'}' }}\n"
                      "if ($env:UPDATE_WORKFLOWS_FAIL) { exit 3 }\n", encoding="utf-8")
    git(clone, "add", ".")
    git(clone, "commit", "-q", "-m", "setup")
    git(clone, "push", "-q", "origin", "HEAD:main")
    return script


def test_the_workflow_update_must_take_the_release_s_parameters_and_be_at_origin_main(tmp_path):
    script = setup_clone(tmp_path)
    refusals = "Get-UpdateWorkflowsRefusals '{}'"
    assert out(refusals.format(script)) == ""
    script.write_text("param([switch]$DryRun)\n", encoding="utf-8")
    said = out(refusals.format(script))
    assert f"{script} has no -LibCoenRigs parameter" in said and "has no -TestWheel parameter" in said and "has changes or untracked files" in said, said
    assert "-DryRun" not in said, said
    script.write_text("param([string]$libcoenrigs, [switch]$dryrun, [string]$testwheel)\n", encoding="utf-8")
    git(script.parents[1], "commit", "-q", "-am", "another case, unpushed")
    said = out(refusals.format(script))
    assert said.endswith("is not at origin/main: git pull --ff-only on its main") and "parameter" not in said, said
    git(script.parents[1], "push", "-q", "origin", "HEAD:main")
    script.write_text("'no param block'\n", encoding="utf-8")
    assert "has no -DryRun parameter" in out(refusals.format(script))
    loose = tmp_path / "loose.ps1"
    loose.write_text("param([string]$LibCoenRigs, [switch]$DryRun, [string]$TestWheel)\n", encoding="utf-8")
    assert out(refusals.format(loose)) == f"{loose} is not in a git clone"


def released_lib(lib: Path, version: str = "1.0.0", digest: str = "sha256:" + "ab" * 32) -> Path:
    """lib after a release's push: VERSION committed, tagged with its wheel's digest, main and the tag on origin."""
    (lib / "VERSION").write_text(version + "\n", encoding="utf-8")
    git(lib, "commit", "-q", "-am", f"Release {version}")
    message = out(f"Get-TagMessage '{version}' 'coen_rigs-{version}-py3-none-any.whl' '{digest}'")
    git(lib, "tag", "-a", f"v{version}", "-m", message)
    git(lib, "push", "-q", "--atomic", "origin", "HEAD:main", f"v{version}")
    return lib


def test_a_release_s_tag_records_its_wheel_s_digest(lib):
    digest = "sha256:" + "0123456789abcdef" * 4
    released_lib(lib, digest=digest)
    assert out(f"Get-TagDigest '{lib}' 'v1.0.0'") == digest
    git(lib, "tag", "-a", "v1.0.1", "-m", "no digest")
    run = ps(f"Get-TagDigest '{lib}' 'v1.0.1'")
    assert run.returncode != 0 and "records no wheel sha256" in run.stderr


def test_the_last_release_is_the_newest_tag_on_origin_main_that_its_version_backs(lib):
    last = f"Get-LastRelease '{lib}'"
    assert out(last) == "", "no release tag"
    git(lib, "tag", "-a", "v1.0.0", "-m", "VERSION is not 1.0.0 at it")
    git(lib, "push", "-q", "origin", "v1.0.0")
    assert out(last) == ""
    git(lib, "tag", "-d", "v1.0.0")
    git(lib, "push", "-q", "origin", ":refs/tags/v1.0.0")
    released_lib(lib)
    assert out(last) == "v1.0.0"
    assert out(f"Get-LocalOnlyTags '{lib}'") == ""
    # A newer tag that never reached origin: no last release (the run refuses the tag), and the tag is named.
    (lib / "VERSION").write_text("1.1.0\n", encoding="utf-8")
    git(lib, "commit", "-q", "-am", "Release 1.1.0")
    git(lib, "tag", "-a", "v1.1.0", "-m", "unpushed")
    assert out(last) == ""
    assert out(f"Get-LocalOnlyTags '{lib}'") == "v1.1.0"


def test_a_github_release_s_state_is_none_draft_or_published_with_its_wheel_s_digest(lib):
    name, digest = "coen_rigs-1.0.0-py3-none-any.whl", "sha256:" + "ab" * 32
    view = f"$r = Get-GitHubRelease 'Coen-Lab/lib-coen-rigs' 'v1.0.0' '{name}'; \"$($r.State) $($r.Immutable) [$($r.Digest)]\""
    path = f"$env:PATH = '{lib.parent / 'bin'};' + $env:PATH; "
    assert out(path + view) == "none False []"
    gh_state(lib, releases={"v1.0.0": {"draft": True, "assets": {}}})
    assert out(path + view) == "draft False []"
    gh_state(lib, releases={"v1.0.0": {"draft": False, "immutable": True, "assets": {"other.txt": digest}}})
    assert out(path + view) == "published True []"
    gh_state(lib, releases={"v1.0.0": {"draft": False, "assets": {name: digest}}})
    assert out(path + view) == f"published False [{digest}]"
    gh_state(lib, auth=0, releases={})
    (lib.parent / "bin" / "gh.json").write_text("not json")
    run = ps(path + view)
    assert run.returncode != 0 and "gh release view v1.0.0 --repo Coen-Lab/lib-coen-rigs exited 1" in run.stderr, run.stderr


def test_a_release_run_again_after_its_push_publishes_only_the_wheel_it_built(lib):
    update = setup_clone(lib.parent)
    (lib / "dist").mkdir()
    wheel = lib / "dist" / "coen_rigs-1.0.0-py3-none-any.whl"
    wheel.write_bytes(b"the wheel v1.0.0 built")
    digest = out(f"Get-FileDigest '{wheel}'")
    git(lib, "config", "core.excludesFile", str(lib.parent / "ignore"))
    (lib.parent / "ignore").write_text("dist/\n")
    released_lib(lib, digest=digest)
    flags = ("-DryRun", "-UpdateWorkflows", str(update))
    run = release(lib, *flags)
    assert "v1.0.0 is on origin's main with no GitHub release: finishing it" in run.stdout, run.stdout + run.stderr
    assert f"a release would now create the GitHub release v1.0.0 with {wheel} ({digest})" in run.stdout
    assert "would stop here" not in run.stdout
    wheel.write_bytes(b"a rebuild")
    run = release(lib, *flags)
    assert f"not the {digest} v1.0.0's tag records" in run.stdout, run.stdout + run.stderr
    wheel.unlink()
    assert "a rebuild is not the same bytes" in release(lib, *flags).stdout


def test_a_release_with_nothing_new_since_the_last_is_refused(lib):
    digest = "sha256:" + "ab" * 32
    released_lib(lib, digest=digest)
    gh_state(lib, releases={"v1.0.0": {"draft": False, "assets": {"coen_rigs-1.0.0-py3-none-any.whl": digest}}})
    run = release(lib, "-DryRun")
    assert "HEAD is v1.0.0, released with its tag's digest: nothing new to release" in run.stdout, run.stdout + run.stderr
    assert "finishing it" not in run.stdout


# Real releases, not dry runs, against the bare origin, the stand-in gh and the stand-in workflow update, with the build
# swapped for STUB (COEN_RIGS_RELEASE_TEST_STUB): VERSION and the template's default set, a small wheel written.
STUB = """
function Set-BuildTreeBonsai { }
function Build-Wheel([string]$Tree, [string]$Version, [string]$Out, [switch]$Test) {
    Set-Version $Tree $Version
    if ($env:STUB_TOUCH) { Add-Content (Join-Path $Tree $env:STUB_TOUCH) 'rewritten' }
    $null = New-Item -ItemType Directory -Force $Out
    [IO.File]::WriteAllText((Join-Path $Out 'tested.txt'), "Test=$Test RequireHardware=$env:COENRIGS_REQUIRE_HARDWARE")
    $wheel = Join-Path $Out (Get-WheelName $Version)
    [IO.File]::WriteAllText($wheel, "coen-rigs $Version, built in $Tree")
    $wheel
}
function Invoke-LocalRefresh { Add-Content (Join-Path (Split-Path -Parent $repo) 'refreshed.txt') $repo; [int]$env:STUB_REFRESH_EXIT }
"""


@pytest.fixture
def staged(lib) -> tuple[Path, Path]:
    """lib with the build stub beside the stand-in gh, and the setup tool's clone; returns lib and the update's record."""
    (lib.parent / "bin" / "build-stub.ps1").write_text(STUB, encoding="utf-8")
    setup_clone(lib.parent)
    return lib, lib.parent / "updated.txt"


def ship(repo: Path, *flags: str, **env: str) -> subprocess.CompletedProcess:
    update = repo.parent / "setup-tool" / "workflows" / "update-workflows.ps1"
    return release(repo, "-UpdateWorkflows", str(update), *flags,
                   COEN_RIGS_RELEASE_TEST_STUB=str(repo.parent / "bin" / "build-stub.ps1"), **env)


def origin_ref(repo: Path, ref: str) -> str:
    return git(repo.parent / "origin.git", "rev-parse", "-q", "--verify", ref) if ref else ""


def wheel_digest(repo: Path, version: str) -> str:
    return "sha256:" + hashlib.sha256((repo / "dist" / f"coen_rigs-{version}-py3-none-any.whl").read_bytes()).hexdigest()


def test_the_build_stub_is_refused_unless_origin_is_local_and_gh_beside_it(staged):
    lib, _ = staged
    git(lib, "config", "--unset", f"url.{(lib.parent / 'origin.git').as_posix()}.insteadOf")
    run = ship(lib)
    assert "COEN_RIGS_RELEASE_TEST_STUB is set (origin pushes to https://github.com/Coen-Lab/lib-coen-rigs.git" in " ".join(run.stderr.split()), run.stderr
    git(lib, "config", f"url.{(lib.parent / 'origin.git').as_posix()}.insteadOf", GITHUB)
    (lib.parent / "stub-elsewhere.ps1").write_text(STUB, encoding="utf-8")
    run = release(lib, COEN_RIGS_RELEASE_TEST_STUB=str(lib.parent / "stub-elsewhere.ps1"))
    assert "it is for the tests only; unset it" in " ".join(run.stderr.split()), run.stderr


@pytest.mark.parametrize("held", [False, True], ids=["pushed then refused", "held"])
def test_a_release_goes_out_and_a_workflow_the_update_leaves_unmoved_is_named_last(staged, held):
    lib, updated = staged
    # An earlier run's rows, then this run's: only this run's unmoved workflows are named. A held row (the setup tool's
    # update-workflows since 19 Dec 2026) is a branch that passed but was not pushed because another failed; an app's (no
    # @branch) waits for the workflows, which may have been pushed all the same: never "nothing was pushed".
    a = "  held: Coen-Lab/a@main: passed, but held back because Coen-Lab/b@main failed\n" if held else "  updated: Coen-Lab/a@main: 2 change(s)\n"
    (lib.parent / "rows.log").write_text(
        "2026-12-17T09:00:00Z update-workflows to coen-rigs 0.9.0\n  FAILED: Coen-Lab/old@main: gone by now\n"
        "2026-12-18T09:00:00Z update-workflows to coen-rigs 1.0.0\n" + a +
        "  FAILED: Coen-Lab/b@main: Workflow tests failed (x); not committed: y\n  up to date: Coen-Lab/c@main\n"
        "  FAILED: Coen-Lab/d@work: could not clone it\n  held: Coen-Lab/app: no pin pull request for 1.0.0\n  pin clash: Bonsai.Core at 2.9.0 and 2.8.0\n"
        "  finished: 4 branches, 2 not on the lab's packages\n", encoding="utf-8")
    run = ship(lib, UPDATE_WORKFLOWS_FAIL="1")
    last = run.stdout.strip().splitlines()[-1]
    assert run.returncode == 1 and "Released coen-rigs 1.0.0, its digest checked" in run.stdout, run.stdout + run.stderr
    if held:
        assert last.startswith("v1.0.0 is out, but update-workflows did not move 4 to it (rows above): Coen-Lab/a@main (held), "
                               "Coen-Lab/b@main (FAILED), Coen-Lab/d@work (FAILED), Coen-Lab/app (held). The held ones moved nothing because "
                               "another failed: nothing was pushed and lab-package-versions.json was left as it was. Fix the "
                               "failed one (a patch release, scripts\\release.ps1 -Bump patch, or the workflow), then run "
                               "the update again on its own: "), last
    else:
        assert last.startswith("v1.0.0 is out, but update-workflows did not move 3 to it (rows above): Coen-Lab/b@main (FAILED), "
                               "Coen-Lab/d@work (FAILED), Coen-Lab/app (held). A held app gets its pin pull request once "
                               "every workflow has moved. Where a check or test failed, fix it and release a patch: "
                               "scripts\\release.ps1 -Bump patch. Where a push, a sync or the record failed, run the update "
                               "again on its own: "), last
    assert "update-workflows.ps1" in last, last  # a refused push or a failed record needs no new release
    assert (lib.parent / "refreshed.txt").read_text().strip() == str(lib), "the clones refreshed all the same"
    head = git(lib, "rev-parse", "HEAD")
    assert origin_ref(lib, "refs/heads/main") == head == git(lib, "rev-parse", "v1.0.0^{commit}"), "main and the tag on origin, the checkout on them"
    assert origin_ref(lib, "refs/tags/v1.0.0")
    assert git(lib, "show", "HEAD:VERSION") == "1.0.0" and 'default: "1.0.0"' in git(lib, "show", "HEAD:copier.yml")
    assert git(lib, "show", "-s", "--format=%s", "HEAD") == "Release 1.0.0"
    state = gh_state(lib)
    digest = wheel_digest(lib, "1.0.0")
    assert state["releases"]["v1.0.0"] == {"draft": False, "assets": {"coen_rigs-1.0.0-py3-none-any.whl": digest}}
    assert out(f"Get-TagDigest '{lib}' 'v1.0.0'") == digest
    create = next(c for c in state["calls"] if c[:2] == ["release", "create"])
    assert "--verify-tag" in create and create[create.index("--repo") + 1] == "Coen-Lab/lib-coen-rigs"
    assert updated.read_text().strip() == f"Lib={lib}"  # the clone that released
    assert "coen-rigs-build-" not in git(lib, "worktree", "list")
    # Run again: the digest checked again, and the update's line.
    updated.unlink()
    gh_state(lib, calls=[])
    said = " ".join(ship(lib).stderr.split())
    assert "HEAD is v1.0.0, released with its tag's digest: nothing new to release (to take it to the workflows, run on its own:" in said, said
    assert "update-workflows.ps1 -LibCoenRigs " in said
    assert gh_state(lib)["calls"][-1][:3] == ["release", "view", "v1.0.0"] and not updated.exists()
    # The published asset no longer the tag's: refused, and never the workflow update.
    gh_state(lib, releases={"v1.0.0": {"draft": False, "assets": {"coen_rigs-1.0.0-py3-none-any.whl": "sha256:" + "1" * 64}}})
    said = " ".join(ship(lib).stderr.split())
    assert "not the " + digest + " its tag records: never run update-workflows for v1.0.0" in said, said
    gh_state(lib, releases={"v1.0.0": {"draft": False, "assets": {"coen_rigs-1.0.0-py3-none-any.whl": digest}}})
    # Something new, minutes after the last: the patch 1.0.1 goes out and reaches the update.
    (lib / "new.txt").write_text("new\n")
    git(lib, "add", "new.txt")
    git(lib, "commit", "-q", "-m", "new")
    git(lib, "push", "-q", "origin", "HEAD:main")
    run = ship(lib, "-Bump", "patch")
    assert run.returncode == 0, run.stdout + run.stderr
    assert "Releasing coen-rigs 1.0.1 (after 1.0.0)" in run.stdout and origin_ref(lib, "refs/tags/v1.0.1")
    assert git(lib, "show", "HEAD:VERSION") == "1.0.1" and 'default: "1.0.1"' in git(lib, "show", "HEAD:copier.yml")
    assert gh_state(lib)["releases"]["v1.0.1"]["assets"] == {"coen_rigs-1.0.1-py3-none-any.whl": wheel_digest(lib, "1.0.1")}
    assert updated.read_text().strip() == f"Lib={lib}"
    assert (lib.parent / "refreshed.txt").read_text().split() == [str(lib)] * 2, "this machine's own clones refreshed last, at each release"


def test_publish_only_needs_no_workflow_update_and_prints_the_line_a_rerun_prints(lib):
    (lib.parent / "bin" / "build-stub.ps1").write_text(STUB, encoding="utf-8")
    update = lib.parent / "setup-tool" / "workflows" / "update-workflows.ps1"
    line = f"powershell -NoProfile -ExecutionPolicy Bypass -File {update} -LibCoenRigs {lib}"
    run = ship(lib, "-DryRun", "-PublishOnly")
    assert "would stop here" not in run.stdout and "and print the workflow update line." in run.stdout, run.stdout + run.stderr
    assert "update-workflows" not in run.stdout + run.stderr
    run = ship(lib, "-PublishOnly")
    said = " ".join(run.stdout.split())
    assert run.returncode == 0, run.stdout + run.stderr
    refresh_line = f"powershell -NoProfile -ExecutionPolicy Bypass -File {lib / 'scripts' / 'refresh-local-clones.ps1'} -LibCoenRigs {lib}"
    assert said.endswith(f"-PublishOnly: the workflows are not updated. To take v1.0.0 to them, run: {line} "
                         f"Then refresh this machine's own clones: {refresh_line}"), said
    assert not (lib.parent / "refreshed.txt").exists()
    assert gh_state(lib)["releases"]["v1.0.0"]["assets"] == {"coen_rigs-1.0.0-py3-none-any.whl": wheel_digest(lib, "1.0.0")}
    assert not (lib.parent / "updated.txt").exists()
    # Later, with the setup tool's clone beside it: a rerun refuses and prints the same line.
    setup_clone(lib.parent)
    said = "".join(ship(lib).stderr.split())  # stderr wraps inside words
    assert "".join(f"nothing new to release (to take it to the workflows, run on its own: {line})".split()) in said, said
    assert not (lib.parent / "updated.txt").exists()


def test_a_dry_run_rehearses_the_workflow_update_on_its_wheel_and_prints_the_refresh_s_plan(staged):
    lib, updated = staged
    rehearsed = lib.parent / "rehearsed.txt"
    run = ship(lib, "-DryRun")
    said = " ".join(run.stdout.split())
    assert run.returncode == 0 and "would stop here" not in said, said + run.stderr
    assert rehearsed.read_text().strip() == f"TestWheel={lib / 'dist' / 'coen_rigs-1.0.0-py3-none-any.whl'} Lib={lib}"
    assert "Refreshing this machine's own clones (dry run: nothing is fetched, pulled, synced or set up):" in said, said
    assert "lib-coen-rigs: would run uv sync --locked --all-extras --reinstall-package coen-rigs" in said, said
    run = ship(lib, "-DryRun", REHEARSAL_FAIL="1")
    said = " ".join(run.stdout.split())
    assert ("a workflow FAILED its checks Dry run: update-workflows' rehearsal on coen_rigs-1.0.0-py3-none-any.whl exited 1 "
            "(above): a release would leave the workflows that fail unmoved") in said, said + run.stderr
    assert not updated.exists() and git(lib, "tag", "--list") == "" and not gh_state(lib)["releases"]
    assert not (lib.parent / "refreshed.txt").exists(), "a dry run refreshes nothing"


def test_a_real_release_does_not_rehearse_and_builds_without_nuget_s_cached_copy_of_its_version(staged):
    lib, updated = staged
    nuget = lib.parent / "nuget"
    for folder in ("coenrigs.core/1.0.0", "coenrigs.core/0.9.0", "coenrigs.trials/1.0.0", "other.core/1.0.0"):
        (nuget / folder).mkdir(parents=True)
    run = ship(lib, REHEARSAL_FAIL="1")
    said = " ".join(run.stdout.split())
    assert run.returncode == 0 and updated.exists() and origin_ref(lib, "refs/tags/v1.0.0"), run.stdout + run.stderr
    assert not (lib.parent / "rehearsed.txt").exists()
    # Every test, the hardware tests failing where they cannot run (CoenRigs.Tests' RequiredHardware, the Python video tests' ffmpeg_missing), not skipped as in CI.
    assert (lib / "dist" / "tested.txt").read_text() == "Test=True RequireHardware=1"
    assert 'Variable = "COENRIGS_REQUIRE_HARDWARE"' in (ROOT / "src" / "CoenRigs.Tests" / "RequiredHardware.cs").read_text(encoding="utf-8")
    assert 'REQUIRE_HARDWARE = "COENRIGS_REQUIRE_HARDWARE"' in (ROOT / "tests" / "video" / "test_video_frames.py").read_text(encoding="utf-8")
    assert f"Removed NuGet's cached {nuget / 'coenrigs.core' / '1.0.0'}, so the build restores its own packages" in said, said
    assert sorted(p.relative_to(nuget).as_posix() for p in nuget.glob("*/*")) == ["coenrigs.core/0.9.0", "other.core/1.0.0"]


def test_a_failed_update_whose_rows_cannot_be_read_says_so_and_gives_the_line_to_rerun_it(staged):
    lib, _ = staged
    run = ship(lib, UPDATE_WORKFLOWS_FAIL="1")
    last = " ".join(run.stdout.strip().splitlines()[-1].split())
    assert run.returncode == 1 and last.startswith("v1.0.0 is out, but update-workflows exited 3 (above) and its rows name no workflow left unmoved"), last
    assert "update-workflows.ps1 -LibCoenRigs " in last


def test_a_failed_refresh_of_this_machine_s_clones_is_said_and_never_fails_the_release(staged):
    lib, updated = staged
    run = ship(lib, STUB_REFRESH_EXIT="1")
    said = " ".join((run.stdout + run.stderr).split())
    assert run.returncode == 0 and updated.exists() and (lib.parent / "refreshed.txt").exists(), said
    assert "v1.0.0 is out, but this machine's own clones were not all refreshed (above): run it again on its own:" in said, said
    assert "refresh-local-clones.ps1 -LibCoenRigs " in said


def test_a_rejected_push_leaves_the_checkout_as_it_was(staged):
    lib, updated = staged
    gh_state(lib, auth=1)
    assert "gh's active account is not signed in to github.com" in " ".join(ship(lib).stderr.split())
    assert gh_state(lib, auth=0)["calls"] == [["auth", "status", "--active", "--hostname", "github.com"]]
    hook = lib.parent / "origin.git" / "hooks" / "pre-receive"
    hook.write_text("#!/bin/sh\necho no direct push >&2\nexit 1\n", newline="\n")
    before = git(lib, "rev-parse", "HEAD")
    said = " ".join(ship(lib).stderr.split())
    assert "the push failed" in said and "v1.0.0 is deleted here and main is untouched" in said, said
    assert git(lib, "tag", "--list", "v1*") == "" and git(lib, "rev-parse", "HEAD") == before == origin_ref(lib, "refs/heads/main")
    assert git(lib, "status", "--porcelain") == "" and not updated.exists() and not gh_state(lib)["releases"]
    hook.unlink()
    run = ship(lib)
    assert run.returncode == 0 and origin_ref(lib, "refs/tags/v1.0.0") and updated.exists(), run.stdout + run.stderr


def test_a_failed_publish_is_finished_by_running_again(staged):
    lib, updated = staged
    gh_state(lib, create="fail")
    said = " ".join(ship(lib).stderr.split())
    assert "the publish failed" in said and origin_ref(lib, "refs/tags/v1.0.0") and not gh_state(lib)["releases"], said
    gh_state(lib, create="ok")
    run = ship(lib)
    assert run.returncode == 0 and "v1.0.0 is on origin's main with no GitHub release: finishing it" in run.stdout, run.stdout + run.stderr
    assert gh_state(lib)["releases"]["v1.0.0"]["assets"] == {"coen_rigs-1.0.0-py3-none-any.whl": wheel_digest(lib, "1.0.0")}
    assert updated.exists()
    # Published without its wheel: uploaded on a rerun, unless the release is immutable.
    updated.unlink()
    gh_state(lib, releases={"v1.0.0": {"draft": False, "immutable": True, "assets": {}}})
    said = " ".join(ship(lib).stderr.split())
    assert "v1.0.0 is published without coen_rigs-1.0.0-py3-none-any.whl and is immutable" in said and "never run update-workflows for v1.0.0" in said, said
    gh_state(lib, releases={"v1.0.0": {"draft": False, "assets": {}}})
    run = ship(lib)
    assert run.returncode == 0 and "v1.0.0 is published without coen_rigs-1.0.0-py3-none-any.whl: finishing it" in run.stdout, run.stdout + run.stderr
    assert ["release", "upload", "v1.0.0"] == gh_state(lib)["calls"][-2][:3] and updated.exists()


def test_a_leftover_draft_or_a_wrong_digest_is_refused_and_never_reaches_the_workflows(staged):
    lib, updated = staged
    gh_state(lib, create="draft")
    assert "the publish failed" in ship(lib).stderr
    said = " ".join(ship(lib).stderr.split())
    assert ("GitHub has a draft release v1.0.0, left by a failed publish: delete it with gh release delete v1.0.0 --repo "
            "Coen-Lab/lib-coen-rigs --yes (not --cleanup-tag: the tag stays), then run this again") in said, said
    gh_state(lib, create="bad", releases={})
    said = " ".join(ship(lib).stderr.split())
    assert "never run update-workflows for v1.0.0" in said and "v1.0.0 on GitHub is published" in said, said
    said = " ".join(ship(lib).stderr.split())
    assert "has digest sha256:" + "0" * 64 + ", not the" in said and "never run update-workflows for v1.0.0" in said, said
    assert not updated.exists()


def test_a_build_that_rewrites_a_tracked_file_is_refused_before_the_commit(staged):
    lib, _ = staged
    said = " ".join(ship(lib, STUB_TOUCH=".gitignore").stderr.split())
    assert "the build or its tests changed .gitignore in" in said, said
    assert git(lib, "tag", "--list") == "" and not gh_state(lib)["releases"] and "coen-rigs-build-" not in git(lib, "worktree", "list")


def refresh(lib: Path, workflows: Path, *flags: str, **env: str) -> subprocess.CompletedProcess:
    """scripts/refresh-local-clones.ps1, with the stand-in uv in lib's parent's bin first on the PATH."""
    env = {**os.environ, "PATH": f"{lib.parent / 'bin'}{os.pathsep}{os.environ['PATH']}", **env}
    return subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(ROOT / "scripts" / "refresh-local-clones.ps1"),
                           "-LibCoenRigs", str(lib), "-Workflows", str(workflows), *flags],
                          stdin=subprocess.DEVNULL, capture_output=True, text=True, env=env)


def workflow_clone(workflows: Path, name: str, setup: str = "'set up' | Set-Content (Join-Path $PSScriptRoot 'ran.txt')") -> Path:
    """A workflow clone on main, fetched, one commit behind its origin; its Setup.ps1 runs $setup."""
    origin, clone, other = workflows.parent / f"{name}.git", workflows / name, workflows.parent / f"{name}-other"
    git(workflows, "init", "-q", "--bare", "-b", "main", str(origin))
    git(workflows, "clone", "-q", str(origin), str(clone))
    (clone / ".bonsai").mkdir()
    (clone / ".bonsai" / "Setup.ps1").write_text(setup + "\n", encoding="utf-8")
    (clone / ".gitignore").write_text(".bonsai/ran.txt\n")
    git(clone, "add", ".")
    git(clone, "commit", "-q", "-m", "a")
    git(clone, "push", "-q", "origin", "HEAD:main")
    git(workflows, "clone", "-q", str(origin), str(other))
    git(other, "commit", "-q", "--allow-empty", "-m", "the release's pins")
    git(other, "push", "-q", "origin", "HEAD:main")
    git(clone, "fetch", "-q")
    return clone


def test_the_refresh_pulls_and_sets_up_only_clean_clones_on_main_and_syncs_lib(tmp_path):
    lib, workflows = tmp_path / "lib-coen-rigs", tmp_path / "UCL-Open"
    for folder in (lib, workflows, tmp_path / "bin"):
        folder.mkdir()
    (tmp_path / "bin" / "uv.cmd").write_text(f'@echo %* > "{tmp_path / "uv.txt"}"\r\n@exit /b %UV_EXIT%\r\n')
    fresh, branch, dirty, ahead = (workflow_clone(workflows, n) for n in ("fresh", "branch", "dirty", "ahead"))
    slow = workflow_clone(workflows, "slow", setup="Start-Sleep 120")
    git(branch, "switch", "-q", "-c", "work")
    (dirty / "stray.txt").write_text("x")
    git(ahead, "commit", "-q", "--allow-empty", "-m", "unpushed")
    (workflows / "not-a-workflow").mkdir()
    heads = {c: git(c, "rev-parse", "HEAD") for c in (fresh, branch, dirty, ahead, slow)}
    run = refresh(lib, workflows, "-DryRun")
    said = run.stdout
    assert run.returncode == 0, said + run.stderr
    assert f"lib-coen-rigs: would run uv sync --locked --all-extras --reinstall-package coen-rigs in {lib}" in " ".join(said.split()), said
    assert "fresh: would git pull --ff-only (1 commits behind origin/main as last fetched) and run" in said, said
    assert "branch: skipped, on work, not main" in said and "dirty: skipped, it has changes or untracked files" in said
    assert "ahead: skipped, 1 commits ahead of origin/main" in said and "not-a-workflow" not in said
    assert not (tmp_path / "uv.txt").exists() and not (fresh / ".bonsai" / "ran.txt").exists()
    assert {c: git(c, "rev-parse", "HEAD") for c in heads} == heads, "a dry run changes nothing"
    run = refresh(lib, workflows, "-TimeoutMinutes", "0.1", UV_EXIT="0")
    said = " ".join(run.stdout.split())
    assert run.returncode == 1, said + run.stderr
    assert "lib-coen-rigs: refreshed (uv sync --locked --all-extras --reinstall-package coen-rigs)" in said, said
    assert (tmp_path / "uv.txt").read_text().strip() == "sync --locked --all-extras --reinstall-package coen-rigs"
    assert "fresh: refreshed (pulled " in said and (fresh / ".bonsai" / "ran.txt").exists()
    assert git(fresh, "rev-parse", "HEAD") == git(fresh, "rev-parse", "origin/main") != heads[fresh]
    assert "slow: FAILED, pulled to " in said and "timed out after 0.1 min, its process tree killed" in said, said
    for clone in (branch, dirty, ahead):
        assert git(clone, "rev-parse", "HEAD") == heads[clone], f"{clone.name} untouched"
    run = refresh(lib, workflows, "-TimeoutMinutes", "0.1", UV_EXIT="3")
    said = " ".join(run.stdout.split())
    assert run.returncode == 1 and "lib-coen-rigs: FAILED, uv sync --locked --all-extras --reinstall-package coen-rigs exited 3" in said, said
    assert "fresh: refreshed (already at " in said, said


def test_the_refresh_skips_a_clone_bonsai_runs_from_and_one_unreadable_bonsai_skips_only_its_own(tmp_path):
    lib, workflows = tmp_path / "lib-coen-rigs", tmp_path / "UCL-Open"
    for folder in (lib, workflows, tmp_path / "bin"):
        folder.mkdir()
    (tmp_path / "bin" / "uv.cmd").write_text("@exit /b 0\r\n")
    listed, held, _free = (workflow_clone(workflows, n) for n in ("listed", "held", "free"))
    heads = {c: git(c, "rev-parse", "HEAD") for c in (listed, held)}
    # Another account's Bonsai, whose path reads as '?': a program running from held's .bonsai\Bonsai.exe.
    exe = held / ".bonsai" / "Bonsai.exe"
    shutil.copy(Path(os.environ["SystemRoot"]) / "System32" / "PING.EXE", exe)
    with (held / ".git" / "info" / "exclude").open("a") as exclude:
        exclude.write(".bonsai/Bonsai.exe\n")
    running = tmp_path / "bonsais.txt"
    running.write_text(f"{listed / '.bonsai' / 'Bonsai.exe'}\n?\n")
    bonsai = subprocess.Popen([str(exe), "-n", "120", "127.0.0.1"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        run = refresh(lib, workflows, "-TimeoutMinutes", "1", COEN_RIGS_REFRESH_TEST_BONSAI=str(running))
    finally:
        bonsai.kill()
        bonsai.wait()
    said = " ".join(run.stdout.split())
    assert run.returncode == 0, said + run.stderr
    assert "listed: skipped, Bonsai is running from it" in said, said
    assert "held: skipped, a Bonsai whose folder could not be read is running, and its .bonsai\\Bonsai.exe is in use" in said, said
    assert "free: refreshed (pulled " in said, said
    assert {c: git(c, "rev-parse", "HEAD") for c in heads} == heads, "the clones Bonsai runs from untouched"
