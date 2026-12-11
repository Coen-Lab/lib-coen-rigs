"""The wheel a release ships: built from the files git tracks with stand-in packages, it holds exactly what
scripts/wheel_check.py expects (every tracked file of src/coen_rigs, the 15 packages and the props file), and the
check refuses one that lacks a package, holds a stray file or has a package at another version."""

import re
import shutil
import subprocess
import zipfile
from pathlib import Path

import pytest
import wheel_check

ROOT = Path(__file__).parents[1]
VERSION = "1.4.0"
PACKAGES = len(wheel_check.packable())


def nupkg(path: Path, package: str, version: str, depends: str = "", at: str = "") -> None:
    with zipfile.ZipFile(path, "w") as z:
        dep = f'<dependency id="{depends}" version="{at or version}" />' if depends else ""
        z.writestr(f"{package}.nuspec", f"<package><metadata><id>{package}</id><version>{version}</version>"
                                        f"<dependencies>{dep}</dependencies></metadata></package>")


@pytest.fixture(scope="module")
def built(tmp_path_factory) -> Path:
    tree = tmp_path_factory.mktemp("tree")
    tracked = subprocess.run(["git", "-C", str(ROOT), "ls-files", "src/coen_rigs", "pyproject.toml", "README.md", "LICENSE",
                              "THIRD-PARTY-NOTICES.md"], capture_output=True, text=True, check=True).stdout.split()
    for name in tracked:
        (tree / name).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(ROOT / name, tree / name)
    (tree / "VERSION").write_text(VERSION + "\n", encoding="utf-8")
    packages = tree / "src" / "coen_rigs" / "packages"
    packages.mkdir()
    for project in wheel_check.packable():
        nupkg(packages / f"{project}.{VERSION}.nupkg", project, VERSION, "" if project == "CoenRigs.Core" else "CoenRigs.Core")
    shutil.copyfile(ROOT / "src" / "Directory.Packages.props", packages / "Directory.Packages.props")
    out = tmp_path_factory.mktemp("dist")
    subprocess.run(["uv", "build", "--wheel", "--no-config", "--out-dir", str(out), str(tree)], check=True, capture_output=True)
    return out / f"coen_rigs-{VERSION}-py3-none-any.whl"


def test_the_wheel_holds_every_tracked_file_the_packages_and_the_props_file(built):
    assert PACKAGES == 15
    assert wheel_check.problems(built, VERSION) == []
    names = zipfile.ZipFile(built).namelist()
    for name in ("coen_rigs/scripts/setup-bonsai.ps1", "coen_rigs/schemas/lab_rig.json", "coen_rigs/rigs/rig-template.yml",
                 "coen_rigs/zapit/data/atlas.npz", "coen_rigs/packages/CoenRigs.Blocks.1.4.0.nupkg",
                 "coen_rigs/packages/Directory.Packages.props"):
        assert name in names


def _rewrite(built: Path, out: Path, drop: str = "", add: str = "", replace: tuple[str, bytes] | None = None) -> Path:
    with zipfile.ZipFile(built) as old, zipfile.ZipFile(out, "w") as new:
        for item in old.infolist():
            if item.filename == drop:
                continue
            new.writestr(item, replace[1] if replace and item.filename == replace[0] else old.read(item))
        if add:
            new.writestr(add, b"")
    return out


def test_the_check_refuses_a_missing_package_a_stray_file_and_a_package_at_another_version(built, tmp_path):
    out = tmp_path / built.name
    blocks = "coen_rigs/packages/CoenRigs.Blocks.1.4.0.nupkg"
    assert wheel_check.problems(_rewrite(built, out, drop=blocks), VERSION) == [f"missing {blocks}"]
    assert wheel_check.problems(_rewrite(built, out, add="coen_rigs/stale.py"), VERSION) == ["not expected: coen_rigs/stale.py"]
    nupkg(tmp_path / "skewed.nupkg", "CoenRigs.Blocks", "1.4.0", "CoenRigs.Core", "1.3.0")
    skewed = (tmp_path / "skewed.nupkg").read_bytes()
    assert wheel_check.problems(_rewrite(built, out, replace=(blocks, skewed)), VERSION) == [
        "CoenRigs.Blocks.1.4.0.nupkg: depends on CoenRigs.Core 1.3.0, not 1.4.0"]


def test_a_dev_build_s_version_is_nuget_s_prerelease():
    assert wheel_check.nuget_version("1.4.0") == "1.4.0"
    assert wheel_check.nuget_version("1.5.0.dev0+gab12cd3") == "1.5.0-dev.gab12cd3"
    with pytest.raises(ValueError):
        wheel_check.nuget_version("1.5.0-dev.gab12cd3")


def test_the_wheel_s_record_lists_every_packed_project_as_setup_bonsai_reads_it(built):
    text = (ROOT / "src" / "coen_rigs" / "scripts" / "setup-bonsai.ps1").read_text(encoding="utf-8")
    pattern = re.search(r"'(\(\?m\)\^coen_rigs/packages/[^']*)'", text)
    assert pattern, "setup-bonsai.ps1 reads the packages from RECORD"
    with zipfile.ZipFile(built) as z:
        record = z.read(f"coen_rigs-{VERSION}.dist-info/RECORD").decode()
    assert sorted(re.findall(pattern[1], record)) == [f"{project}.{VERSION}.nupkg" for project in wheel_check.packable()]
