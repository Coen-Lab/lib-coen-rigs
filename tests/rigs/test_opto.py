"""A conditioned task's trial optogenetics (open_rigs.rigs.opto): the block, the Go rules C#'s OpenRigs.Opto OptoExperiment
shares, the trial buffer and the migration from the old block."""

import json
import re
from pathlib import Path

import pytest
from pydantic import ValidationError

from open_rigs.rigs import opto
from open_rigs.rigs.opto import (
    BankTiming,
    LaserEndMode,
    OptoDevice,
    Optogenetics,
    laser_limit,
    migrate_experiments_jsonl,
    migrate_task_file,
    migrate_values,
    optogenetics_problems,
    outcome_cap_seconds,
    overhead_seconds,
    trigger_pulse_width_ms,
)

ROOT = Path(__file__).parents[2]
OPTO = {"laserOnProbability": 0.5, "laserToStimulusSeconds": 0.1, "trialsBeforeLaser": 0, "laserDurationSeconds": 2.5}
ON = {**OPTO, "device": "zapitBonsai", "zapitConditionsPath": "c.yml", "laserPowerMw": 3}


def test_the_block_defaults_to_no_device_and_has_no_lab_default_for_the_design():
    block = Optogenetics.model_validate(OPTO)
    assert block.device == OptoDevice.NONE and not block.on and block.laser_end == LaserEndMode.DURATION
    with pytest.raises(ValidationError) as error:
        Optogenetics.model_validate({})
    assert {e["loc"][0] for e in error.value.errors()} == {"laserOnProbability", "laserToStimulusSeconds", "trialsBeforeLaser"}


@pytest.mark.parametrize("old", ["enabled", "zapitBonsai", "zapitMatlab", "laserCapSeconds"])
def test_an_old_key_is_an_unknown_key(old):
    with pytest.raises(ValidationError, match="Extra inputs are not permitted"):
        Optogenetics.model_validate({**OPTO, old: True})


def test_a_device_needs_a_file_and_a_power():
    assert Optogenetics.model_validate(ON).on
    with pytest.raises(ValidationError, match="zapitConditionsPath is empty"):
        Optogenetics.model_validate({**ON, "zapitConditionsPath": ""})
    with pytest.raises(ValidationError, match="laserPowerMw is not set"):
        Optogenetics.model_validate({**ON, "laserPowerMw": None})
    with pytest.raises(ValidationError, match="finite"):
        Optogenetics.model_validate({**OPTO, "laserPowerMw": float("inf")})


def test_laser_duration_is_required_unless_the_laser_ends_at_the_outcome_and_absent_then():
    with pytest.raises(ValidationError, match="laserDurationSeconds must be given with optogenetics.laserEnd duration"):
        Optogenetics.model_validate({**OPTO, "laserDurationSeconds": None})
    with pytest.raises(ValidationError, match="must be absent with optogenetics.laserEnd outcome"):
        Optogenetics.model_validate({**OPTO, "laserEnd": "outcome"})
    assert Optogenetics.model_validate({**OPTO, "laserEnd": "outcome", "laserDurationSeconds": None}).laser_duration_seconds is None


def test_a_task_restricts_its_laser_ends():
    class OutcomeOnly(Optogenetics):
        LASER_ENDS = (LaserEndMode.OUTCOME,)

    with pytest.raises(ValidationError, match="laserEnd duration is not this task's: one of outcome"):
        OutcomeOnly.model_validate(OPTO)
    OutcomeOnly.model_validate({**OPTO, "laserEnd": "outcome", "laserDurationSeconds": None})
    # One enum in every task's schema, so the generated C# is the same.
    assert OutcomeOnly.model_json_schema()["$defs"]["LaserEndMode"]["enum"] == ["duration", "stimulusOff", "outcome"]


@pytest.mark.parametrize("lead, why", [(0.07, "whole number of 0.05 s steps"), (0.25, "at most 0.2 s"), (float("nan"), "finite")])
def test_the_lead_is_whole_steps_and_at_most_point_two(lead, why):
    with pytest.raises(ValidationError, match=why):
        Optogenetics.model_validate({**OPTO, "laserToStimulusSeconds": lead})
    Optogenetics.model_validate({**OPTO, "laserToStimulusSeconds": -0.35})


def test_the_schema_holds_the_launcher_s_rules():
    # One if/then, each open (the launcher closes every object that lists properties; Bonsai.Sgen takes no allOf or else).
    schema = Optogenetics.model_json_schema(by_alias=True)
    assert "allOf" not in schema and "else" not in schema
    assert schema["if"]["properties"]["device"] == {"enum": ["zapitBonsai", "zapitMatlab"]}
    assert schema["then"]["required"] == ["laserPowerMw"]
    assert schema["if"]["additionalProperties"] is True and schema["then"]["additionalProperties"] is True


def _task(device="zapitBonsai", end="duration", iti=2.5, to_window=0.5, window: float | None = 2.0, lead=0.1, duration=2.5, stimulus=None, label=None):
    return {**({"label": label} if label else {}),
            "trialStructure": {"itiMinSeconds": iti, "stimulusToResponseWindowSeconds": to_window, "responseWindowSeconds": window},
            "stimulus": {"durationSeconds": stimulus},
            "optogenetics": {"device": device, "laserEnd": end, "laserToStimulusSeconds": lead, "laserDurationSeconds": None if end == "outcome" else duration}}


def test_the_problems_are_the_lead_and_with_a_device_the_laser_s_end_and_limit():
    assert optogenetics_problems(_task(), [_task()]) == []
    short = _task(iti=0.25, label="S2")
    assert optogenetics_problems(_task(device="none"), [_task(device="none"), short])[0].startswith(
        "optogenetics.laserToStimulusSeconds (0.1 s) plus the 0.2 s arm time must be at most trialStructure.itiMinSeconds (0.25 s) in Stage S2")
    assert "laserEnd outcome needs trialStructure.responseWindowSeconds" in optogenetics_problems(_task(end="outcome"), [_task(end="outcome", window=None)])[0]
    assert "the cap would end the laser before the stimulus off" in optogenetics_problems(_task(end="stimulusOff"), [_task(end="stimulusOff", stimulus=2.5)])[0]
    assert "must be at most" in optogenetics_problems(_task(duration=5.0), [_task(duration=5.0)])[0]
    ramp = optogenetics_problems(_task(device="zapitMatlab"), [_task(device="zapitMatlab", iti=0.6)], BankTiming(0, 0.5))
    assert any("the Zapit ramp-down (0.5 s) must be at most 0.3 s" in p for p in ramp)


def test_the_outcome_cap_is_the_longest_trigger_to_window_close_plus_a_quarter_second():
    assert outcome_cap_seconds([_task(window=12, to_window=0), _task(window=2)]) == pytest.approx(12.35)
    assert outcome_cap_seconds([_task(window=None)]) is None


def test_each_device_s_overhead():
    bank = BankTiming(0.025, 0.25)
    assert overhead_seconds(OptoDevice.ZAPIT_BONSAI, LaserEndMode.DURATION, bank) == pytest.approx(0.525)
    assert overhead_seconds(OptoDevice.ZAPIT_BONSAI, LaserEndMode.OUTCOME, bank) == pytest.approx(0.625)
    assert overhead_seconds(OptoDevice.ZAPIT_MATLAB, LaserEndMode.DURATION, BankTiming(0, 0.25)) == pytest.approx(0.45)
    assert overhead_seconds(OptoDevice.ZAPIT_MATLAB, LaserEndMode.OUTCOME, BankTiming(0, 0.25)) == pytest.approx(0.7)
    assert overhead_seconds(OptoDevice.NONE, LaserEndMode.OUTCOME, bank) == 0


def _vectors():
    return json.loads((ROOT / opto.VECTORS_PATH).read_text(encoding="utf-8"))["vectors"]


def test_laser_limit_agrees_with_every_vector():
    vectors = _vectors()
    assert len(vectors) >= 270
    for vector in vectors:
        o = vector["taskParameters"]["optogenetics"]
        rows = [{"weight": c["weight"],
                 "trialStructure": {k: c.get(k) for k in ("itiMinSeconds", "stimulusToResponseWindowSeconds", "responseWindowSeconds")},
                 "optogenetics": {"laserEnd": o["laserEnd"], "laserToStimulusSeconds": c["laserToStimulusSeconds"], "laserDurationSeconds": c.get("laserDurationSeconds")}}
                for c in vector["combinations"]]
        timing = BankTiming(vector["bankTiming"]["scanCycleSeconds"], vector["bankTiming"]["rampDownSeconds"])
        verdict = laser_limit(rows, OptoDevice(o["device"]), timing)
        expected = vector["csharp"]
        assert verdict.ok == expected["accepted"], vector["name"]
        assert verdict.limit_seconds == pytest.approx(expected["limitSeconds"], abs=1e-9), vector["name"]
        assert verdict.laser_seconds == pytest.approx(expected["laserSeconds"], abs=1e-9), vector["name"]
        assert overhead_seconds(OptoDevice(o["device"]), LaserEndMode(o["laserEnd"]), timing) == pytest.approx(expected["overheadSeconds"], abs=1e-9)


def test_the_vectors_hold_each_device_and_laser_end():
    vectors = _vectors()
    assert {(v["taskParameters"]["optogenetics"]["device"], v["taskParameters"]["optogenetics"]["laserEnd"]) for v in vectors} == {
        (d, e) for d in ("zapitBonsai", "zapitMatlab") for e in ("duration", "stimulusOff", "outcome")}


def test_the_trigger_pulse_width_is_the_task_s_longest_trial_plus_a_second():
    # A task's 12 s window stages: 0.1 + 12 + 2.4 = 14.5 s trigger to trigger, less 0.25 s ramp-down and 0.2 s arm: 14.05 s; the line is
    # held that and the 0.25 s ramp-down, 14.3 s, so 15300 ms.
    stage = [_task(device="zapitMatlab", end="outcome", to_window=0, window=12)]
    assert laser_limit(stage, OptoDevice.ZAPIT_MATLAB, BankTiming(0, 0.25)).ok
    assert trigger_pulse_width_ms(stage, 0.25) == (15300, "")
    # A longer ramp-down never shortens the width: the line is held through it (14.5 - 0.2 s whatever the ramp-down).
    widths = [trigger_pulse_width_ms(stage, ramp)[0] for ramp in (0.0, 0.25, 0.5, 1.0, 2.0)]
    assert widths == sorted(widths) and set(widths) == {15300}
    # Never past the longest Zapit trial: 60 s and the second.
    assert trigger_pulse_width_ms([_task(iti=200)], 0.25) == (61000, "")
    assert trigger_pulse_width_ms([_task(iti=0.25)], 0.25)[1].startswith("trialStructure.itiMinSeconds")


def test_matlab_without_hardware_triggering_writes_the_task_s_width():
    # ZapitTrials raises the line (its masking light) at every trigger, hardware triggered or not, so the width is the task's for
    # MATLAB Zapit too, never the 61 s held before Go; OptoExperiment.Create derives it outside any hardwareTriggered branch.
    stage = [_task(device="zapitMatlab", end="outcome", to_window=0, window=12)]
    setup_ms = int((opto.LONGEST_TRIAL_SECONDS + opto.TRIGGER_PULSE_MARGIN_SECONDS) * 1000)
    assert trigger_pulse_width_ms(stage, 0.25) == (15300, "") and 15300 < setup_ms
    create = (ROOT / "src/OpenRigs.Opto/OptoExperiment.cs").read_text(encoding="utf-8").split("public static OptoExperiment Create<")[1]
    derive = create.index("pulseWidthMs = PulseWidthMs(")
    assert "if (hardwareTriggered)" not in create[create.rindex("if (timing != null)", 0, derive):derive]


def _cs(name: str, path: str) -> float:
    text = (ROOT / path).read_text(encoding="utf-8")
    found = re.search(rf"const double {name} = ([\d.]+);", text)
    assert found, name
    return float(found.group(1))


def test_the_constants_are_csharp_s():
    cs = "src/OpenRigs.Opto/OptoExperiment.cs"
    assert opto.LASER_CAP_MARGIN_SECONDS == _cs("LaserCapMarginSeconds", cs)
    assert opto.LEAD_STEP_SECONDS == _cs("LeadStepSeconds", cs)
    assert opto.MAX_LEAD_SECONDS == _cs("MaxLeadSeconds", cs)
    assert opto.UNLIMITED_WINDOW_TRIGGER_AFTER_SECONDS == _cs("UnlimitedWindowTriggerAfterSeconds", cs)
    assert opto.TRIGGER_PULSE_MARGIN_SECONDS == _cs("TriggerPulseMarginSeconds", cs)
    assert opto.MAX_PULSE_WIDTH_MS == 65535
    devices = (ROOT / "src/OpenRigs.Devices/BehaviorBoard/WiredOutputs.cs").read_text(encoding="utf-8")
    assert f"ZapitSetupPulseWidthMs = {int((opto.LONGEST_TRIAL_SECONDS + opto.TRIGGER_PULSE_MARGIN_SECONDS) * 1000)};" in devices
    assert opto.LONGEST_TRIAL_SECONDS == _cs("LongestTrialSeconds", "src/OpenRigs.Zapit/ZapitBank.cs")
    assert opto.EARLY_STOP_LEAD_SECONDS == _cs("EarlyStopLeadSeconds", "src/OpenRigs.Zapit/ZapitDaq.cs")
    assert opto.STOP_REPLY_MARGIN_SECONDS == _cs("StopReplyMarginSeconds", "src/OpenRigs.Opto.ZapitMatlab/ZapitMatlabOpto.cs")


DM_OLD = """taskParameters:
  optogenetics:
    zapitBonsai: false   # Zapit-Bonsai
    zapitMatlab: false
    zapitConditionsPath: ""
    laserPowerMw: 3.0
    laserOnProbability: 0.5
    laserToStimulusSeconds: 0.1
    trialsBeforeLaser: 20
    laserEnd: duration
    laserDurationSeconds: 2.5
  taskType: localization
"""

NAV_OLD = """taskParameters:
  optogenetics:
    enabled: false
    zapitConditionsPath: ""
    laserPowerMw: null
    laserOnProbability: 0.5
    laserToStimulusSeconds: 0.1
    trialsBeforeLaser: 20
  track: {}
"""


def test_migrate_task_file_moves_each_old_block_to_device():
    dm = migrate_task_file(DM_OLD, "task-a")
    assert "zapitBonsai:" not in dm and "zapitMatlab:" not in dm
    assert dm.splitlines()[2] == "    device: none" and "    laserEnd: duration\n    laserDurationSeconds: 2.5\n  taskType" in dm
    assert migrate_task_file(dm, "task-a") == dm, "a migrated file is left alone"
    assert "device: zapitBonsai" in migrate_task_file(DM_OLD.replace("zapitBonsai: false", "zapitBonsai: true"), "x")
    nav = migrate_task_file(NAV_OLD, "task-navigation")
    assert "enabled" not in nav and "    device: none\n" in nav and "    laserEnd: outcome\n  track: {}" in nav
    assert "device: zapitMatlab" in migrate_task_file(NAV_OLD.replace("enabled: false", "enabled: true"), "task-navigation@opto-lib")
    assert "device: none" in migrate_task_file(NAV_OLD.replace("enabled: false", "enabled: true"), "task-decisions"), "enabled: true elsewhere was ignored"
    assert migrate_task_file("taskParameters:\r\n  optogenetics:\r\n    enabled: true\r\n    laserCapSeconds: 3\r\n", "a-navigation").endswith(
        "    device: zapitMatlab\r\n    laserEnd: outcome\r\n")


def test_migrate_values_maps_the_dotted_old_keys():
    p = "taskParameters.optogenetics."
    assert migrate_values({p + "zapitBonsai": "true", p + "laserPowerMw": "3"}, "x-decisions") == {p + "laserPowerMw": "3", p + "device": '"zapitBonsai"'}
    assert migrate_values({p + "zapitMatlab": "true", p + "zapitBonsai": "false"}, "x") == {p + "device": '"zapitMatlab"'}
    assert migrate_values({p + "enabled": "true"}, "x-navigation@zapit-mono12") == {p + "device": '"zapitMatlab"'}
    assert migrate_values({p + "enabled": "true"}, "x-decisions") == {p + "device": '"none"'}
    assert migrate_values({p + "laserPowerMw": "3"}, "x") == {p + "laserPowerMw": "3"}


def test_migrate_experiments_jsonl_takes_a_go_line_s_project_from_its_launch(tmp_path):
    p = "taskParameters.optogenetics."
    lines = [
        {"version": 1, "kind": "launch", "run": "r1", "project": "x-navigation@b", "task_values": {p + "enabled": "true", p + "laserPowerMw": "3"}},
        {"version": 1, "kind": "go", "run": "r1", "task_values": {p + "enabled": "true"}},
        {"version": 1, "kind": "launch", "run": "r2", "project": "x-decisions", "task_values": {p + "zapitBonsai": "true"}},
        {"version": 1, "kind": "folder", "run": "r2"},
    ]
    path = tmp_path / "Experiments.jsonl"
    path.write_text("\n".join(json.dumps(line, separators=(",", ":")) for line in lines) + "\n", encoding="utf-8")
    assert migrate_experiments_jsonl(path, tmp_path / "_backups") == 3
    moved = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
    assert moved[0]["task_values"] == {p + "laserPowerMw": "3", p + "device": '"zapitMatlab"'}
    assert moved[1]["task_values"] == {p + "device": '"zapitMatlab"'}
    assert moved[2]["task_values"] == {p + "device": '"zapitBonsai"'}
    assert moved[3] == lines[3]
    assert len(list((tmp_path / "_backups").glob("Experiments_*_opto-device.jsonl"))) == 1
    assert migrate_experiments_jsonl(path, tmp_path / "_backups") == 0, "run twice, the second changes nothing"


def _combination(iti: float | None = 2.5, to_window=0.5, window: float | None = 2.0, lead=0.1, always_full=True, label=None, device="none", duration=2.5):
    return {**({"label": label} if label else {}),
            "trialStructure": {"itiMinSeconds": iti, "stimulusToResponseWindowSeconds": to_window, "responseWindowSeconds": window,
                               "responseWindowAlwaysFull": always_full},
            "optogenetics": {"device": device, "laserToStimulusSeconds": lead, "laserDurationSeconds": duration}}


def test_zapit_trial_seconds_is_the_shortest_trigger_to_trigger_less_the_ramp_down_and_arm_time():
    # ZapitDaq's buffer from the standard blocks, OptoLimits' rule (a task's _between_trials).
    from open_rigs.rigs.opto import zapit_trial_seconds
    # a two-spout task's own file: 0.1 + 2.5 + (2.5 - 0.1) = 5 s trigger to trigger, less 0.25 s ramp-down and 0.2 s arm time
    assert zapit_trial_seconds([_combination()], 0.25) == (pytest.approx(4.55), "")
    # Boundary: a 2.5 s laser and its 0.25 s ramp fill a 2.75 s buffer exactly (0.1 + 1.2 + 1.9 = 3.2 s trigger to trigger)
    assert zapit_trial_seconds([_combination(iti=2.0, to_window=0.2, window=1.0)], 0.25) == (pytest.approx(2.75), "")
    # No responseWindowSeconds: the trial ends at the window's opening (TrialEndSeconds)
    assert zapit_trial_seconds([_combination(window=None)], 0.0)[0] == pytest.approx(0.1 + 0.5 + 2.4 - 0.2)


@pytest.mark.parametrize("lead, iti, to_window, window, ramp_down, buffer", [
    (0.1, 2.5, 0.5, 2.0, 0.25, 4.55), (0.1, 2.0, 0.2, 1.0, 0.25, 2.75), (3.2, 3.4, 0.5, 2.0, 0.5, 5.2), (3.3, 3.4, 0.5, 2.0, 0.5, None)])
def test_zapit_trial_seconds_agrees_with_optolimits(lead, iti, to_window, window, ramp_down, buffer):
    # The C# rule this copies: OpenRigs.Trials.Tests OptoTests.OptoLimitsGiveTheBuffersPythonsZapitTrialSecondsGives
    # works out the same buffers for the same cases from OptoLimits (None: LeadProblem refuses the lead).
    from open_rigs.rigs.opto import zapit_trial_seconds
    seconds, why = zapit_trial_seconds([_combination(iti=iti, to_window=to_window, window=window, lead=lead)], ramp_down)
    if buffer is None:
        assert seconds == 0.0 and "arm time" in why
    else:
        assert (seconds, why) == (pytest.approx(buffer), "")


def test_zapit_trial_seconds_takes_the_shortest_of_every_combination_a_experiment_may_draw():
    from open_rigs.rigs.opto import zapit_trial_seconds
    # A stage row with a shorter interval sets the buffer for the experiment, whichever stage it starts on
    rows = [_combination(), _combination(iti=1.5)]
    assert zapit_trial_seconds(rows, 0.25)[0] == pytest.approx(0.1 + 2.5 + 1.4 - 0.45)
    assert zapit_trial_seconds(list(reversed(rows)), 0.25)[0] == pytest.approx(3.55)
    # A negative lead (the trigger after the stimulus onset): the shortest lead plus trial end, plus the shortest
    # interval less the lead, each over the combinations
    assert zapit_trial_seconds([_combination(lead=-0.3)], 0.25)[0] == pytest.approx(-0.3 + 2.5 + 2.8 - 0.45)
    mixed = [_combination(lead=0.1), _combination(lead=-0.3)]
    assert zapit_trial_seconds(mixed, 0.25)[0] == pytest.approx(min(2.6, 2.2) + min(2.4, 2.8) - 0.45)


def test_zapit_trial_seconds_says_why_a_experiment_cannot_run():
    from open_rigs.rigs.opto import zapit_trial_seconds
    # OptoLimits.LeadProblem: the lead plus the 0.2 s arm time within the combination's own interval
    seconds, why = zapit_trial_seconds([_combination(), _combination(iti=1.5, lead=1.4)], 0.25)
    assert seconds == 0.0 and why == ("trialStructure.itiMinSeconds: the shortest interval in the Task's Own Parameters is 1.5 s, but "
                                      "optogenetics.laserToStimulusSeconds (1.4 s) plus Zapit's 0.2 s arm time must fit within it: "
                                      "lengthen the interval or shorten the lead")
    why = zapit_trial_seconds([_combination(iti=1.5, lead=1.4, label="Stage Two")], 0.25)[1]
    assert why.startswith("trialStructure.itiMinSeconds: the shortest interval in Stage Stage Two is 1.5 s")
    assert zapit_trial_seconds([_combination(iti=1.5, lead=1.3)], 0.25)[1] == ""  # exactly fits
    no_buffer = zapit_trial_seconds([_combination(iti=0.3, to_window=0.1, window=0.0, lead=0.1)], 0.5)[1]
    assert "no Zapit trial buffer" in no_buffer and no_buffer.startswith("trialStructure.itiMinSeconds: ")
    assert no_buffer.endswith("lengthen it or shorten the conditions file's ramp-down")
    assert "trialStructure.itiMinSeconds: it is None" in zapit_trial_seconds([_combination(iti=None)], 0.25)[1]
    assert "laserToStimulusSeconds: it is True" in zapit_trial_seconds([_combination(lead=True)], 0.25)[1]
    assert "no trial combination" in zapit_trial_seconds([], 0.25)[1]


def test_zapit_does_not_allow_a_laser_with_no_finite_length():
    from open_rigs.rigs.opto import zapit_open_ended_laser
    on = {"device": "zapitBonsai", "laserToStimulusSeconds": 0.1}
    assert zapit_open_ended_laser([_combination(device="zapitBonsai")]) == ""
    for blank in ({}, {"laserDurationSeconds": None}, {"laserDurationSeconds": 0}):
        assert zapit_open_ended_laser([_combination(device="zapitBonsai"), {"label": "S2", "optogenetics": {**on, **blank}}]) == (
            "optogenetics.laserDurationSeconds: Zapit needs a laser duration, and none is set in Stage S2")
    assert zapit_open_ended_laser([{"optogenetics": on}]).endswith("in the Task's Own Parameters")
    assert zapit_open_ended_laser([{"optogenetics": {"device": "none"}}]) == ""  # no device asks nothing
    # Until the outcome: the cap comes from the response window.
    outcome = {**on, "laserEnd": "outcome"}
    assert zapit_open_ended_laser([{**_combination(), "optogenetics": outcome}]) == ""
    assert zapit_open_ended_laser([{**_combination(window=None), "optogenetics": outcome}]).startswith("trialStructure.responseWindowSeconds: Zapit needs a laser cap")


def test_zapit_trial_seconds_counts_the_response_window_whatever_always_full_says():
    from open_rigs.rigs.opto import zapit_trial_seconds
    # As OptoExperiment.TrialEndSeconds and laser_limit: the trial ends at the window's close, 0.1 + 2.5 + 2.4 - 0.45
    full = zapit_trial_seconds([_combination(always_full=True)], 0.25)
    assert full[0] == pytest.approx(4.55)
    assert zapit_trial_seconds([_combination(always_full=False)], 0.25) == full


def test_zapit_trial_seconds_is_at_most_the_longest_zapit_trial():
    from open_rigs.rigs.opto import zapit_trial_seconds
    assert zapit_trial_seconds([_combination(iti=200)], 0.25) == (opto.LONGEST_TRIAL_SECONDS, "")


@pytest.mark.parametrize("ramp", [float("nan"), float("inf"), -float("inf"), -2.0])
def test_zapit_trial_seconds_refuses_a_ramp_down_that_is_not_a_finite_number_of_zero_or_more(ramp):
    from open_rigs.rigs.opto import zapit_trial_seconds
    seconds, why = zapit_trial_seconds([_combination()], ramp)
    assert seconds == 0.0 and "ramp-down" in why


