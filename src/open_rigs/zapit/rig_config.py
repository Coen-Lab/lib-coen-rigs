"""The native fields of a rig's rig.yml ``zapit`` block, in one dataclass.

Hand-written per rig; wiring and limits only (calibrations, the sample and the bank live elsewhere). A missing
required field, an unknown key or a bad value is refused with the field named: a rig never runs on a guess.

``blankingTimesMs`` (blanking time, onset shift, offset shift) falls back to 0.3, -0.12, 0.25 (MATLAB Zapit's) only when
the key is absent; a present value is used as given. The calibration ``.pfs`` is ``camera.calibrationPfsPath``.
``laserEnableChannel`` (a DO line on the device, e.g. ``port0/line0``) is the laser's digital enable, which ZapitDaq
holds high exactly while the laser is above its off level; absent, no such line is driven.
"""
from __future__ import annotations

import math
import re
from dataclasses import dataclass
from pathlib import Path

import yaml

from open_rigs.zapit.laser import LaserCalibration

_REQUIRED = ("device", "galvoXChannel", "galvoYChannel", "laserChannel", "ledChannel", "photodiodeChannel",
             "triggerChannel", "sampleRate", "laserMinMaxMw", "laserMinMaxControlVolts", "ceilingMw",
             "micronsPerPixel", "voltsPerPixel", "camera")
_OPTIONAL = ("invertXScanner", "invertYScanner", "blankingTimesMs", "laserEnableChannel")
MATLAB_BLANKING_MS = (0.3, -0.12, 0.25)
_CAMERA = ("serialNumber", "experimentPfsPath", "calibrationPfsPath")
# The camera's numbers, each with its default, its field and its range (above 0 unless it may be 0, at most the top): the
# recording's fixed white (Mono12 counts), and the live view's and setup stills' white (the frame's percentile, at least
# the least white, times the margin).
_CAMERA_NUMBERS = {"recordingWhiteCounts": (4095.0, "recording_white_counts", False, 65535.0),
                   "viewWhitePercentile": (97.3, "view_white_percentile", True, 100.0),
                   "viewMinWhiteCounts": (16.0, "view_min_white_counts", False, 65535.0),
                   "viewWhiteMargin": (1.0, "view_white_margin", False, 100.0)}
_CAMERA_REMOVED = ("recordCrop",)   # the mp4's crop is now the video crop the app sends (Zapit-Main.VideoCrop)


class ZapitConfigError(ValueError):
    pass


@dataclass(frozen=True)
class ZapitCamera:
    serial_number: str
    experiment_pfs_path: str = "calibration/Zapit-Experiment.pfs"          # relative to rig.yml's folder
    calibration_pfs_path: str = "calibration/Zapit-Calibration.pfs"
    recording_white_counts: float = 4095.0   # the Mono12 count the mp4 shows as 255, every frame
    view_white_percentile: float = 97.3      # the live view's and stills' white: this percentile of the 8 x 8 average,
    view_min_white_counts: float = 16.0      # at least this many counts,
    view_white_margin: float = 1.0           # times this


@dataclass(frozen=True)
class ZapitRig:
    device: str                     # NI device, e.g. "Dev1"
    galvo_x_channel: str            # AO lines, e.g. "ao0"
    galvo_y_channel: str
    laser_channel: str
    led_channel: str
    photodiode_channel: str         # AI line, e.g. "ai0"
    trigger_channel: str            # PFI line the Harp trigger arrives on, e.g. "PFI0"
    sample_rate: float              # Hz
    laser_min_max_mw: tuple[float, float]
    laser_min_max_control_volts: tuple[float, float]
    ceiling_mw: float               # caps every volts value handed out (not the laser-curve staircase); 0 = laser disabled
    microns_per_pixel: float
    volts_per_pixel: float
    camera: ZapitCamera
    invert_x_scanner: bool = False
    invert_y_scanner: bool = False
    blanking_times_ms: tuple[float, float, float] = MATLAB_BLANKING_MS   # blanking time, onset shift, offset shift
    laser_enable_channel: str | None = None   # DO line, e.g. "port0/line0": the laser's digital enable; None for none

    @classmethod
    def from_dict(cls, block: object) -> "ZapitRig":
        if not isinstance(block, dict):
            raise ZapitConfigError("The rig.yml zapit block must be a mapping")
        missing = [k for k in _REQUIRED if block.get(k) is None]
        if missing:
            raise ZapitConfigError(f"rig.yml zapit block is missing: {', '.join(missing)}")
        unknown = sorted(str(k) for k in set(block) - set(_REQUIRED) - set(_OPTIONAL))
        if unknown:
            raise ZapitConfigError(f"rig.yml zapit block has unknown keys: {', '.join(unknown)}")
        b = block

        def text(k):
            if not isinstance(b[k], str) or not b[k].strip():
                raise ZapitConfigError(f"zapit.{k} must be a non-empty string")
            return b[k].strip()

        def num(k, positive=True):
            v = b[k]
            if (isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(v) or v < 0
                    or (positive and v == 0)):
                raise ZapitConfigError(f"zapit.{k} must be {'a positive' if positive else 'a non-negative'} number, not {v!r}")
            return float(v)

        def pair(k):
            v = b[k]
            if (not isinstance(v, (list, tuple)) or len(v) != 2 or any(isinstance(x, bool) or not isinstance(
                    x, (int, float)) or not math.isfinite(x) for x in v) or not v[1] > v[0]):
                raise ZapitConfigError(f"zapit.{k} must be two numbers rising from the first to the second")
            return float(v[0]), float(v[1])

        def flag(k):
            v = b.get(k, False)
            if not isinstance(v, bool):
                raise ZapitConfigError(f"zapit.{k} must be true or false")
            return v

        blanking = MATLAB_BLANKING_MS
        if "blankingTimesMs" in b:
            v = b["blankingTimesMs"]
            if (not isinstance(v, (list, tuple)) or len(v) != 3 or any(
                    isinstance(x, bool) or not isinstance(x, (int, float)) or not math.isfinite(x) for x in v) or v[0] <= 0):
                raise ZapitConfigError("zapit.blankingTimesMs must be three finite numbers, the first positive")
            blanking = (float(v[0]), float(v[1]), float(v[2]))
        enable = None
        if "laserEnableChannel" in b:
            enable = b["laserEnableChannel"]
            if not isinstance(enable, str) or not re.fullmatch(r"port\d+/line\d+", enable.strip()):
                raise ZapitConfigError(f"zapit.laserEnableChannel must be a DO line such as port0/line0, not {enable!r}")
            enable = enable.strip()
        c = b["camera"]
        removed = [k for k in _CAMERA_REMOVED if isinstance(c, dict) and k in c]
        if removed:
            raise ZapitConfigError(f"zapit.camera.{removed[0]} has been removed (the app sends the mp4's crop, Zapit-Main.VideoCrop): take it out of rig.yml")
        if not isinstance(c, dict) or set(c) - set(_CAMERA) - set(_CAMERA_NUMBERS) or any(
                not isinstance(c.get(k, "x"), str) or not c.get(k, "x").strip() for k in _CAMERA):
            raise ZapitConfigError(f"zapit.camera must be a mapping of {', '.join(_CAMERA)} (non-empty text) "
                                   f"and {', '.join(_CAMERA_NUMBERS)} (numbers)")
        if "serialNumber" not in c:
            raise ZapitConfigError("zapit.camera.serialNumber is missing")
        fields = {"experiment_pfs_path": "experimentPfsPath", "calibration_pfs_path": "calibrationPfsPath"}
        given = {field: c[k].strip() for field, k in fields.items() if k in c}
        for k, (default, field, zero, top) in _CAMERA_NUMBERS.items():
            v = c.get(k, default)
            if (isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(v) or v > top
                    or v < 0 or (v == 0 and not zero)):
                raise ZapitConfigError(f"zapit.camera.{k} must be a number {'from 0' if zero else 'above 0'} "
                                       f"to {top:g}, not {v!r}")
            given[field] = float(v)
        camera = ZapitCamera(c["serialNumber"].strip(), **given)
        mw, cv = pair("laserMinMaxMw"), pair("laserMinMaxControlVolts")
        rig = cls(text("device"), text("galvoXChannel"), text("galvoYChannel"), text("laserChannel"),
                  text("ledChannel"), text("photodiodeChannel"), text("triggerChannel"), num("sampleRate"), mw, cv,
                  num("ceilingMw", positive=False),
                  num("micronsPerPixel"), num("voltsPerPixel"), camera, flag("invertXScanner"),
                  flag("invertYScanner"), blanking, enable)
        return rig

    def laser(self, fit=None) -> LaserCalibration:
        return LaserCalibration(self.laser_min_max_control_volts, self.laser_min_max_mw, fit)


def read_rig_zapit(rig_yml, require: bool = True) -> ZapitRig | None:
    """The ``zapit`` block of a rig.yml (path, or the loaded mapping). No block: None when ``require`` is False
    (a desk or a rig without Zapit), otherwise refused."""
    if isinstance(rig_yml, (str, Path)):
        rig_yml = yaml.safe_load(Path(rig_yml).read_text(encoding="utf-8")) or {}
    if not isinstance(rig_yml, dict):
        raise ZapitConfigError("rig.yml must be a mapping with a zapit block")
    block = rig_yml.get("zapit")
    if block is None:
        if require:
            raise ZapitConfigError("rig.yml has no zapit block")
        return None
    return ZapitRig.from_dict(block)
