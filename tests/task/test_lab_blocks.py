import pytest
from pydantic import ValidationError

import re
from pathlib import Path

from coen_rigs.core import task
from coen_rigs.core.task import (
    MAX_REWARD_UL,
    AutoReward,
    Iti,
    Penalty,
    LickQuietWait,
    ResponseWindow,
    Reward,
    RewardTone,
    Spouts,
    StimulusTiming,
    WheelQuietWait,
)



class Stage(LickQuietWait):
    label: str


class Structure(WheelQuietWait):
    label: str


def test_each_quiet_wait_keeps_its_keys_where_the_task_puts_it():
    # A task puts each part on its stages if a stage changes it, else at task level, under the same keys.
    stage = Stage.model_validate({"label": "a", "lickQuietSeconds": [1]})
    assert stage.model_dump(by_alias=True) == {"label": "a", "lickQuietSeconds": [1]}
    structure = Structure.model_validate({"label": "a", "wheelQuietSeconds": [0.5], "wheelQuietCm": [2]})
    assert structure.model_dump(by_alias=True) == {"label": "a", "wheelQuietSeconds": [0.5], "wheelQuietCm": [2]}


@pytest.mark.parametrize(("seconds", "cm"), [(1, 0), (0, 1)])
def test_wheel_quiet_seconds_0_is_the_only_off_and_cm_0_is_no_movement(seconds, cm):
    # P5: no pair rule; wheelQuietCm 0 with a wait asks for a still wheel.
    Structure(label="a", wheel_quiet_seconds=[seconds], wheel_quiet_cm=[cm])


# A wait of inf never reaches a trial's start and the run waits silently; a NaN lead passed check_lead_fits (every comparison false).
@pytest.mark.parametrize(("block", "key"), [(Stage, "lickQuietSeconds"), (Structure, "wheelQuietSeconds")])
def test_quiet_wait_refuses_an_endless_wait(block, key):
    with pytest.raises(ValidationError, match="finite number"):
        block.model_validate({"label": "a", key: [float("inf")], "wheelQuietCm": [1]})


def test_a_task_s_own_field_on_a_lab_block_is_finite_too():
    class TimedStage(LickQuietWait):
        response_window_seconds: float

    with pytest.raises(ValidationError, match="finite number"):
        TimedStage.model_validate({"responseWindowSeconds": float("inf")})
    with pytest.raises(ValidationError, match="finite number"):
        Stage.model_validate({"label": "a", "lickQuietSeconds": [1, float("nan")]})  # every entry


class Row(Iti, ResponseWindow, AutoReward):
    label: str
    reward: Reward


ROW = {"label": "a", "itiMinSeconds": [2], "itiMaxSeconds": [3], "autoRewardProbability": [0.5], "reward": {"sizeUl": [3]}}


def test_trial_blocks_keep_their_keys_where_the_task_puts_them():
    assert Row.model_validate(ROW).model_dump(by_alias=True) == {**ROW, "responseWindowSeconds": [None], "reward": {"sizeUl": [3], "largeMultiplier": [2.0], "largeProbability": [0.0], "tone": {"levelDbfs": ["mute"]}}}


def test_trial_blocks_have_no_lab_default_but_the_window():
    with pytest.raises(ValidationError) as error:
        Row.model_validate({"label": "a"})
    assert {e["loc"][0] for e in error.value.errors()} == {"itiMinSeconds", "itiMaxSeconds", "autoRewardProbability", "reward"}


@pytest.mark.parametrize(
    ("change", "message"),
    [
        ({"itiMaxSeconds": [1]}, "iti_max_seconds must be >= iti_min_seconds"),
        ({"responseWindowSeconds": [0]}, "greater than 0"),
        ({"autoRewardProbability": [0.5, 1.5]}, "less than or equal to 1"),
        ({"reward": {"sizeUl": [MAX_REWARD_UL + 1]}}, f"less than or equal to {MAX_REWARD_UL}"),
        ({"itiMinSeconds": [float("nan")]}, "finite number"),
        ({"itiMinSeconds": []}, "at least 1 item"),
        ({"itiMinSeconds": 2}, "valid list"),
    ],
)
def test_trial_blocks_refuse(change, message):
    with pytest.raises(ValidationError, match=message):
        Row.model_validate({**ROW, **change})


def test_penalty_refuses_an_endless_timeout():
    with pytest.raises(ValidationError, match="finite number"):
        Penalty.model_validate({"incorrect": {"timeoutSeconds": [float("inf")]}})


def test_penalty_kinds_default_to_4_s_and_minus_35_dbfs_and_mute_is_off():
    penalty = Penalty.model_validate({})
    assert penalty.model_dump(by_alias=True) == {
        "incorrect": {"timeoutSeconds": [4.0], "sound": {"levelDbfs": [-35.0]}, "flash": {"brightness": [0.0], "rateHz": [10.0]}},
        "noResponse": {"timeoutSeconds": [4.0], "sound": {"levelDbfs": [-35.0]}, "flash": {"brightness": [0.0], "rateHz": [10.0]}},
    }
    assert set(Penalty.model_json_schema(by_alias=True)["$defs"]["PenaltySound"]["properties"]) == {"levelDbfs"}
    assert Penalty.model_validate({"incorrect": {"sound": {"levelDbfs": ["mute", -40]}}}).incorrect.sound.level_dbfs == ["mute", -40]
    for refused in ("off", False, -0.5):
        with pytest.raises(ValidationError):
            Penalty.model_validate({"incorrect": {"sound": {"levelDbfs": [refused]}}})
    assert set(Penalty.model_fields) == {"incorrect", "no_response"}  # no old keys kept


def test_each_penalty_kind_has_its_own_full_values_and_no_response_may_be_null():
    miss = Penalty.model_validate({"incorrect": {"timeoutSeconds": [2]}, "noResponse": {"timeoutSeconds": [0], "sound": {"levelDbfs": ["mute"]}}}).no_response
    assert (miss.timeout_seconds, miss.sound.level_dbfs) == ([0], ["mute"])
    partial = Penalty.model_validate({"noResponse": {"timeoutSeconds": [1]}}).no_response
    assert (partial.timeout_seconds, partial.sound.level_dbfs) == ([1], [-35]), "a left-out field is the lab's default, never the other kind's"
    for refused in ({"timeoutSeconds": [-1]}, {"sound": {"levelDbfs": ["off"]}}, {"sound": {"levelDbfs": [0]}}):
        with pytest.raises(ValidationError):
            Penalty.model_validate({"noResponse": refused})
    never = Penalty.model_validate({"noResponse": None})
    assert never.no_response is None
    never.check_misses(False)
    with pytest.raises(ValueError, match="penalty.no_response is null, but this task penalises a miss"):
        never.check_misses(True)
    Penalty().check_misses(True)


def test_a_penalty_flash_is_off_by_default_and_held_to_its_rules():
    # brightness 0 to 1 of full white (0: no flash, the default), rateHz above 0 and at most 120 Hz (half the 240 Hz render loop)
    flash = Penalty.model_validate({"noResponse": {"flash": {"brightness": [1], "rateHz": [120]}}}).no_response.flash
    assert (flash.brightness, flash.rate_hz) == ([1], [120])
    assert Penalty().incorrect.flash.brightness == [0]
    for refused in ({"brightness": [1.5]}, {"brightness": [-0.1]}, {"brightness": [float("nan")]}, {"rateHz": [0]}, {"rateHz": [121]}, {"rateHz": [float("inf")]}):
        with pytest.raises(ValidationError):
            Penalty.model_validate({"incorrect": {"flash": refused}})
    assert task.PENALTY_FLASH_MAX_RATE_HZ == 120 and task.PENALTY_FLASH_RATE_HZ == 10  # CoenRigs.Trials PenaltyFlash.MaxRateHz, DefaultRateHz


def test_the_projector_renders_at_the_rate_the_flash_limit_assumes():
    # PROJECTOR_RENDER_HZ (and CoenRigs.Trials PenaltyFlash.RenderLoopHz) is the projector's refresh, which VSync paces the
    # render at (TargetRenderFrequency 0: a timer at the refresh lags it and repeats frames), and the window's update rate
    vision = Path(__file__).parents[2] / "src" / "CoenRigs.Vision"
    penalties = (vision.parent / "CoenRigs.Trials" / "Penalties.cs").read_text(encoding="utf-8")
    assert f"public const double RenderLoopHz = {task.PROJECTOR_RENDER_HZ:g};" in penalties
    for name in ("ProjectorDisplay", "ProjectorWindow"):
        xml = (vision / f"{name}.bonsai").read_text(encoding="utf-8")
        for setting, hz in (("VSync", "On"), ("TargetRenderFrequency", "0"), ("TargetUpdateFrequency", f"{task.PROJECTOR_RENDER_HZ:g}")):
            assert re.findall(rf"<gl:{setting}>([^<]*)</gl:{setting}>", xml) == [hz], (name, setting)


def test_reward_holds_its_tone_and_no_consumption():
    reward = Reward.model_validate({"sizeUl": [3]})
    assert reward.model_dump(by_alias=True) == {
        "sizeUl": [3.0], "largeMultiplier": [2.0], "largeProbability": [0.0], "tone": {"levelDbfs": ["mute"]}}
    assert Reward.model_validate({"sizeUl": [3], "tone": {"levelDbfs": [-20]}}).tone.level_dbfs == [-20]
    assert "consumption_seconds" not in Reward.model_fields  # spouts.rewardConsumptionSeconds
    for refused in ({"tone": {"levelDbfs": ["off"]}}, {"largeMultiplier": [1]}):
        with pytest.raises(ValidationError):
            Reward.model_validate({"sizeUl": [3], **refused})

def test_sound_levels_have_the_lab_defaults_in_dbfs_rms():
    # The lab's defaults: stimuli -30, penalty -35, reward tone mute; the background is rig.yml's, no task setting (P15).
    assert (task.STIMULUS_LEVEL_DBFS, Penalty().incorrect.sound.level_dbfs, RewardTone().level_dbfs) == (-30, [-35], ["mute"])
    assert not hasattr(task, "BackgroundNoise") and not hasattr(task, "StimulusSound")


def test_a_level_s_schema_is_a_number_or_mute():
    level = RewardTone.model_json_schema(by_alias=True)["properties"]["levelDbfs"]
    assert level["type"] == "array" and level["minItems"] == 1
    assert level["items"]["oneOf"] == [{"type": "number", "minimum": -120.0, "maximum": -1.0}, {"const": "mute", "type": "string"}]
    assert "silent stretches" in level["description"] and "mute: no sound" in level["description"]


def test_the_levels_are_coen_rigs_audio_s():
    # CoenRigs.Audio SoundLevel plays every sound; one set of numbers.
    source = (Path(__file__).parents[2] / "src" / "CoenRigs.Audio" / "SoundLevel.cs").read_text(encoding="utf-8")
    consts = {name: float(value) for name, value in re.findall(r"public const double (\w+Dbfs) = (-?[\d.]+);", source)}
    assert consts == {
        "StimulusDbfs": task.STIMULUS_LEVEL_DBFS,
        "PenaltyDbfs": task.PENALTY_LEVEL_DBFS,
        "PeakLimitDbfs": task.PEAK_LIMIT_DBFS,
    }


def test_ramp_down_from_reads_the_validation_context():
    from coen_rigs.components.zapit import RAMP_DOWN_CONTEXT, ramp_down_from

    assert ramp_down_from(None) == 0 and ramp_down_from({RAMP_DOWN_CONTEXT: 0.4}) == 0.4


def test_a_level_s_help_says_overlapping_sounds_share_a_speaker_s_headroom():
    # Each buffer's peak is checked as it is built; two sounds playing at once on one speaker add up.
    help_text = RewardTone.model_json_schema(by_alias=True)["properties"]["levelDbfs"]["description"]
    assert "Sounds overlapping on a speaker share its headroom: each buffer's peak is checked, not their mix" in help_text


def test_spouts_keys_default_and_rules():
    spouts = Spouts.model_validate({"stimulusToSpoutsInSeconds": [0.5]})
    assert spouts.model_dump(by_alias=True) == {"alwaysIn": [False], "stimulusToSpoutsInSeconds": [0.5], "rewardConsumptionSeconds": [1.5]}
    spouts.check_fits(1.5, 0.5)
    with pytest.raises(ValueError, match=r"reward_consumption_seconds \(1.5 s\) is above iti_min_seconds \(1.4 s\)"):
        spouts.check_fits(1.4, 0.5)
    with pytest.raises(ValueError, match="response window would open before the spouts arrive"):
        spouts.check_fits(3, 0.4)
    for refused in ({"stimulusToSpoutsInSeconds": [float("inf")]}, {"stimulusToSpoutsInSeconds": [0.5], "rewardConsumptionSeconds": [-1]}):
        with pytest.raises(ValidationError):
            Spouts.model_validate(refused)
    with pytest.raises(ValueError, match="spouts.stimulus_to_spouts_in_seconds has 2 entries: this rule takes one combination's values"):
        Spouts.model_validate({"stimulusToSpoutsInSeconds": [0.5, 1.0]}).check_fits(3, 1)
    early = Spouts.model_validate({"stimulusToSpoutsInSeconds": [-1.0]})
    early.check_fits(2.5, 0)  # signed: no response window rule before the stimulus; 1.5 + 1 fits 2.5
    with pytest.raises(ValueError, match=r"reward_consumption_seconds \(1.5 s\) plus the 1.0 s the spouts come in before the stimulus is above iti_min_seconds \(2.4 s\)"):
        early.check_fits(2.4, 0)
    Spouts.model_validate({"stimulusToSpoutsInSeconds": [-1.0], "alwaysIn": [True]}).check_fits(2.4, 0)  # always in: no lead
    assert task.SPOUTS_REWARD_CONSUMPTION_SECONDS == 1.5  # CoenRigs.Trials Spouts.DefaultRewardConsumptionSeconds

def test_stimulus_timing_keys_default_and_rules():
    timing = StimulusTiming.model_validate({"durationSeconds": [1.5]})
    assert timing.model_dump(by_alias=True) == {"durationSeconds": [1.5], "responseToStimulusOffSeconds": [None]}
    assert StimulusTiming.model_validate({"durationSeconds": [1.5], "responseToStimulusOffSeconds": [0]}).response_to_stimulus_off_seconds == [0]
    soonest = {"stimulus_to_earliest_outcome_seconds": 0.0, "min_outcome_to_iti_seconds": 0.0}
    timing.check_fits(1.5, 1.5, **soonest)
    with pytest.raises(ValueError, match=r"duration_seconds \(1.5 s\) runs 1.5 s past the soonest outcome, longer than .* plus iti_min_seconds \(1.4 s\)"):
        timing.check_fits(1.4, **soonest)
    # The window opening 0.5 s after the stimulus, itiMinSeconds 1, probes possible: the next stimulus at the soonest 1.5 s after.
    timing.check_fits(1.0, stimulus_to_earliest_outcome_seconds=0.5, min_outcome_to_iti_seconds=0.0)
    with pytest.raises(ValueError, match="past the soonest outcome"):
        StimulusTiming.model_validate({"durationSeconds": [1.6]}).check_fits(1.0, stimulus_to_earliest_outcome_seconds=0.5, min_outcome_to_iti_seconds=0.0)
    with pytest.raises(ValueError, match="response window's close"):
        timing.check_fits(3, 1, **soonest)
    with pytest.raises(TypeError):
        timing.check_fits(3, 1, 0.0)  # the soonest outcome and the outcome to the interval are named, never positional
    late = StimulusTiming.model_validate({"durationSeconds": [1], "responseToStimulusOffSeconds": [2.5]})
    late.check_fits(2, stimulus_to_earliest_outcome_seconds=0.0, min_outcome_to_iti_seconds=0.5)
    with pytest.raises(ValueError, match=r"response_to_stimulus_off_seconds \(2.5 s\) is longer than the shortest outcome to next interval \(0.0 s"):
        late.check_fits(2, **soonest)
    StimulusTiming.model_validate({"responseToStimulusOffSeconds": [0.5]}).check_fits(1, **soonest)  # no duration: no cap, its checks skipped
    with pytest.raises(ValueError, match="both null: the stimulus would never end"):
        StimulusTiming.model_validate({}).check_fits(1, **soonest)
    for bad in ({"durationSeconds": [0]}, {"durationSeconds": [float("inf")]}, {"durationSeconds": [1], "responseToStimulusOffSeconds": [-1]}):
        with pytest.raises(ValidationError):
            StimulusTiming.model_validate(bad)



def test_max_reward_ul_is_the_csharp_default():
    source = (Path(__file__).parents[2] / "src" / "CoenRigs.Devices" / "RewardLine.cs").read_text(encoding="utf-8")
    match = re.search(r"public const double DefaultMaxRewardUl = ([0-9.]+);", source)
    assert match, "RewardLine.cs has no DefaultMaxRewardUl"
    assert float(match.group(1)) == MAX_REWARD_UL


class AlwaysFullRow(Iti, ResponseWindow, task.ResponseWindowAlwaysFull):
    label: str


def test_an_always_full_window_is_on_by_default_in_a_task_with_the_block_and_needs_a_limit():
    row = {"label": "a", "itiMinSeconds": [2], "itiMaxSeconds": [3]}
    assert AlwaysFullRow.model_validate({**row, "responseWindowSeconds": [1.5]}).response_window_always_full is True
    assert AlwaysFullRow.model_validate({**row, "responseWindowAlwaysFull": False}).response_window_always_full is False
    with pytest.raises(ValidationError, match="response_window_always_full needs a response_window_seconds"):
        AlwaysFullRow.model_validate(row)
    with pytest.raises(ValidationError, match="response_window_always_full needs a response_window_seconds"):
        AlwaysFullRow.model_validate({**row, "responseWindowAlwaysFull": True})
    with pytest.raises(ValidationError, match="response_window_always_full needs a response_window_seconds"):
        AlwaysFullRow.model_validate({**row, "responseWindowSeconds": [1.5, None]})


@pytest.mark.parametrize("ramp_ms", [".nan", ".inf", "-2000"])
def test_max_ramp_down_seconds_refuses_a_ramp_down_that_is_not_finite_or_is_negative(tmp_path, ramp_ms):
    from coen_rigs.components.zapit import max_ramp_down_seconds
    path = tmp_path / "conditions.yml"
    path.write_text(f"stimLocations1:\n  offRampDownDuration_ms: {ramp_ms}\n", encoding="utf-8")
    with pytest.raises(ValueError, match="stimLocations1.*offRampDownDuration_ms"):
        max_ramp_down_seconds(path)
    path.write_text("stimLocations1:\n  offRampDownDuration_ms: 250\n", encoding="utf-8")
    assert max_ramp_down_seconds(path) == pytest.approx(0.25)
