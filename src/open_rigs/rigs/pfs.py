"""A Pylon camera settings file (.pfs, GenApi's persistence file), as the PylonCamera entry's pfsPath names it."""
import math
from pathlib import Path

HEADER = "{05D8C294-F295-4dfb-9D01-096BD04049F4}"  # GenApi's persistence file: its first line


def read(path: str | Path) -> tuple[dict[str, str], dict[str, dict[str, str]], str]:
    """A .pfs's {node: value} for nodes with no selector, {node: {selector: value}} for those with one
    ("TriggerMode\\t{TriggerSelector=FrameStart}\\tOff"), and why it is not a .pfs, "" when it is. Comments (#) and blank
    lines are left out; any other line must be a node, a tab and its value. A leading byte order mark (Notepad's,
    PowerShell 5.1's -Encoding UTF8) is no part of the header: Pylon reads such a file."""
    plain: dict[str, str] = {}
    selected: dict[str, dict[str, str]] = {}
    lines = Path(path).read_text(encoding="utf-8", errors="replace").removeprefix("﻿").splitlines()
    if not lines or HEADER.lower() not in lines[0].lower():
        return {}, {}, f"its first line is not GenApi's persistence header (# {HEADER}), so it is not a Pylon .pfs"
    for number, line in enumerate(lines, 1):
        if not line.strip() or line.lstrip().startswith("#"):
            continue
        parts = line.rstrip("\r\n").split("\t")
        if len(parts) == 2 and parts[0].strip():
            plain[parts[0].strip()] = parts[1].strip()
        elif len(parts) == 3 and parts[0].strip() and parts[1].startswith("{") and parts[1].endswith("}"):
            selected.setdefault(parts[0].strip(), {})[parts[1][1:-1].strip()] = parts[2].strip()
        else:
            return {}, {}, f"line {number} is not a node, a tab and its value ({line.strip()[:60]!r})"
    if not plain and not selected:
        return {}, {}, "it names no camera settings"
    return plain, selected, ""


def free_running_hz(plain: dict[str, str], selected: dict[str, dict[str, str]]) -> float | None:
    """The rate a camera opened from this .pfs runs at by itself: its AcquisitionFrameRate when AcquisitionFrameRateEnable
    is 1 and every TriggerMode is Off; None when a trigger runs it or the file gives no such rate."""
    modes = [plain["TriggerMode"]] if "TriggerMode" in plain else []
    modes += list(selected.get("TriggerMode", {}).values())
    if any(mode != "Off" for mode in modes) or plain.get("AcquisitionFrameRateEnable") != "1":
        return None
    try:
        hz = float(plain.get("AcquisitionFrameRate", ""))
    except ValueError:
        return None
    return hz if math.isfinite(hz) and hz > 0 else None
