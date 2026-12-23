import io
import json

import pytest
from pydantic import BaseModel, model_validator

from coen_rigs.trials import check_task


class Timing(BaseModel):
    iti: float
    consumption: float

    @model_validator(mode="after")
    def _fits(self):
        if self.consumption > self.iti:
            raise ValueError("consumption exceeds iti")
        return self


class Parameters(BaseModel):
    timing: Timing


def test_problems_word_the_models_refusals():
    assert check_task.problems(Parameters, {"timing": {"iti": 1, "consumption": 0.5}}) == []
    assert check_task.problems(Parameters, {"timing": {"iti": 1, "consumption": 2}}) == ["timing: consumption exceeds iti"]


def test_a_combinations_refusal_is_its_condition_and_the_models_words():
    message = ("trial_conditions[0] (visual) with {'target': 'left'}: 1 validation error for Task\n  Value error, consumption exceeds "
               "iti [type=value_error, input_value={}, input_type=dict]\n    For further information visit https://errors.pydantic.dev")
    inner = check_task._inner(message)  # pyright: ignore[reportPrivateUsage]
    assert inner == "trial_conditions[0] (visual): consumption exceeds iti"


def test_serves_one_answer_per_line(monkeypatch, capsys):
    monkeypatch.setattr(check_task, "model", lambda: Parameters)
    monkeypatch.setattr("sys.argv", ["check_task"])
    lines = [{"taskParameters": {"timing": {"iti": 1, "consumption": c}}} for c in (0.5, 2)]
    monkeypatch.setattr("sys.stdin", io.StringIO("".join(json.dumps(x) + "\n" for x in lines)))
    check_task.main()
    said = [json.loads(x) for x in capsys.readouterr().out.splitlines()]
    assert said == [{"model": f"{__name__}:Parameters"}, {"problems": []}, {"problems": ["timing: consumption exceeds iti"]}]


def test_no_model_says_why(monkeypatch, capsys):
    monkeypatch.setattr("sys.argv", ["check_task"])
    with pytest.raises(SystemExit):
        check_task.main()
    assert "coen_rigs.task entry points" in json.loads(capsys.readouterr().out)["error"]


def test_the_zapit_file_s_largest_ramp_down_is_the_context_where_the_file_is(tmp_path):
    # ZapitTests.cs's CheckReturnsTheCountAndTheMaxRampDown file: 0.4 s.
    path = tmp_path / "conditions.yml"
    path.write_text("stimLocations01:\n  offRampDownDuration_ms: 250\nstimLocations02:\n  offRampDownDuration_ms: 400\n", encoding="utf-8")
    on = {"optogenetics": {"device": "zapitBonsai", "zapitConditionsPath": str(path)}}
    assert check_task.context(on) == {"zapit_ramp_down_seconds": 0.4}
    assert check_task.context({"optogenetics": {**on["optogenetics"], "device": "none"}}) == {}
    assert check_task.context({"optogenetics": {"device": "zapitBonsai", "zapitConditionsPath": str(tmp_path / "gone.yml")}}) == {}
    # As Zapit writes a file (the share's): in each condition's Attributes
    path.write_text("stimLocations01:\n  ML: [1.5, -1.5]\n  AP: [-0.7, -0.7]\n"
                    "  Attributes: {laserPowerInMW: 3.0, offRampDownDuration_ms: 250.0}\n"
                    "stimLocations02:\n  Attributes: {laserPowerInMW: 3.0, offRampDownDuration_ms: 300.0}\n", encoding="utf-8")
    assert check_task.context(on) == {"zapit_ramp_down_seconds": 0.3}
    path.write_text("stimLocations01:\n  laserPowerInMW: 2\n", encoding="utf-8")  # the workflow refuses it at Go
    assert check_task.context(on) == {}


def test_a_zapit_daq_bank_s_longest_ramp_down_is_the_context_when_given(tmp_path):
    # Two conditions of 4000-row cycles at 100 kS/s; the longest laser-on tail is 10 cycles: 0.4 s.
    bank = tmp_path / "Settings_ZapitBank_x.json"
    variant = {"laser_on": True, "tail_cycles": 5}
    conditions = [{"scan_cycle": {"offset": 0, "length": 4000}, "variants": [variant, {"laser_on": False, "tail_cycles": 50}]},
                  {"scan_cycle": {"offset": 0, "length": 4000}, "variants": [{**variant, "tail_cycles": 10}]}]
    bank.write_text(json.dumps({"version": 2, "sample_rate": 100000, "conditions": conditions}), encoding="utf-8")
    on = {"optogenetics": {"device": "zapitBonsai", "zapitConditionsPath": str(tmp_path / "none.yml")}}
    assert check_task.context(on, str(bank)) == {"zapit_ramp_down_seconds": 0.4}
    assert check_task.context({"optogenetics": {**on["optogenetics"], "device": "none"}}, str(bank)) == {}
    assert check_task.context(on, str(tmp_path / "gone.json")) == {}
    bank.write_text(json.dumps({"version": 1}), encoding="utf-8")  # the workflow refuses it at Go
    assert check_task.context(on, str(bank)) == {}


def test_an_absent_null_or_empty_optogenetics_is_no_optogenetics():
    for parameters in ({}, {"optogenetics": None}, {"optogenetics": {}}):
        assert check_task.context(parameters) == {}
        assert check_task.problems(Parameters, {"timing": {"iti": 1, "consumption": 0.5}, **parameters}) == []


@pytest.mark.parametrize("opto", [["zapitBonsai"], "zapitBonsai", 1, [], "", 0, False])
def test_an_optogenetics_that_is_not_a_mapping_is_refused_naming_the_key(opto, tmp_path, monkeypatch, capsys):
    expected = f"optogenetics: expected a mapping (device, zapitConditionsPath), got {type(opto).__name__} {opto!r}"
    assert check_task.problems(Parameters, {"optogenetics": opto}) == [expected]
    with pytest.raises(TypeError, match="optogenetics: expected a mapping"):
        check_task.context({"optogenetics": opto})
    task = tmp_path / "task.yml"
    task.write_text(json.dumps({"taskParameters": {"timing": {"iti": 1, "consumption": 0.5}, "optogenetics": opto}}), encoding="utf-8")
    monkeypatch.setattr(check_task, "model", lambda: Parameters)
    monkeypatch.setattr("sys.argv", ["check_task", str(task)])
    with pytest.raises(SystemExit) as exit_:
        check_task.main()
    assert exit_.value.code == 1
    assert capsys.readouterr().out.strip() == f"{task}: {expected}"


def test_zapit_bonsai_is_optogenetics_on_and_matlab_zapit_s_record_label_is_refused(tmp_path):
    # optogenetics.device zapitBonsai reads the file; none, no device, or zapitMatlab (a record label, not a device) does not,
    # and a task file with zapitMatlab is refused in so many words, never run as none.
    path = tmp_path / "conditions.yml"
    path.write_text("stimLocations01:\n  offRampDownDuration_ms: 250\n", encoding="utf-8")
    assert check_task.context({"optogenetics": {"device": "zapitBonsai", "zapitConditionsPath": str(path)}}) == {"zapit_ramp_down_seconds": 0.25}
    assert check_task.context({"optogenetics": {"device": "zapitMatlab", "zapitConditionsPath": str(path)}}) == {}
    assert check_task.problems(Timing, {"optogenetics": {"device": "zapitMatlab"}}) == ["MATLAB Zapit is retired: set the device to zapitBonsai or none"]
    assert check_task.context({"optogenetics": {"device": "none", "zapitConditionsPath": str(path)}}) == {}
    assert check_task.context({"optogenetics": {"zapitConditionsPath": str(path)}}) == {}
