"""The four rigs' rig.yml as they are on the share (fixtures/rig-yml, byte copies but for the ZapitTrigger line in pulse mode,
DO3 in outputPulseEnable with a 10 s FixedPulse, which the lab rig model requires, and each camera's discriminatorType line:
no zapit block on any) load unchanged, and so does a blue rig carrying ZapitDaq's fields and the Zapit camera (B2-both);
MATLAB Zapit's retired keys are refused."""
from pathlib import Path

import pytest
import yaml
from pydantic import ValidationError

from coen_rigs.components.video import PylonCamera
from coen_rigs.rigs.lab_rig import LabRig

FIXTURES = Path(__file__).parents[2] / "fixtures" / "rig-yml"


def load(rig: str) -> dict:
    return yaml.safe_load((FIXTURES / f"{rig}.yml").read_text(encoding="utf-8"))


@pytest.mark.parametrize("rig", ["B1", "B2", "G1", "G2"])
def test_the_domes_rig_yml_load_unchanged(rig):
    assert LabRig.model_validate(load(rig)).zapit is None


def test_a_blue_rig_carries_zapit_daq_s_fields():
    rig = LabRig.model_validate(load("B2-both"))
    zapit, camera = rig.zapit, rig.camera["zapit"].root
    assert zapit is not None and zapit.has_daq and isinstance(camera, PylonCamera)
    assert (zapit.device, zapit.trigger_channel, zapit.camera, camera.pfs_path) == ("Dev1", "PFI0", "Camera-Zapit", "calibration/Zapit-Experiment.pfs")


@pytest.mark.parametrize("key, value", [("host", "127.0.0.1"), ("port", 1488), ("hardwareTriggered", True)])
def test_matlab_zapit_s_retired_keys_are_refused(key, value):
    rig = load("B2-both")
    rig["zapit"][key] = value
    with pytest.raises(ValidationError, match=key):
        LabRig.model_validate(rig)


def test_some_of_zapit_daq_s_fields_are_refused():
    rig = load("B2-both")
    del rig["zapit"]["ceilingMw"], rig["zapit"]["voltsPerPixel"]
    with pytest.raises(ValidationError, match="but not ceilingMw, voltsPerPixel"):
        LabRig.model_validate(rig)


def test_a_zero_ceiling_means_laser_disabled_and_a_negative_one_is_refused():
    rig = load("B2-both")
    rig["zapit"]["ceilingMw"] = 0
    assert LabRig.model_validate(rig).zapit.ceiling_mw == 0
    rig["zapit"]["ceilingMw"] = -1
    with pytest.raises(ValidationError):
        LabRig.model_validate(rig)


def test_rising_laser_limits():
    rig = load("B2-both")
    rig["zapit"]["laserMinMaxMw"] = [50, 0]
    with pytest.raises(ValidationError, match="laserMinMaxMw must rise"):
        LabRig.model_validate(rig)
