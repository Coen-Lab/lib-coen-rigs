"""The project template: the repo root is copier's template root (copier.yml there, the files in its _subdirectory), so
a workflow repo's .copier-answers.yml says _src_path: gh:Coen-Lab/lib-coen-rigs."""

import re
import shutil
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).parents[1]


def test_the_root_copier_yml_points_at_the_template_files():
    config = (ROOT / "copier.yml").read_text(encoding="utf-8")
    subdirectory = re.search(r"(?m)^_subdirectory: (\S+)$", config)
    assert subdirectory, "copier.yml names no _subdirectory"
    files = ROOT / subdirectory[1]
    assert (files / "{{_copier_conf.answers_file}}.jinja").is_file() and (files / "pyproject.toml.jinja").is_file()
    assert not list((ROOT / "template").rglob("copier.y*ml")), "copier reads only the root's"


@pytest.mark.skipif(not shutil.which("uv") or not shutil.which("git"), reason="needs uv and git")
def test_copier_copies_a_project_from_this_checkout(tmp_path):
    out = tmp_path / "new-project"
    run = subprocess.run(["uv", "run", "--no-project", "--with", "copier", "copier", "copy", "--defaults", "--quiet",
                          "--vcs-ref", "HEAD", str(ROOT), str(out)], capture_output=True, text=True)
    assert run.returncode == 0, run.stdout + run.stderr
    assert f"_src_path: {ROOT}" in (out / ".copier-answers.yml").read_text(encoding="utf-8")
    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    pyproject = (out / "pyproject.toml").read_text(encoding="utf-8")
    assert 'name = "coen-rigs-new-project"' in pyproject
    assert f"releases/download/v{version}/coen_rigs-{version}-py3-none-any.whl" in pyproject
    assert not (out / "BACKLOG.md").exists() and not (out / "template").exists(), "only the template's files"
