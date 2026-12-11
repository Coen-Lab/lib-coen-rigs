"""setup-bonsai.ps1 refuses an installed coen-rigs without its 15 packages at its own version, and removes package
folders Bonsai.config no longer names, after a good restore only. It runs from a stand-in installed coen-rigs."""

import shutil
import subprocess
import sys
from contextlib import nullcontext
from pathlib import Path

import pytest

SCRIPTS = Path(__file__).parents[2] / "src" / "coen_rigs" / "scripts"
VERSION = "1.2.0"
LAB = ["Audio", "Blocks", "Control", "Core", "Devices", "LiveView", "Logging", "Opto", "Records", "Rigs", "Streaming", "Trials", "Video",
       "Vision", "Zapit"]

pytestmark = pytest.mark.skipif(sys.platform != "win32", reason="Bonsai setup runs on Windows")

CONFIG = """<?xml version="1.0" encoding="utf-8"?>
<PackageConfiguration xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
  <Packages>
    <Package id="CoenRigs.Core" version="1.2.0" />
    <Package id="openal.redist" version="2.0.7" />
  </Packages>
</PackageConfiguration>
"""

FOLDERS = ["CoenRigs.Core.1.2.0", "CoenRigs.Core.1.1.0", "openal.redist.2.0.7.0",
           "Bonsai.FFmpeg.0.2.0-uniquepipe", "not-a-package"]


def installed(tmp_path: Path, version: str = VERSION, python_version: str = VERSION) -> Path:
    """A stand-in for coen-rigs installed in a workflow's .venv: its scripts, its 15 packages and its dist-info."""
    site = tmp_path / "site"
    (site / "coen_rigs" / "packages").mkdir(parents=True, exist_ok=True)
    shutil.copytree(SCRIPTS, site / "coen_rigs" / "scripts", dirs_exist_ok=True)
    for name in LAB:
        (site / "coen_rigs" / "packages" / f"CoenRigs.{name}.{version}.nupkg").write_bytes(b"")
    info = site / f"coen_rigs-{python_version}.dist-info"
    info.mkdir(exist_ok=True)
    (info / "METADATA").write_text(f"Metadata-Version: 2.4\r\nName: coen-rigs\r\nVersion: {python_version}\r\n", encoding="utf-8", newline="")
    (info / "RECORD").write_text("coen_rigs/__init__.py,sha256=x,1\n" + "".join(f"coen_rigs/packages/CoenRigs.{name}.{version}.nupkg,sha256=x,0\n" for name in LAB)
                                 + "coen_rigs/packages/Directory.Packages.props,sha256=x,1\n", encoding="utf-8")
    return site / "coen_rigs" / "scripts" / "setup-bonsai.ps1"


def run_setup(tmp_path: Path, restore_exit: int, locked: str = "") -> tuple[subprocess.CompletedProcess, set[str]]:
    env = tmp_path / ".bonsai"
    (env / "Packages").mkdir(parents=True)
    (env / "Bonsai.config").write_text(CONFIG, encoding="utf-8")
    for name in FOLDERS:
        (env / "Packages" / name).mkdir()
        (env / "Packages" / name / "x.dll").write_text("x")
    # A stand-in Bonsai.exe: cmd.exe ends at once with no input, with exit 0; where.exe without a match exits 1.
    stand_in = "cmd.exe" if restore_exit == 0 else "where.exe"
    shutil.copy(Path(r"C:\Windows\System32") / stand_in, env / "Bonsai.exe")
    # A file held open in a folder, as a running Bonsai holds its assemblies: Windows refuses to delete it.
    with open(env / "Packages" / locked / "x.dll") if locked else nullcontext():
        run = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(installed(tmp_path)),
                              "-Environment", str(env)], stdin=subprocess.DEVNULL, capture_output=True, text=True)
    return run, {p.name for p in (env / "Packages").iterdir()}


def test_a_good_restore_removes_the_folders_bonsai_config_no_longer_names(tmp_path):
    run, left = run_setup(tmp_path, 0)
    assert run.returncode == 0, run.stdout + run.stderr
    assert left == {"CoenRigs.Core.1.2.0", "openal.redist.2.0.7.0", "not-a-package"}
    assert "Removed CoenRigs.Core.1.1.0" in run.stdout


def test_a_folder_that_cannot_be_removed_is_said_and_does_not_fail_the_setup(tmp_path):
    run, left = run_setup(tmp_path, 0, locked="CoenRigs.Core.1.1.0")
    assert run.returncode == 0, run.stdout + run.stderr
    assert "Could not remove CoenRigs.Core.1.1.0" in run.stderr
    assert "Bonsai.FFmpeg.0.2.0-uniquepipe" not in left


def test_a_different_layout_is_kept_as_main_saved_layout(tmp_path):
    (tmp_path / "config").mkdir()
    (tmp_path / "config" / "main.layout").write_text("tracked", encoding="utf-8")
    settings = tmp_path / ".bonsai" / "Settings" / "src"
    settings.mkdir(parents=True)
    (settings / "main.layout").write_text("the person's", encoding="utf-8")
    run, _ = run_setup(tmp_path, 0)
    assert run.returncode == 0, run.stdout + run.stderr
    assert (settings / "main.saved.layout").read_text(encoding="utf-8") == "the person's"
    assert (settings / "main.layout").read_text(encoding="utf-8") == "tracked"
    assert "Get-FileHash" not in (SCRIPTS / "setup-bonsai.ps1").read_text(encoding="utf-8")


def test_a_failed_restore_removes_no_package_but_the_old_build(tmp_path):
    dll = tmp_path / ".bonsai" / "Extensions" / "Extensions.dll"
    dll.parent.mkdir(parents=True)
    dll.write_text("an old build")
    run, left = run_setup(tmp_path, 1)
    assert run.returncode != 0
    assert left == set(FOLDERS) and not dll.exists()


# A stand-in restore: Bonsai.config is first replaced by next.config when there is one (kept when `always` is there, as
# a restore that drops a package every time), then a folder is made for each package it names.
RESTORE = r"""using System.IO; using System.Text.RegularExpressions;
class Restore { static int Main() {
    if (File.Exists("next.config")) { File.Copy("next.config", "Bonsai.config", true); if (!File.Exists("always")) File.Delete("next.config"); }
    foreach (Match m in Regex.Matches(File.ReadAllText("Bonsai.config"), "id=\"([^\"]+)\" version=\"([^\"]+)\""))
        Directory.CreateDirectory(Path.Combine("Packages", m.Groups[1].Value + "." + m.Groups[2].Value));
    return 0; } }
"""
CSC = Path(r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe")
DAQMX = '    <Package id="Bonsai.DAQmx" version="0.5.0" />\n'


@pytest.fixture(scope="module")
def restore_exe(tmp_path_factory):
    if not CSC.exists():
        pytest.skip("no .NET Framework C# compiler to build the stand-in restore")
    folder = tmp_path_factory.mktemp("restore")
    (folder / "Restore.cs").write_text(RESTORE, encoding="utf-8")
    subprocess.run([str(CSC), "/nologo", f"/out:{folder / 'Bonsai.exe'}", str(folder / "Restore.cs")], check=True,
                   capture_output=True)
    return folder / "Bonsai.exe"


def run_dropping_restore(tmp_path: Path, exe: Path, always: bool, adds: bool = False) -> tuple[subprocess.CompletedProcess, Path]:
    env = tmp_path / ".bonsai"
    (env / "Packages").mkdir(parents=True)
    with_daqmx = CONFIG.replace("  </Packages>", DAQMX + "  </Packages>")
    # The update's rewrite: without Bonsai.DAQmx, or (adds) with it beside the committed file's packages.
    committed, rewrite = (CONFIG, with_daqmx) if adds else (with_daqmx, CONFIG)
    (env / "Bonsai.config").write_text(committed, encoding="utf-8")
    (env / "next.config").write_text(rewrite, encoding="utf-8")
    if always:
        (env / "always").write_text("")
    shutil.copy(exe, env / "Bonsai.exe")
    run = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(installed(tmp_path)),
                          "-Environment", str(env)], stdin=subprocess.DEVNULL, capture_output=True, text=True)
    # The committed file, whatever happened; a rewrite that only adds is kept.
    assert (env / "Bonsai.config").read_text(encoding="utf-8") == (rewrite if adds else committed)
    return run, env / "Packages"


def test_a_restore_that_drops_a_package_is_put_back_and_restored_again(tmp_path, restore_exe):
    run, packages = run_dropping_restore(tmp_path, restore_exe, always=False)
    assert run.returncode == 0, run.stdout + run.stderr
    assert "putting it back and restoring again" in run.stdout
    assert (packages / "Bonsai.DAQmx.0.5.0").is_dir()


def test_a_package_still_missing_after_the_second_restore_fails_the_setup_naming_it(tmp_path, restore_exe):
    run, packages = run_dropping_restore(tmp_path, restore_exe, always=True)
    assert run.returncode == 1
    assert "Bonsai.config names packages the restore did not install: Bonsai.DAQmx 0.5.0" in run.stderr
    assert not (packages / "Bonsai.DAQmx.0.5.0").exists()


def test_a_package_the_restore_adds_to_bonsai_config_keeps_its_folder(tmp_path, restore_exe):
    run, packages = run_dropping_restore(tmp_path, restore_exe, always=False, adds=True)
    assert run.returncode == 0, run.stdout + run.stderr
    assert (packages / "Bonsai.DAQmx.0.5.0").is_dir()  # Bonsai.config names it: removing it broke the workflow


def check(tmp_path: Path, config: str = CONFIG) -> subprocess.CompletedProcess:
    """setup-bonsai.ps1 from the stand-in install, its restore a Bonsai.exe that fails (where.exe): only the check passes."""
    env = tmp_path / ".bonsai"
    env.mkdir(exist_ok=True)
    (env / "Bonsai.config").write_text(config, encoding="utf-8")
    shutil.copy(Path(r"C:\Windows\System32\where.exe"), env / "Bonsai.exe")
    return subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(tmp_path / "site" / "coen_rigs" / "scripts" / "setup-bonsai.ps1"),
                           "-Environment", str(env)], stdin=subprocess.DEVNULL, capture_output=True, text=True)


def test_the_installed_packages_at_the_installed_version_pass_the_check(tmp_path):
    installed(tmp_path)
    run = check(tmp_path)
    assert "setup-bonsai:" not in run.stderr, run.stderr
    installed(tmp_path / "dev", "1.3.0-dev.gab12cd3", "1.3.0.dev0+gab12cd3")
    run = check(tmp_path / "dev", CONFIG.replace('"1.2.0"', '"1.3.0-dev.gab12cd3"'))
    assert "setup-bonsai:" not in run.stderr, run.stderr


def test_a_missing_or_stray_package_fails_loudly_before_the_restore(tmp_path):
    packages = installed(tmp_path).parents[1] / "packages"
    (packages / "CoenRigs.Zapit.1.2.0.nupkg").unlink()
    (packages / "CoenRigs.Core.1.1.0.nupkg").write_bytes(b"")
    run = check(tmp_path)
    assert run.returncode == 1
    assert "does not hold the 15 lab packages at 1.2.0; missing: CoenRigs.Zapit.1.2.0.nupkg; not expected: CoenRigs.Core.1.1.0.nupkg" in run.stderr
    assert not (tmp_path / ".bonsai" / "Packages").exists()


def test_a_record_listing_no_package_or_one_at_another_version_fails_loudly(tmp_path):
    record = installed(tmp_path).parents[1].parent / f"coen_rigs-{VERSION}.dist-info" / "RECORD"
    text = record.read_text(encoding="utf-8")
    record.write_text(text.replace("CoenRigs.Zapit.1.2.0.nupkg", "CoenRigs.Zapit.1.1.0.nupkg"), encoding="utf-8")
    run = check(tmp_path)
    assert run.returncode == 1 and "RECORD lists CoenRigs.Zapit.1.1.0.nupkg, not the lab packages at 1.2.0" in run.stderr, run.stderr
    record.write_text("coen_rigs/__init__.py,sha256=x,1\n", encoding="utf-8")
    run = check(tmp_path)
    assert run.returncode == 1 and "RECORD lists no coen_rigs/packages/*.nupkg" in run.stderr, run.stderr


def test_a_bonsai_config_pinning_another_version_or_no_install_fails_loudly(tmp_path):
    installed(tmp_path)
    run = check(tmp_path, CONFIG.replace('"1.2.0"', '"1.1.0"'))
    assert run.returncode == 1 and "Bonsai.config pins CoenRigs.Core 1.1.0, and the installed coen-rigs is 1.2.0" in run.stderr
    # Run from lib's source: no dist-info beside it.
    run = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(SCRIPTS / "setup-bonsai.ps1"),
                          "-Environment", str(tmp_path / ".bonsai")], stdin=subprocess.DEVNULL, capture_output=True, text=True)
    assert run.returncode == 1 and "coen_rigs-*.dist-info" in run.stderr
