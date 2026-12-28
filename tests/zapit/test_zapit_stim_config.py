import pytest

from coen_rigs.zapit.atlas import load_atlas
from coen_rigs.zapit.stim_config import StimConfig, StimConfigError, malformed_key_report, pattern_conditions


def test_load_and_roundtrip(data_dir, tmp_path):
    cfg = StimConfig.load(data_dir / "uniAndBilateral_5_conditions.yml")
    assert cfg.n_conditions == 5
    assert cfg.modulation_hz == 40
    assert cfg.conditions[2].n_points == 1
    assert cfg.conditions[3].n_points == 2
    out = cfg.save(tmp_path / "copy.yml")
    again = StimConfig.load(out)
    for a, b in zip(cfg.conditions, again.conditions):
        assert a.ml.tolist() == b.ml.tolist() and a.ap.tolist() == b.ap.tolist()
        assert a.laser_power_mw == b.laser_power_mw and a.type == b.type


def _one_condition(tmp_path, attributes: str, beside: str = ""):
    path = tmp_path / "conditions.yml"
    path.write_text("stimLocations01:\n  ML: 2.0\n  AP: -1.0\n  Class: stimulate\n  Type: unilateral_point\n" + beside +
                    f"  Attributes: {{laserPowerInMW: 2.0, offRampDownDuration_ms: 250.0{attributes}}}\nstimModulationFreqHz: 40.0\n",
                    encoding="utf-8")
    return path


def test_a_deliberate_control_is_read_from_its_attributes_and_saved_back(tmp_path):
    # A conditions editor writes `control: true` in a condition's Attributes; a save through StimConfig, and the
    # experiment's parameter log, keep it.
    cfg = StimConfig.load(_one_condition(tmp_path, ", control: true"))
    assert cfg.conditions[0].control is True
    assert cfg.conditions[0].to_yaml()["Attributes"]["control"] is True
    assert StimConfig.load(cfg.save(tmp_path / "copy.yml")).conditions[0].control is True
    plain = StimConfig.load(_one_condition(tmp_path, ""))
    assert plain.conditions[0].control is False and "control" not in plain.conditions[0].to_yaml()["Attributes"]


@pytest.mark.parametrize("attributes, beside, said", [
    (", control: yes please", "", "not true or false"),
    (", control: 1", "", "not true or false"),
    (", control: null", "", "not true or false"),
    (", Control: true", "", "in lower case"),
    ("", "  control: true\n", "beside Class and Type"),
])
def test_a_control_flag_that_would_read_as_absent_is_refused(tmp_path, attributes, beside, said):
    with pytest.raises(StimConfigError, match=said):
        StimConfig.load(_one_condition(tmp_path, attributes, beside))


@pytest.mark.parametrize("spelling, control", [("true", True), ("True", True), ("yes", True), ("on", True),
                                               ("false", False), ("no", False), ("off", False)])
def test_a_control_flag_reads_as_yaml_1_1_booleans_as_the_conditions_editor_reads_it(tmp_path, spelling, control):
    # safe_load is YAML 1.1, so yes and on are true; the conditions editor's own reader takes the file the same way, spelling
    # for spelling (y, 1, 'true' and null are refused by both), so a file never reads one way there and another here.
    assert StimConfig.load(_one_condition(tmp_path, f", control: {spelling}")).conditions[0].control is control


def test_malformed_keys(data_dir):
    with pytest.raises(StimConfigError, match="duplicate"):
        StimConfig.load(data_dir / "duplicate_keys.yml")
    with pytest.raises(StimConfigError, match="sequential"):
        StimConfig.load(data_dir / "gap_in_keys.yml")
    assert malformed_key_report("stimLocations01:\nstimLocations02:\n") == ""


def test_power_check(data_dir):
    cfg = StimConfig.load(data_dir / "power_exceeds.yml")
    assert cfg.conditions_exceeding_power(max_mw=57.0, blanking_time_ms=0.3)
    ok = StimConfig.load(data_dir / "power_ok.yml")
    assert ok.conditions_exceeding_power(max_mw=57.0, blanking_time_ms=0.3) == []


def test_peak_power_scaling(data_dir):
    cfg = StimConfig.load(data_dir / "uniAndBilateral_5_conditions.yml")
    single = cfg.peak_power_mw(2, 0.3)       # one point: 50 % duty -> double
    assert single == pytest.approx(2 * cfg.conditions[2].laser_power_mw)
    pair = cfg.peak_power_mw(0, 0.3)
    assert pair > single                     # blanking steals time from each of two points


def test_area_names(data_dir):
    cfg = StimConfig.load(data_dir / "visualAreas_5_points.yml")
    names = [n for c in cfg.conditions for n in c.area_names]
    assert any("visual" in n.lower() for n in names)
    atlas = load_atlas()
    assert atlas.area_at(0.0, 20.0) is None
    assert len(atlas.areas) == 43 and len(atlas.whole_brain) > 1000


def test_pattern_generator():
    conds = pattern_conditions([0, 0], "grid", 2.0, 3, 5.0, 250.0)
    assert len(conds) == 9
    cross = pattern_conditions([1, -2], "cross", 2.0, 3, 5.0, 250.0, bilateral=True)
    assert len(cross) == 5 and all(c.n_points == 2 for c in cross)
    with pytest.raises(ValueError):
        pattern_conditions([0, 0], "blob")


@pytest.mark.parametrize("old, new, said", [
    ("ML: 2.0", "ML: .nan", "Condition 1: ML is not a finite number"),
    ("AP: -1.0", "AP: .inf", "Condition 1: AP is not a finite number"),
    ("laserPowerInMW: 2.0", "laserPowerInMW: .nan", "Condition 1: laserPowerInMW is not a finite number"),
    ("laserPowerInMW: 2.0", "laserPowerInMW: -2", "Condition 1: laserPowerInMW is -2, below 0"),
    ("offRampDownDuration_ms: 250.0", "offRampDownDuration_ms: .nan", "Condition 1: offRampDownDuration_ms is not a finite number"),
    ("offRampDownDuration_ms: 250.0", "offRampDownDuration_ms: -5", "Condition 1: offRampDownDuration_ms is -5, below 0"),
    ("stimModulationFreqHz: 40.0", "stimModulationFreqHz: .inf", "stimModulationFreqHz must be positive and finite")])
def test_a_value_no_beam_can_take_is_refused_naming_it(tmp_path, old, new, said):
    path = _one_condition(tmp_path, "")
    path.write_text(path.read_text(encoding="utf-8").replace(old, new), encoding="utf-8")
    with pytest.raises(StimConfigError, match=said):
        StimConfig.load(path)
