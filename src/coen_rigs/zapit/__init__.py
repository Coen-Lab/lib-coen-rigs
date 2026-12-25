"""coen_rigs.zapit: the Zapit maths, free of hardware, Qt and sockets.

Licensed LGPL-2.1-only, upstream's terms (Zapit-Optostim/zapit): see LICENSE in this folder.
"""
from importlib.metadata import PackageNotFoundError, version as _version

try:
    __version__ = _version("coen-rigs")
except PackageNotFoundError:  # a source checkout that is not installed
    __version__ = "0.1.0"


def _install_record(text: str | None) -> tuple[bool, str | None]:
    """One PEP 610 ``direct_url.json`` as (editable, commit); an unreadable record counts as absent."""
    import json

    try:
        record = json.loads(text) if text else {}
        editable = bool(record.get("dir_info", {}).get("editable"))
        commit = record.get("vcs_info", {}).get("commit_id")
    except (ValueError, AttributeError):
        return False, None
    return editable, commit if isinstance(commit, str) and commit else None


def _installed_commit() -> tuple[bool, str | None]:
    """(installed, commit) from the install's PEP 610 record; installed is False when the package is editable or not
    installed. Every coen-rigs record on the path is read: with ``src`` first on it (pytest), the checkout's
    ``coen_rigs.egg-info`` comes before the editable install's record."""
    from importlib.metadata import distributions

    records = [_install_record(d.read_text("direct_url.json")) for d in distributions(name="coen-rigs")]
    if not records or any(editable for editable, _ in records):
        return False, None
    return True, records[0][1]


def source() -> str:
    """The code that ran, for the records it writes. A built install (a release or dev wheel): its full version, which
    a dev build's ``+g<sha>`` already names. Installed from git: ``<version>+g<commit12>``, the commit from the install
    record. Editable, or not installed: ``<version>+g<commit12>[-dirty]`` from the checkout that tracks this folder
    (-dirty for local edits), the version alone when no checkout tracks it or git is not on the PATH. Only those last two
    run git. A git that does not answer in 60 s raises ``subprocess.TimeoutExpired``: the version alone would name a
    release that did not run (a loaded PC can take over 5 s to start git)."""
    import subprocess
    from pathlib import Path

    installed, commit = _installed_commit()
    if installed:
        return f"{__version__.split('+')[0]}+g{commit[:12]}" if commit else __version__
    base = __version__.split("+")[0]

    def git(*args):
        return subprocess.run(["git", "-C", str(Path(__file__).resolve().parent), *args], capture_output=True,
                              text=True, timeout=60, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))

    try:
        # Only a checkout that tracks this folder says which code ran (not an install inside another repo).
        if git("ls-files", "--error-unmatch", "__init__.py").returncode:
            return base
        head = git("rev-parse", "--short=12", "HEAD")
        if head.returncode:
            return base
        dirty = git("status", "--porcelain", "--untracked-files=no", "--", ".").stdout.strip()
    except OSError:  # no git to ask
        return base
    return f"{base}+g{head.stdout.strip()}{'-dirty' if dirty else ''}"
