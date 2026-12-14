"""Versions: third-party package versions live in src/Directory.Packages.props only, and the lab's own one version in
VERSION only; no csproj under src pins or sets one."""

import re
import subprocess
from pathlib import Path

from test_package_dependencies import LAYERS, PREFIX

SRC = Path(__file__).parents[1] / "src"
REFERENCE = re.compile(r"<PackageReference\b[^>]*>")


def test_no_csproj_pins_a_package_version():
    pinned = [
        f"{path.relative_to(SRC)}: {tag}"
        for path in SRC.glob("*/*.csproj")
        for tag in REFERENCE.findall(path.read_text(encoding="utf-8-sig"))
        if re.search(r"\bVersion(Override)?\s*=", tag)
    ]
    assert not pinned, f"Move these versions to src/Directory.Packages.props: {pinned}"


def test_every_referenced_package_has_one_central_version():
    props = (SRC / "Directory.Packages.props").read_text(encoding="utf-8-sig")
    central = re.findall(r'<PackageVersion Include="([^"]+)"', props)
    assert len(central) == len(set(central)), "A package is listed twice in Directory.Packages.props"
    used = {
        name
        for path in SRC.glob("*/*.csproj")
        for name in re.findall(r'<PackageReference Include="([^"]+)"', path.read_text(encoding="utf-8-sig"))
    }
    assert used == set(central)


VERSION = Path(__file__).parents[1] / "VERSION"


def test_the_committed_version_is_a_release_number():
    # A dev build writes MAJOR.MINOR.PATCH.dev0+g<sha> into its own worktree only, uncommitted (scripts/build.ps1), and tests it there.
    committed = subprocess.run(["git", "-C", str(VERSION.parent), "show", "HEAD:VERSION"], capture_output=True, text=True, check=True).stdout
    assert re.fullmatch(r"\d+\.\d+\.\d+\n", committed), "VERSION holds the last released MAJOR.MINOR.PATCH"


def test_no_csproj_sets_a_version():
    versioned = [str(p.relative_to(SRC)) for p in SRC.glob("*/*.csproj")
                 if re.search(r"<(Version|PackageVersion|VersionPrefix|VersionSuffix)>", p.read_text(encoding="utf-8-sig"))]
    assert not versioned, f"the version is VERSION's alone (Directory.Build.props): {versioned}"


def test_every_packable_project_has_a_layer():
    # Common.Tests.csproj.props makes each *.Tests project unpackable; any other says so itself.
    packable = {p.stem.removeprefix(PREFIX) for p in SRC.glob(PREFIX + "*/" + PREFIX + "*.csproj")
                if not p.stem.endswith(".Tests") and "<IsPackable>false</IsPackable>" not in p.read_text(encoding="utf-8-sig")}
    assert packable == set(LAYERS), f"packed but no layer: {sorted(packable - set(LAYERS))}; a layer but not packed: {sorted(set(LAYERS) - packable)}"


def test_the_template_pins_the_version_by_default():
    # A release writes both (scripts/build-steps.ps1 Set-Version), so a new project pins the newest release.
    copier = (VERSION.parent / "copier.yml").read_text(encoding="utf-8")
    default = re.search(r'(?m)^rigs_version:\n(?:[ \t]+.*\n)*?[ \t]+default: "([^"]*)"', copier)
    assert default and default[1] == VERSION.read_text(encoding="utf-8").strip()
