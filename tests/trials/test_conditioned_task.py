"""The conditioned-task mixin and helpers (coen_rigs.trials.conditioned_task) on a small task built here."""

import json
import re
from enum import StrEnum
from pathlib import Path

import pytest
import yaml
from pydantic import Field, ValidationError

from coen_rigs.core.task import Iti, Reward, TaskBlock, TaskParameters
from coen_rigs.trials import check_task
from coen_rigs.trials import conditioned_task as ct
from coen_rigs.opto import Optogenetics, optogenetics_problems


class TrialCondition(ct.TrialCondition):
    """A condition of the test task."""


class Opto(Optogenetics):
    laser_on_probability: list[float] = [0.0]
    laser_to_stimulus_seconds: list[float] = [0.0]
    trials_before_laser: list[int] = [0]
    laser_duration_seconds: list[float | None] = [1.0]


class Params(TaskParameters, ct.ConditionedTask):
    EXPERIMENT_FIELDS = {**ct.COMMON_EXPERIMENT_FIELDS, "taskType": "fixed"}
    RULES = ({"if": ct.if_({"contrasts": {"items": {"const": 0}}}), "unused": ["azimuthsDeg"], "message": "no grating"},)
    TRIAL_TYPES = ({"trialType": "visual", "if": ct.if_({"contrasts": ct.ABOVE_0})}, {"trialType": "neutral"})
    REQUIRED_CONDITIONS = ({"if": ct.if_({"taskType": {"const": "go"}}), "some": ct.if_({"contrasts": {"contains": {"const": 1}}}), "message": "go needs contrast 1"},)

    curriculum: ct.Curriculum | None = None
    trial_conditions: list[TrialCondition] = Field(min_length=1, json_schema_extra={"x-whole": True})
    trial_structure: Iti = Iti(iti_min_seconds=[2.0], iti_max_seconds=[3.0])
    contrasts: list[float] = [1.0]
    azimuths_deg: list[float] = [-60.0, 60.0]
    auditory_stimulus: ct.AuditoryStimulus = ct.AuditoryStimulus()
    reward: Reward = Reward(size_ul=[2])
    optogenetics: Opto = Opto()
    task_type: str = "go"
    delay_seconds: float = 0.0

    @classmethod
    def between_trials(cls, tasks, context=None):
        if any(task["delaySeconds"] > 5 for task in tasks):
            raise ValueError("delay too long")


def task(**conditions):
    return {"trialConditions": [{"weight": 1, **conditions}]}


def test_list_fields_are_the_task_s_drawn_lists():
    assert Params.list_fields() == (
        "auditoryStimulus.initialAzimuthDeg", "auditoryStimulus.initialElevationDeg", "auditoryStimulus.initialLevelDbfs", "azimuthsDeg", "contrasts",
        "optogenetics.laserDurationSeconds", "optogenetics.laserOnProbability", "optogenetics.laserPowerMw", "optogenetics.laserToStimulusSeconds",
        "optogenetics.trialsBeforeLaser", "reward.largeMultiplier", "reward.largeProbability", "reward.sizeUl", "reward.tone.levelDbfs",
        "trialStructure.itiMaxSeconds", "trialStructure.itiMinSeconds")


def test_a_valid_task_derives_its_trial_types():
    params = Params.model_validate(task(set={"contrasts": [0.5, 1.0]}))
    assert params.derive_trial_type(params.trial_conditions[0]) == "visual"


def test_a_stored_trial_type_is_an_unknown_key():
    with pytest.raises(ValidationError, match="trialType"):
        Params.model_validate(task(trialType="visual"))


def test_a_condition_no_trial_type_matches_is_refused_naming_it():
    class Untyped(Params):
        TRIAL_TYPES = ({"trialType": "visual", "if": ct.if_({"contrasts": ct.ABOVE_0})}, {"trialType": "x", "mirrored": ["contrasts", "azimuthsDeg"]})

    with pytest.raises(ValidationError, match=r"trial_conditions\[0\]: no x-trial-types entry matches"):
        Untyped.model_validate(task(set={"contrasts": [0.0]}))


@pytest.mark.parametrize("condition, message", [
    ({"set": {"taskType": "x"}}, "an experiment field (x-experiment-fields: taskType fixed)"),
    ({"set": {"rngSeed": 1}}, "an experiment field (x-experiment-fields: rngSeed"),
    ({"set": {"nope": 1}}, "which is not a task field"),
    ({"set": {"optogenetics.laserOnProbability": 1}}, "with optogenetics off"),
    ({"pairs": [["contrasts"]]}, "each pairs group needs two paths or more"),
    ({"pairs": [["contrasts", "azimuthsDeg"]], "set": {"contrasts": [1.0, 0.5, 0.2]}}, "paired lists must be equally long"),
    ({"set": {"contrasts": [2.0, 1.0]}, "weight": 0}, "needs a condition with a weight above 0"),
    ({"set": {"contrasts": [0.0]}}, "go needs contrast 1 (x-required-conditions)"),
    ({"set": {"delaySeconds": 9}}, "delay too long"),
    ({"set": {"reward.sizeUl": 3}}, "reward.sizeUl is a list: give [3]"),
    ({"set": {"trialStructure.itiMinSeconds": [2.0, 4.0]}}, "iti_max_seconds must be >= iti_min_seconds"),
])
def test_a_condition_is_refused_naming_why(condition, message):
    with pytest.raises(ValidationError, match=re.escape(message)):
        Params.model_validate(task(**condition))


def test_combinations_pair_and_multiply_first_cell_fastest():
    base = Params.model_validate(task()).model_dump(by_alias=True, mode="json")
    combos = ct.condition_combinations(base, {"delaySeconds": [1, 2]}, [], Params.list_fields())
    assert [(c["delaySeconds"], c["azimuthsDeg"]) for c in combos] == [(1, [-60.0]), (1, [60.0]), (2, [-60.0]), (2, [60.0])]
    paired = ct.condition_combinations(base, {"contrasts": [0.5, 1.0]}, [["contrasts", "azimuthsDeg"]], Params.list_fields())
    assert [(c["contrasts"], c["azimuthsDeg"]) for c in paired] == [([0.5], [-60.0]), ([1.0], [60.0])]


def test_expected_rows_keep_only_paths_that_differ(tmp_path):
    values = task(set={"contrasts": [0.5, 1.0]})
    rows = ct.expected_combination_rows(Params, values)
    assert [row["values"] for row in rows] == [{"azimuthsDeg": a, "contrasts": c} for c in (0.5, 1.0) for a in (-60.0, 60.0)]
    assert rows[0]["trialConditionId"] == 0 and [row["trialCombinationId"] for row in rows] == [0, 1, 2, 3]
    assert {row["trialType"] for row in rows} == {"visual"}
    (tmp_path / "handover").mkdir()
    (tmp_path / "combinations").mkdir()
    (tmp_path / "handover" / "a.yml").write_text(yaml.safe_dump({"taskParameters": values}), encoding="utf-8")
    assert ct.combination_agreement_problems(Params, tmp_path) == ["a: no a.json"]
    (tmp_path / "combinations" / "a.json").write_text(json.dumps({"rows": rows}), encoding="utf-8")
    assert ct.combination_agreement_problems(Params, tmp_path) == []
    assert ct.handover_problems(Params, tmp_path) == []
    stored = {"trialConditions": [{"trialType": "visual", "weight": 1}]}
    (tmp_path / "handover" / "a.yml").write_text(yaml.safe_dump({"taskParameters": stored}), encoding="utf-8")
    assert "trialType" in ct.handover_problems(Params, tmp_path)[0]


def test_block_order_problems():
    assert ct.block_order_problems(Params) == ["contrasts comes before optogenetics: a task's own fields follow the lab's blocks"]

    class Disordered(TaskParameters):
        reward: Reward
        curriculum: ct.Curriculum | None = None

    assert ct.block_order_problems(Disordered) == [
        "the lab's blocks are in the order rngSeed, reward, curriculum, not rngSeed, curriculum, reward"]

    class Ordered(TaskParameters):
        curriculum: ct.Curriculum | None = None
        reward: Reward
        own_field: int = 0

    assert ct.block_order_problems(Ordered) == []


def test_schema_extra_and_task_schema_cs():
    extra = ct.schema_extra(Params.EXPERIMENT_FIELDS, Params.RULES, Params.TRIAL_TYPES)
    assert extra["x-experiment-fields"][:3] == ["rngSeed", "curriculum", "trialConditions"] and extra["x-max-combinations"] == 1024
    text = ct.task_schema_cs(["rngSeed"], ["a", "b"], Params.TRIAL_TYPES)
    assert 'ListFields = { "a", "b" }' in text
    assert 'TrialTypes = @"[{""trialType"":""visual"",""if"":{""properties"":{""contrasts"":{""contains"":{""exclusiveMinimum"":0}}},""required"":[""contrasts""]}},{""trialType"":""neutral""}]";' in text


def test_auditory_azimuths_are_numbers_in_range_or_all():
    assert ct.AuditoryStimulus(initial_azimuth_deg=["all", -60]).initial_azimuth_deg == ["all", -60]
    with pytest.raises(ValidationError, match="outside"):
        ct.AuditoryStimulus(initial_azimuth_deg=[200])
    with pytest.raises(ValidationError, match="at least 1 item"):
        ct.AuditoryStimulus(initial_level_dbfs=[])


def test_a_condition_sets_a_penalised_miss_s_sound_level_by_its_three_level_path():
    from coen_rigs.core.task import Penalty
    from coen_rigs.core import conditions

    class Penalised(Params):
        penalty: Penalty = Penalty()

    path = "penalty.noResponse.sound.levelDbfs"
    assert conditions.flatten(Penalised.model_validate(task()).model_dump(by_alias=True, mode="json"))[path] == [-35]
    rows = ct.expected_combination_rows(Penalised, task(set={path: ["mute", -40]}))
    assert [row["values"][path] for row in rows] == ["mute", "mute", -40, -40]  # azimuthsDeg picks fastest
    with pytest.raises(ValidationError, match="penalty.noResponse.sound.levelDbfs is a list: give \\[mute\\]"):
        Penalised.model_validate(task(set={path: "mute"}))
    with pytest.raises(ValidationError, match="levelDbfs"):
        Penalised.model_validate(task(set={path: ["off"]}))


def test_a_list_under_a_null_block_is_not_drawn():
    # go/no-go: penalty.noResponse null, its list fields not drawn (CoenRigs.Trials TrialConditions the same).
    from coen_rigs.core.task import Penalty

    class Penalised(Params):
        penalty: Penalty = Penalty()

    values = {**task(set={"contrasts": [0.5, 1.0]}), "penalty": {"noResponse": None}}
    rows = ct.expected_combination_rows(Penalised, values)
    assert len(rows) == 4 and not any(path.startswith("penalty.noResponse") for row in rows for path in row["values"])
    assert "penalty.noResponse.timeoutSeconds" in Penalised.list_fields()


def test_a_set_giving_a_block_is_refused_and_a_null_block_stays_null():
    # The audit's input: penalty.noResponse null in the task file and a set giving the block whole would leave its lists
    # uncombined (timeoutSeconds [2, 8]: every miss 2 s, 8 s never, the row recording [2, 8]).
    from coen_rigs.core.task import Penalty

    class Penalised(Params):
        penalty: Penalty = Penalty()

    block = {"timeoutSeconds": [2, 8], "sound": {"levelDbfs": [-30]}, "flash": {"brightness": [0], "rateHz": [10]}}
    message = "trial_conditions[0] (visual): penalty.noResponse is set to a block: set a block's fields one by one by path; a block that is null in the task file cannot be set"
    with pytest.raises(ValidationError, match=re.escape(message)):
        Penalised.model_validate({**task(set={"penalty.noResponse": block}), "penalty": {"noResponse": None}})
    with pytest.raises(ValueError, match="penalty.noResponse is set to a block"):
        ct.condition_combinations({"penalty": {"noResponse": None}}, {"penalty.noResponse": block}, [], [])
    # go/no-go: a field under the null block is no task field, so a condition cannot set it.
    with pytest.raises(ValidationError, match="sets or pairs penalty.noResponse.timeoutSeconds, which is not a task field"):
        Penalised.model_validate({**task(set={"penalty.noResponse.timeoutSeconds": [2, 8]}), "penalty": {"noResponse": None}})


def test_a_combination_whose_list_field_is_not_one_entry_is_named():
    # A trial reads [0] of a list field: no combination is a task whose list field holds none, several or no list.
    lists = ["a.x", "b.y", "c"]
    assert ct.uncombined({"a": {"x": [1]}, "b": None, "c": [2.0]}, lists) == []
    assert ct.uncombined({"a": {"x": [2, 8]}, "b": {"y": None}, "c": []}, lists) == [
        "a.x is [2,8], not one entry: a trial reads one entry of each list",
        "b.y is null, not one entry: a trial reads one entry of each list",
        "c is [], not one entry: a trial reads one entry of each list"]

    class Uncombined(Params):
        @classmethod
        def list_fields(cls):
            return (*super().list_fields(), "delaySeconds")  # a list field the cells never draw

    with pytest.raises(ValidationError, match=re.escape("delaySeconds is 0.0, not one entry: a trial reads one entry of each list")):
        Uncombined.model_validate(task())


class AgreedCost(TaskBlock):
    timeout_seconds: list[float] = [4.0]


class AgreedPenalty(TaskBlock):
    incorrect: AgreedCost = AgreedCost()
    no_response: AgreedCost | None = AgreedCost()


class Agreed(TaskParameters, ct.ConditionedTask):
    """The task of fixtures/trial-conditions (CoenRigs.Trials.Tests' BareParams, which has no defaults)."""

    TRIAL_TYPES = ({"trialType": "any"},)

    trial_conditions: list[TrialCondition] = Field(min_length=1, json_schema_extra={"x-whole": True})
    contrast: list[float] = [1.0]
    window_seconds: list[float | None] = [None]
    delay_seconds: float = 0.0
    penalty: AgreedPenalty = AgreedPenalty()


AGREED = Path(__file__).parents[2] / "fixtures" / "trial-conditions"


def test_the_build_agrees_with_the_c_sharp_build_on_shapes_the_golden_files_lack():
    # A field the file leaves out, a null block beside a set, a nullable entry: the C#'s Settings_Combinations
    # (TrialConditionsTests, which writes fixtures/trial-conditions/combinations) are the Python build's rows.
    assert Agreed.list_fields() == ("contrast", "penalty.incorrect.timeoutSeconds", "penalty.noResponse.timeoutSeconds", "windowSeconds")  # BareSchema's
    assert sorted(path.stem for path in (AGREED / "handover").glob("*.yml")) == ["field-left-out", "null-block-with-a-set", "nullable-entry"]
    assert ct.combination_agreement_problems(Agreed, AGREED) == []


def test_a_list_field_the_file_leaves_out_is_its_default_where_the_c_sharp_refuses_it():
    # Where the two part: the model fills contrast from its default, the generated C# has none and Go refuses the file by name.
    values = yaml.safe_load((AGREED / "list-field-left-out.yml").read_text(encoding="utf-8"))["taskParameters"]
    assert "contrast" not in values
    assert ct.expected_combination_rows(Agreed, values) == [{"trialCombinationId": 0, "trialConditionId": 0, "trialType": "any", "conditionWeight": 1, "values": {}}]


def test_the_validation_s_context_reaches_each_combination_and_between_trials():
    # check_task's Zapit ramp-down (RAMP_DOWN_CONTEXT): a combination is a task validated with it, as is the hook.
    from pydantic import ValidationInfo, model_validator

    seen = []

    class Timed(Params):
        @model_validator(mode="after")
        def _ramp(self, info: ValidationInfo):
            context = info.context or {}
            if context.get("condition"):
                seen.append(context.get("ramp"))
            return self

        @classmethod
        def between_trials(cls, tasks, context=None):
            seen.append(("between", context))

    Timed.model_validate(task(set={"contrasts": [0.5, 1.0]}), context={"ramp": 0.4})
    assert set(seen[:-1]) == {0.4} and seen[-1] == ("between", {"ramp": 0.4})
    Params.model_validate(task(), context={})  # a hook with no context argument, validated with none


def test_regenerate_refuses_a_task_still_in_src_extensions(tmp_path):
    (tmp_path / "Extensions").mkdir()
    (tmp_path / "Extensions" / "TrialLogic.cs").write_text("class Trial { }", encoding="utf-8")
    with pytest.raises(SystemExit, match="move it to"):
        ct.regenerate(object, object, tmp_path / "schema.json", tmp_path / "TaskLogic")


class RecordDevice(StrEnum):
    NONE = "none"
    ZAPIT_BONSAI = "zapitBonsai"
    ZAPIT_MATLAB = "zapitMatlab"


class RecordOpto(Opto):
    device: RecordDevice = RecordDevice.NONE  # pyright: ignore[reportIncompatibleVariableOverride]


class RecordParams(Params):
    optogenetics: RecordOpto = RecordOpto()  # pyright: ignore[reportIncompatibleVariableOverride]


def test_a_task_whose_device_enum_keeps_zapit_matlab_loads_its_records_and_never_launches_them():
    # MATLAB Zapit is retired: a record of its run loads as it ran (the task's own enum keeps the label); every launch check refuses it.
    record = {**task(), "optogenetics": {"device": "zapitMatlab", "zapitConditionsPath": "c.yml", "laserPowerMw": [3.0]}}
    assert RecordParams.model_validate(record).optogenetics.device == "zapitMatlab"
    assert check_task.problems(RecordParams, record) == ["MATLAB Zapit is retired: set the device to zapitBonsai or none"]
    assert optogenetics_problems(record, []) == ["MATLAB Zapit is retired: set the device to zapitBonsai or none"]
    with pytest.raises(ValidationError, match="MATLAB Zapit is retired: set the device to zapitBonsai or none"):
        Params.model_validate(record)  # the lab's enum has no record label
