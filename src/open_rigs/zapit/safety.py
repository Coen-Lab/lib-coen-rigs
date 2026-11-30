"""The laser ceiling: ``ceiling_mw`` caps every control voltage open_rigs.zapit hands out, except the laser-curve
staircase (``laser_curve.staircase_volts``, which needs ``test_subject``). At or above the laser's maximum it
changes nothing. A ceiling of 0 means the laser is disabled: every laser volts value is 0 V."""
from __future__ import annotations

from open_rigs.zapit.laser import LaserCalibration


def laser_disabled(ceiling_mw: float) -> bool:
    return ceiling_mw <= 0


def max_control_volts(laser: LaserCalibration, ceiling_mw: float) -> float:
    if laser_disabled(ceiling_mw):
        return 0.0
    return laser.max_cv if ceiling_mw >= laser.max_mw else laser.mw_to_control(ceiling_mw, warn=None)


def laser_off_volts(laser: LaserCalibration) -> float:
    """The laser's off level: its 0 mW control volts (rig.yml's linear line, or the laser curve), within the control
    range and never above 0 V (a line whose 0 mW lies above 0 V keeps 0 V, below its 0 mW). One rig's line, 0 to 50.1 mW
    over -0.04 to 5 V, gives -0.04 V, where 0 V would be about +0.4 mW. lib-open-rigs' Rigs.Zapit.LaserOffControlVolts
    is the same rule on the linear line, ZapitDaq's off level before a bank is loaded. With a measured curve, the lower
    of the curve's and the line's: a curve flat at 0 mW below its threshold maps 0 mW to the knee, above the line's
    (ClaudioVisual, lib #18), and the bank's off level then matches ZapitDaq's before a bank loads."""
    line = LaserCalibration((laser.min_cv, laser.max_cv), (laser.min_mw, laser.max_mw)).mw_to_control(0.0, warn=None)
    return min(laser.mw_to_control(0.0, warn=None), line, 0.0)


def laser_volts(laser: LaserCalibration, mw: float, ceiling_mw: float) -> float:
    """Control volts for ``mw``, never above the ceiling's; 0 V when the laser is disabled."""
    if laser_disabled(ceiling_mw):
        return 0.0
    return min(laser.mw_to_control(min(float(mw), ceiling_mw), warn=None), max_control_volts(laser, ceiling_mw))
