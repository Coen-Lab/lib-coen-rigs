"""open_rigs.rigs.pfs on a copy of a free-running Zapit camera's .pfs (Mono12, every TriggerMode Off, 30.0003 Hz)."""
from pathlib import Path

from open_rigs.rigs import pfs

ZAPIT_PFS = Path(__file__).parent / "data" / "Zapit-Experiment.pfs"


def test_a_free_running_pfs_gives_its_rate():
    plain, selected, problem = pfs.read(ZAPIT_PFS)
    assert problem == "" and plain["PixelFormat"] == "Mono12"
    assert selected["TriggerMode"] == {"TriggerSelector=FrameBurstStart": "Off", "TriggerSelector=FrameStart": "Off"}
    assert pfs.free_running_hz(plain, selected) == 30.0003


def test_a_trigger_or_no_enabled_rate_gives_none():
    plain, selected, _ = pfs.read(ZAPIT_PFS)
    on = {**selected, "TriggerMode": {**selected["TriggerMode"], "TriggerSelector=FrameStart": "On"}}
    assert pfs.free_running_hz(plain, on) is None
    assert pfs.free_running_hz({**plain, "AcquisitionFrameRateEnable": "0"}, selected) is None
    assert pfs.free_running_hz({k: v for k, v in plain.items() if k != "AcquisitionFrameRate"}, selected) is None


def test_a_file_that_is_no_pfs_says_why(tmp_path):
    bad = tmp_path / "x.pfs"
    bad.write_text("ExposureTime\t1000\n", encoding="utf-8")
    assert pfs.read(bad)[2].startswith("its first line is not GenApi's persistence header")
    bad.write_text("﻿# " + pfs.HEADER + "\nExposureTime 1000\n", encoding="utf-8")
    assert pfs.read(bad)[2].startswith("line 2 is not a node, a tab and its value")
