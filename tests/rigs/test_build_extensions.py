"""build-extensions.ps1 puts the workflow's C# in .bonsai\\Extensions, and leaves Bonsai's scripts alone."""

import shutil
import subprocess
import sys
from pathlib import Path

import pytest

SCRIPT = Path(__file__).parents[2] / "src" / "open_rigs" / "scripts" / "build-extensions.ps1"

pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="Bonsai runs on Windows")

CSPROJ = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net472</TargetFramework><LangVersion>5</LangVersion></PropertyGroup>
</Project>
"""


def build(repo: Path, *extra: str) -> subprocess.CompletedProcess:
    return subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(SCRIPT),
                           "-Repo", str(repo), *extra], stdin=subprocess.DEVNULL, capture_output=True, text=True)


def workflow(tmp_path: Path, folder: str, code: str = "public class TrialRow { }") -> Path:
    (tmp_path / "src" / folder).mkdir(parents=True)
    (tmp_path / "src" / "Extensions.csproj").write_text(CSPROJ, encoding="utf-8")
    (tmp_path / "src" / folder / "TrialRow.cs").write_text(code, encoding="utf-8")
    return tmp_path / ".bonsai" / "Extensions" / "Extensions.dll"


def test_no_csproj_is_nothing_to_build(tmp_path):
    run = build(tmp_path)
    assert run.returncode == 0 and "nothing to build" in run.stdout


def test_scripts_bonsai_compiles_are_left_and_a_build_beside_them_goes(tmp_path):
    dll = workflow(tmp_path, "Extensions")
    dll.parent.mkdir(parents=True)
    dll.write_text("an old build")
    run = build(tmp_path)
    assert run.returncode == 0, run.stdout + run.stderr
    assert "move it to src\\TaskLogic" in run.stdout and not dll.exists()


@pytest.mark.skipif(not shutil.which("dotnet"), reason="needs the .NET SDK")
def test_task_logic_is_built_into_bonsai_extensions(tmp_path):
    dll = workflow(tmp_path, "TaskLogic")
    run = build(tmp_path)
    assert run.returncode == 0, run.stdout + run.stderr
    assert dll.is_file() and [p.name for p in dll.parent.iterdir()] == ["Extensions.dll"]


def test_csharp_in_both_folders_fails_and_leaves_no_old_build(tmp_path):
    dll = workflow(tmp_path, "TaskLogic")
    (tmp_path / "src" / "Extensions").mkdir()
    (tmp_path / "src" / "Extensions" / "Old.cs").write_text("class Old { }", encoding="utf-8")
    dll.parent.mkdir(parents=True)
    dll.write_text("an old build")
    run = build(tmp_path)
    assert run.returncode == 1 and "both src\\Extensions and src\\TaskLogic" in run.stdout and not dll.exists()


@pytest.mark.skipif(not shutil.which("dotnet"), reason="needs the .NET SDK")
def test_a_leftover_extensions_folder_without_csharp_still_builds(tmp_path):
    dll = workflow(tmp_path, "TaskLogic")
    (tmp_path / "src" / "Extensions" / "obj").mkdir(parents=True)
    run = build(tmp_path)
    assert run.returncode == 0 and dll.is_file(), run.stdout + run.stderr


@pytest.mark.skipif(not shutil.which("dotnet"), reason="needs the .NET SDK")
def test_code_beyond_csharp_5_fails_the_build_and_leaves_no_old_build(tmp_path):
    dll = workflow(tmp_path, "TaskLogic", 'public class TrialRow { public string Name => "x"; }')
    dll.parent.mkdir(parents=True)
    dll.write_text("an old build")
    run = build(tmp_path)
    assert run.returncode == 1 and "did not build" in run.stdout and not dll.exists()
