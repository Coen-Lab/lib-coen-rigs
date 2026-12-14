"""The coen-rigs wheel's contents, checked before it ships (scripts/build.ps1, scripts/release.ps1) and by
tests/test_wheel.py: every file git tracks in src/coen_rigs; one .nupkg per packable project at the wheel's version,
its lab dependencies at that version too; src/Directory.Packages.props byte for byte; the licence files; nothing else.

Usage: python scripts/wheel_check.py <wheel> <version>   (the Python version, as VERSION holds it)
"""

import io
import re
import subprocess
import sys
import tomllib
import zipfile
from pathlib import Path

ROOT = Path(__file__).parents[1]
PREFIX = "CoenRigs."
PACKAGES = "coen_rigs/packages/"
PROPS = "Directory.Packages.props"


def nuget_version(version: str) -> str:
    """NuGet's form of a Python version: a release's MAJOR.MINOR.PATCH as it is, a dev build's MAJOR.MINOR.PATCH.dev0+g<sha> as MAJOR.MINOR.PATCH-dev.g<sha>."""
    m = re.fullmatch(r"(\d+\.\d+\.\d+)(?:\.dev0\+(g[0-9a-f]+))?", version)
    if not m:
        raise ValueError(f"{version!r} is neither a release's MAJOR.MINOR.PATCH nor a dev build's MAJOR.MINOR.PATCH.dev0+g<sha>")
    return m[1] + (f"-dev.{m[2]}" if m[2] else "")


def packable(root: Path = ROOT) -> list[str]:
    """Each packed project's name: every lab project but the test projects (Common.Tests.csproj.props) and any that says
    IsPackable false."""
    return sorted(p.stem for p in (root / "src").glob(PREFIX + "*/" + PREFIX + "*.csproj")
                  if p.stem == p.parent.name and not p.stem.endswith(".Tests")
                  and "<IsPackable>false</IsPackable>" not in p.read_text(encoding="utf-8-sig"))


def expected(version: str, root: Path = ROOT) -> set[str]:
    """Every file the wheel must hold, outside its dist-info, and the dist-info's own."""
    tracked = subprocess.run(["git", "-C", str(root), "ls-files", "src/coen_rigs"], capture_output=True, text=True,
                             check=True).stdout.split()
    nuget = nuget_version(version)
    info = f"coen_rigs-{version}.dist-info/"
    licences = tomllib.loads((root / "pyproject.toml").read_text(encoding="utf-8"))["project"]["license-files"]
    return ({t.removeprefix("src/") for t in tracked} | {f"{PACKAGES}{p}.{nuget}.nupkg" for p in packable(root)}
            | {PACKAGES + PROPS} | {info + n for n in ("METADATA", "WHEEL", "RECORD", "entry_points.txt", "top_level.txt")}
            | {f"{info}licenses/{lic}" for lic in licences})


def problems(wheel: Path, version: str, root: Path = ROOT) -> list[str]:
    """What is wrong with the wheel, none when it may ship."""
    found = []
    if wheel.name != f"coen_rigs-{version}-py3-none-any.whl":
        found.append(f"the wheel is {wheel.name}, not coen_rigs-{version}-py3-none-any.whl")
    nuget = nuget_version(version)
    with zipfile.ZipFile(wheel) as z:
        names = {n for n in z.namelist() if not n.endswith("/")}
        want = expected(version, root)
        found += [f"missing {n}" for n in sorted(want - names)] + [f"not expected: {n}" for n in sorted(names - want)]
        metadata = f"coen_rigs-{version}.dist-info/METADATA"
        if metadata in names and not re.search(rf"^Version: {re.escape(version)}\r?$", z.read(metadata).decode("utf-8"), re.M):
            found.append(f"METADATA does not say Version: {version}")
        if PACKAGES + PROPS in names and z.read(PACKAGES + PROPS) != (root / "src" / PROPS).read_bytes():
            found.append(f"{PACKAGES}{PROPS} is not src/{PROPS}")
        for name in sorted(n for n in names & want if n.startswith(PACKAGES) and n.endswith(".nupkg")):
            found += [f"{name.removeprefix(PACKAGES)}: {p}" for p in nupkg_problems(z.read(name), nuget)]
    return found


def nupkg_problems(data: bytes, nuget: str) -> list[str]:
    """A package not at the version, or depending on a lab package at another (the skew one version ends)."""
    with zipfile.ZipFile(io.BytesIO(data)) as z:
        spec = z.read(next(n for n in z.namelist() if n.endswith(".nuspec"))).decode("utf-8-sig")
    found = [] if f"<version>{nuget}</version>" in spec else [f"its nuspec is not at {nuget}"]
    for dep, at in re.findall(r'<dependency id="(' + re.escape(PREFIX) + r'[^"]+)" version="([^"]+)"', spec):
        if at.strip("[]") != nuget:
            found.append(f"depends on {dep} {at}, not {nuget}")
    return found


if __name__ == "__main__":
    wrong = problems(Path(sys.argv[1]), sys.argv[2])
    print("\n".join(wrong) if wrong else f"wheel_check: {Path(sys.argv[1]).name} holds what it should")
    sys.exit(1 if wrong else 0)
