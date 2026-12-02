import pytest
import yaml

from open_rigs.zapit.rig_config import ZapitConfigError, ZapitRig, read_rig_zapit

BLOCK = {"device": "Dev1", "galvoXChannel": "ao0", "galvoYChannel": "ao1", "laserChannel": "ao2", "ledChannel": "ao3",
         "photodiodeChannel": "ai0", "triggerChannel": "PFI0", "sampleRate": 100000,
         "laserMinMaxMw": [0.0, 75.0], "laserMinMaxControlVolts": [0.0, 5.0], "ceilingMw": 20.0,
         "micronsPerPixel": 11.7, "voltsPerPixel": 0.0015,
         "invertXScanner": True,
         "camera": {"serialNumber": "40123456"}}


def test_a_full_block_reads():
    r = ZapitRig.from_dict(BLOCK)
    assert r.device == "Dev1" and r.ceiling_mw == 20.0 and r.invert_x_scanner and not r.invert_y_scanner
    assert r.laser().max_mw == 75.0
    assert r.camera.serial_number == "40123456" and r.camera.experiment_pfs_path == "calibration/Zapit-Experiment.pfs"


@pytest.mark.parametrize("key", [k for k in BLOCK if k != "invertXScanner"])
def test_a_missing_required_field_is_refused_by_name(key):
    b = {k: v for k, v in BLOCK.items() if k != key}
    with pytest.raises(ZapitConfigError, match=key):
        ZapitRig.from_dict(b)


@pytest.mark.parametrize("change", [{"ceilingMw": -1}, {"ceilingMw": True}, {"sampleRate": "fast"}, {"laserMinMaxMw": [5, 1]},
                                    {"safetyGate": {"layer": "software"}}, {"extra": 1},
                                    {"invertXScanner": "yes"}, {"earlyStopLeadSeconds": 0.1}, {"triggerFilterSeconds": 1e-4},
                                    {"camera": {}}, {"camera": {"serialNumber": "1", "x": "y"}},
                                    {"camera": {"serialNumber": ""}}, {"invertXscanner": True}, {"device": ""}])
def test_bad_values_are_refused(change):
    with pytest.raises(ZapitConfigError):
        ZapitRig.from_dict({**BLOCK, **change})


def test_the_laser_enable_channel_is_an_optional_do_line():
    assert ZapitRig.from_dict(BLOCK).laser_enable_channel is None
    assert ZapitRig.from_dict({**BLOCK, "laserEnableChannel": " port0/line0 "}).laser_enable_channel == "port0/line0"
    for bad in ("Dev1/port0/line0", "ao4", "", 0):
        with pytest.raises(ZapitConfigError, match="laserEnableChannel"):
            ZapitRig.from_dict({**BLOCK, "laserEnableChannel": bad})


def test_a_camera_still_carrying_record_crop_is_refused_as_removed():
    for value in (True, False):
        with pytest.raises(ZapitConfigError, match=r"zapit\.camera\.recordCrop has been removed"):
            ZapitRig.from_dict({**BLOCK, "camera": {"serialNumber": "1", "recordCrop": value}})


def test_the_camera_whites_default_and_read():
    camera = ZapitRig.from_dict(BLOCK).camera
    assert (camera.recording_white_counts, camera.view_white_percentile, camera.view_min_white_counts,
            camera.view_white_margin) == (4095.0, 97.3, 16.0, 1.0)
    given = {"serialNumber": "1", "calibrationPfsPath": "c.pfs", "recordingWhiteCounts": 1024, "viewWhitePercentile": 0,
             "viewMinWhiteCounts": 8, "viewWhiteMargin": 1.25}
    camera = ZapitRig.from_dict({**BLOCK, "camera": given}).camera
    assert camera.calibration_pfs_path == "c.pfs" and camera.experiment_pfs_path == "calibration/Zapit-Experiment.pfs"
    assert (camera.recording_white_counts, camera.view_white_percentile, camera.view_min_white_counts,
            camera.view_white_margin) == (1024.0, 0.0, 8.0, 1.25)


@pytest.mark.parametrize("key, bad", [("recordingWhiteCounts", 0), ("recordingWhiteCounts", 70000), ("recordingWhiteCounts", "4095"),
                                      ("viewWhitePercentile", 100.5), ("viewWhitePercentile", -1), ("viewMinWhiteCounts", 0),
                                      ("viewWhiteMargin", 0), ("viewWhiteMargin", True), ("viewWhiteMargin", float("nan"))])
def test_a_bad_camera_white_is_refused_by_name(key, bad):
    with pytest.raises(ZapitConfigError, match=rf"zapit\.camera\.{key} must be a number"):
        ZapitRig.from_dict({**BLOCK, "camera": {"serialNumber": "1", key: bad}})


def test_a_zero_ceiling_means_laser_disabled_and_reads():
    assert ZapitRig.from_dict({**BLOCK, "ceilingMw": 0}).ceiling_mw == 0.0


def test_read_from_a_rig_yml(tmp_path):
    p = tmp_path / "rig.yml"
    p.write_text(yaml.safe_dump({"rootPath": "C:/data", "zapit": BLOCK}))
    rig = read_rig_zapit(p)
    assert rig is not None and rig.microns_per_pixel == 11.7
    p.write_text(yaml.safe_dump({"rootPath": "C:/data"}))
    assert read_rig_zapit(p, require=False) is None
    with pytest.raises(ZapitConfigError, match="no zapit block"):
        read_rig_zapit(p)


def test_new_keys_are_read():
    r = ZapitRig.from_dict({**BLOCK, "blankingTimesMs": [0.4, -0.1, 0.2]})
    assert r.blanking_times_ms == (0.4, -0.1, 0.2)
    d = ZapitRig.from_dict(BLOCK)
    assert d.blanking_times_ms == (0.3, -0.12, 0.25)


@pytest.mark.parametrize("change", [{"blankingTimesMs": [0.3, 0.1]}, {"blankingTimesMs": "x"},
                                    {"blankingTimesMs": [0, 0, 0]}, {"hostname": "x"}, {"host": "localhost"}, {"port": 1488},
                                    {"hardwareTriggered": True}])
def test_bad_new_keys_are_refused(change):
    with pytest.raises(ZapitConfigError):
        ZapitRig.from_dict({**BLOCK, **change})


def test_the_old_max_trial_seconds_is_an_unknown_key():
    # A trial's length is the task's (its Arm's duration, ZapitBank.LongestTrialSeconds at most), never rig.yml's.
    with pytest.raises(ZapitConfigError, match="unknown keys: maxTrialSeconds"):
        ZapitRig.from_dict({**BLOCK, "maxTrialSeconds": 3.0})


@pytest.mark.parametrize("key", ["ceilingMw", "sampleRate", "voltsPerPixel"])
@pytest.mark.parametrize("value", [float("nan"), float("inf")])
def test_a_number_that_is_not_finite_is_refused_by_both_validators(key, value):
    from pydantic import ValidationError

    from open_rigs.components.zapit import Zapit
    with pytest.raises(ZapitConfigError, match=key):
        ZapitRig.from_dict({**BLOCK, key: value})
    with pytest.raises(ValidationError):
        Zapit.model_validate({**BLOCK, key: value})


def test_a_laser_pair_that_is_not_finite_is_refused():
    with pytest.raises(ZapitConfigError, match="laserMinMaxMw"):
        ZapitRig.from_dict({**BLOCK, "laserMinMaxMw": [0.0, float("inf")]})


@pytest.mark.parametrize("value", [float("nan"), float("inf")])
def test_blanking_times_must_be_finite_and_named(value):
    with pytest.raises(ZapitConfigError, match="blankingTimesMs"):
        ZapitRig.from_dict({**BLOCK, "blankingTimesMs": [0.3, value, 0.0]})


def test_a_key_yaml_does_not_read_as_text_or_a_root_that_is_no_mapping_is_refused_by_name():
    with pytest.raises(ZapitConfigError, match="unknown keys: 1, None"):
        ZapitRig.from_dict({**BLOCK, 1: "x", None: "y"})
    for text in (["a", "b"], 5):
        with pytest.raises(ZapitConfigError, match="must be a mapping"):
            read_rig_zapit(text)
