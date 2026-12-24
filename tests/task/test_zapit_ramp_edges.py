"""coen_rigs.components.zapit: the edges of the ramp-down readers that a mutation run found untested."""

import json

import pytest

from coen_rigs.components.zapit import bank_ramp_down_seconds, max_ramp_down_seconds


def _conditions(tmp_path, text):
    path = tmp_path / "conditions.yml"
    path.write_text(text, encoding="utf-8")
    return path


def test_only_numbered_stim_locations_are_conditions(tmp_path):
    path = _conditions(tmp_path, "stimLocations01:\n  offRampDownDuration_ms: 250\nstimLocationsNotes:\n  offRampDownDuration_ms: 900\n")
    assert max_ramp_down_seconds(path) == pytest.approx(0.25)


def test_a_conditions_file_with_no_conditions_says_so(tmp_path):
    with pytest.raises(ValueError, match="has no conditions"):
        max_ramp_down_seconds(_conditions(tmp_path, "laserPowerInMW: 2\n"))


def test_a_condition_without_a_ramp_down_is_refused_not_skipped(tmp_path):
    path = _conditions(tmp_path, "stimLocations01:\n  offRampDownDuration_ms: 250\nstimLocations02:\n  laserPowerInMW: 2\n")
    with pytest.raises(ValueError, match="stimLocations02 with no offRampDownDuration_ms"):
        max_ramp_down_seconds(path)


def test_a_bank_of_another_version_is_refused(tmp_path):
    bank = tmp_path / "Settings_ZapitBank_x.json"
    conditions = [{"scan_cycle": {"offset": 0, "length": 4000}, "variants": [{"laser_on": True, "tail_cycles": 5}]}]
    bank.write_text(json.dumps({"version": 3, "sample_rate": 100000, "conditions": conditions}), encoding="utf-8")
    with pytest.raises(ValueError, match="version 3 Zapit bank"):
        bank_ramp_down_seconds(bank)
