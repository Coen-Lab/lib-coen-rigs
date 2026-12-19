"""Every rig.yml fixture loads through the lab rig model. A1, B1, B2, G1 and G2 are five rigs' rig.yml copied byte for byte
(Copy-Item) from the share's machines folder, last on 19 Dec 2026, and recopied, never edited, whenever the model changes a
key: a change of rig.yml's shape edits the model's own test rig.yml and the template, and these only by a recopy once the
share's files carry it. They hold what the model must keep reading: a reversed motor, both blue rigs' Zapit camera and zapit
block (one with a laser enable line), a microphone, the sync square with its height, and the LED arena. B2-both is a test input built from the blue rig's file before its
zapit block was filed, with ZapitDaq's fields; MATLAB Zapit's retired keys are refused."""
from pathlib import Path

import pytest
import yaml
from pydantic import ValidationError

from coen_rigs.components.video import PylonCamera
from coen_rigs.rigs.lab_rig import LabRig

FIXTURES = Path(__file__).parents[2] / "fixtures" / "rig-yml"


def load(rig: str) -> dict:
    return yaml.safe_load((FIXTURES / f"{rig}.yml").read_text(encoding="utf-8"))


@pytest.mark.parametrize("path", sorted(FIXTURES.glob("*.yml")), ids=lambda path: path.stem)
def test_every_fixture_loads(path):
    LabRig.model_validate(yaml.safe_load(path.read_text(encoding="utf-8")))


@pytest.mark.parametrize("rig, reversed_, zapit", [("B1", True, True), ("B2", None, True), ("G1", True, False), ("G2", None, False)])
def test_the_copies_keep_a_reversed_motor_the_zapit_camera_a_microphone_and_the_sync_square(rig, reversed_, zapit):
    model = LabRig.model_validate(load(rig))
    assert model.stepper_driver["a"].wiring.motor0.reversed is reversed_
    assert (model.zapit is not None) is zapit
    assert ("zapit" in model.camera and isinstance(model.camera["zapit"].root, PylonCamera)) is zapit
    assert model.microphone["ultraMic"].sample_rate == 192000
    square = model.projector.sync_square
    assert (square.azimuth, square.elevation, square.size, square.height) == (130, -22.5, 30, 40)


@pytest.mark.parametrize("rig, enable, off_volts, microns", [("B1", "port0/line2", 0.0, 11.72), ("B2", None, -0.5, 11.72)])
def test_the_blue_rigs_keep_their_laser_enable_line_off_level_and_camera_scale(rig, enable, off_volts, microns):
    zapit = LabRig.model_validate(load(rig)).zapit
    assert (zapit.laser_enable_channel, zapit.laser_min_max_control_volts[0], zapit.microns_per_pixel) == (enable, off_volts, microns)


def test_the_arena_copy_keeps_its_led_arena_tiles_and_spout_tiles():
    arena = LabRig.model_validate(load("A1")).led_arena["main"]
    assert len(arena.tiles) == 25
    assert sum(tile.led_count for tile in arena.tiles.values()) == arena.led_count == 400
    assert set(arena.spout_tiles) == {"left", "right"} and set(arena.spout_tiles.values()) <= set(arena.tiles)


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
