import math
from typing import Annotated, Any, Literal, Optional, TypeVar

from pydantic import ConfigDict, Field, WithJsonSchema, model_validator

from swc.aeon.schema import BaseSchema

from coen_rigs.core.base import Double

# The most one reward may ask for, in ul (CoenRigs.Devices LoadRewardLine.DefaultMaxRewardUl, a RewardValve piece's MaxRewardUl).
MAX_REWARD_UL = 20

T = TypeVar("T")
# A task value: a list of at least one entry, one entry drawn per trial (coen_rigs.core.conditions.pick_lists). Per-entry
# bounds go on the entry type: Many[Annotated[float, Field(ge=0)]]; a Field on the list itself bounds the list, not its entries.
Many = Annotated[list[T], Field(min_length=1)]


def one(values: list, name: str) -> Any:
    """A list field's one entry, as in a combination (each list field one pick); ValueError naming the field when it has
    several, for a rule between fields that holds per combination."""
    if len(values) != 1:
        raise ValueError(f"{name} has {len(values)} entries: this rule takes one combination's values, one entry each")
    return values[0]


def single(*values: list) -> bool:
    """Whether every list holds one entry: a rule between fields runs then (a combination always), and each combination
    is checked on its own (coen_rigs.trials.conditioned_task ConditionedTask._conditions_run)."""
    return all(len(v) == 1 for v in values)


class TaskParameters(BaseSchema):
    rng_seed: Optional[float] = Field(
        default=None, description="Seed of the random number generator for these task parameters"
    )


class Task(BaseSchema):
    task_parameters: TaskParameters


# The lab's task blocks, one model each so every task names and checks them alike. A task's own
# model takes LickQuietWait, WheelQuietWait, Iti, ResponseWindow or AutoReward by inheritance (optogenetics is coen_rigs.opto's),
# which keeps its keys where they are in the task file, and Penalty and Reward as its penalty and reward fields. A setting sits on the training
# stage rows only if some stage of the task changes it; otherwise it is a task-level setting, under the same name.


class TaskBlock(BaseSchema):
    """A block of a task file whose numbers are all finite: YAML's .inf and .nan are refused, so no wait is endless and
    no rule's comparison passes a NaN. Every lab block is one, and so is a task's model built on one."""

    model_config = ConfigDict(allow_inf_nan=False)


class LickQuietWait(TaskBlock):
    """The lick quiet wait before a trial's start, counted from the interval's start (CoenRigs.Core QuietWait). A task puts
    it on its training stages if a stage changes it, else at task level; WheelQuietWait likewise."""

    lick_quiet_seconds: Many[Annotated[float, Field(ge=0, le=10)]] = Field(
        default=[0.0],
        description="Quiet wait: a trial's start needs this long with every spout released, in seconds, counted from the interval's start and restarted by every touch and release; a held contact (a paw or chin on a spout) holds the trial's start until released, so licks for the last reward cannot carry into the next trial; 0: off; at most 10 s. It lengthens the interval only when the mouse licks late in it (quietWaitSeconds)",
    )


class WheelQuietWait(TaskBlock):
    """The wheel quiet wait before a trial's start, counted from the interval's start (CoenRigs.Core QuietWait)."""

    wheel_quiet_seconds: Many[Annotated[float, Field(ge=0, le=10)]] = Field(
        default=[0.0],
        description="Quiet wait: a trial's start needs this long with the wheel still, in seconds, counted from the interval's start: the wheel's distance (forward and back added) over the last wheelQuietSeconds must stay within wheelQuietCm; 0: off (the only off); at most 10 s",
    )
    wheel_quiet_cm: Many[Annotated[float, Field(ge=0, le=20)]] = Field(
        default=[0.0], description="The most the wheel may move, forward and back added, within the last wheelQuietSeconds before the trial's start, in cm; 0: no movement at all; at most 20 cm"
    )


class Iti(TaskBlock):
    """The inter-trial interval, drawn uniformly for every trial between itiMinSeconds and itiMaxSeconds. Where it starts
    and ends is the task's, said in its own description. No lab default: each task file gives both."""

    iti_min_seconds: Many[Annotated[float, Field(ge=0)]] = Field(
        description="Lower bound of the inter-trial interval, drawn uniformly for every trial, in seconds; the quiet waits can only lengthen it (quietWaitSeconds)"
    )
    iti_max_seconds: Many[Annotated[float, Field(ge=0)]] = Field(description="Upper bound of the inter-trial interval, in seconds; at least itiMinSeconds")

    @model_validator(mode="after")
    def _iti_ordered(self):
        if single(self.iti_min_seconds, self.iti_max_seconds) and self.iti_max_seconds[0] < self.iti_min_seconds[0]:
            raise ValueError("iti_max_seconds must be >= iti_min_seconds")
        return self


class ResponseWindow(TaskBlock):
    """The response window: how long a trial waits for the mouse's response, from when a lick first counts (each task
    says when that is)."""

    response_window_seconds: Many[Annotated[float, Field(gt=0)] | None] = Field(
        default=[None],
        description="The response window, in seconds from when a lick first counts (the task says when); with no response by its end the trial is noResponse. Null or left out: no limit (a task may refuse it)",
    )


class ResponseWindowAlwaysFull(TaskBlock):
    """Whether a choice ends the response window (CoenRigs.Trials TrialTiming.ResponseWindowAlwaysFull), a block a task
    adds beside ResponseWindow; in a task that has it the window always runs in full by default (true): with it, the outcome still comes at the choice with everything it sets off (the reward, the
    spouts, the penalty sound and flash), but the trial runs to the window's end, rewarded or not; the next interval
    starts there, after a penalised trial's timeout, and the drink stays in it (spouts.rewardConsumptionSeconds). Its
    trial log has the trialEnd block (coen_rigs.trials.trials TRIAL_END_COLUMNS)."""

    response_window_always_full: bool = Field(
        default=True,
        description="The response window always runs in full (the default): a choice gives the outcome (reward, spouts, penalty sound and flash) at once, but the trial lasts to the end of the response window, rewarded or not; the next interval starts then, after a penalised trial's timeout, the drink inside it as without this. False: the choice ends the trial. True needs responseWindowSeconds",
    )

    @model_validator(mode="after")
    def _always_full_needs_a_limit(self):
        if self.response_window_always_full and None in getattr(self, "response_window_seconds", []):
            raise ValueError("response_window_always_full needs a response_window_seconds: a window with no limit never ends")
        return self


SPOUTS_REWARD_CONSUMPTION_SECONDS = 1.5  # CoenRigs.Trials Spouts.DefaultRewardConsumptionSeconds


class Spouts(TaskBlock):
    """The spouts block of a task whose spouts move (CoenRigs.Trials Spouts and SpoutCommands): both out at trial 1's
    interval start, in at the SpoutsIn cue, the rewarded spout alone at the outcome (else both out), both out at the
    SpoutsOut cue, rewardConsumptionSeconds into the next interval. Which spouts come in is the task's. A task holds it
    as its spouts field."""

    always_in: Many[bool] = Field(
        default=[False], description="Always in: every spout the task uses is in for the whole trial and interval; they move only at the SpoutsIn cue, never drawn out, and lead nothing (a negative stimulusToSpoutsInSeconds counts as 0)"
    )
    stimulus_to_spouts_in_seconds: Many[float] = Field(
        description="From stimulus onset to moving the spouts in (the SpoutsIn cue), in seconds, signed like laserToStimulusSeconds: negative, the spouts in that long before the stimulus (the trial starts that much earlier; with rewardConsumptionSeconds at most itiMinSeconds); positive, at most the stimulus to the response window's opening"
    )
    reward_consumption_seconds: Many[Annotated[float, Field(ge=0)]] = Field(
        default=[SPOUTS_REWARD_CONSUMPTION_SECONDS],
        description="From the next interval's start (the outcome plus any timeout) to drawing the spouts out (the SpoutsOut cue), in seconds: time to drink a reward, inside the interval, which it never delays; with any lead of the spouts before the stimulus, at most itiMinSeconds",
    )

    def check_fits(self, iti_min_seconds: float, stimulus_to_response_window_seconds: float) -> None:
        """Refuses spouts drawn out after the shortest interval's stimulus (rewardConsumptionSeconds above iti_min_seconds)
        or after they come back in for it (plus any lead before the stimulus, unless always in), or, with a positive
        stimulusToSpoutsInSeconds, a response window opening before the spouts are in (CoenRigs.Trials Spouts.Problems,
        the same rules). Each task's model calls it per combination, with that combination's values (one entry each)."""
        consumption = one(self.reward_consumption_seconds, "spouts.reward_consumption_seconds")
        to_in = one(self.stimulus_to_spouts_in_seconds, "spouts.stimulus_to_spouts_in_seconds")
        if consumption > iti_min_seconds + 1e-9:
            raise ValueError(
                f"spouts.reward_consumption_seconds ({consumption} s) is above iti_min_seconds ({iti_min_seconds} s): "
                "the spouts are drawn out reward_consumption_seconds into the interval, before the stimulus"
            )
        lead = 0.0 if one(self.always_in, "spouts.always_in") else max(-to_in, 0.0)
        if consumption + lead > iti_min_seconds + 1e-9:
            raise ValueError(
                f"spouts.reward_consumption_seconds ({consumption} s) plus the {lead} s the spouts come in before "
                f"the stimulus is above iti_min_seconds ({iti_min_seconds} s): the spouts would come in before they are drawn out"
            )
        if to_in > 0 and stimulus_to_response_window_seconds < to_in - 1e-9:
            raise ValueError(
                f"stimulus_to_response_window_seconds ({stimulus_to_response_window_seconds} s) is below spouts.stimulus_to_spouts_in_seconds "
                f"({to_in} s): the response window would open before the spouts arrive"
            )


class StimulusTiming(TaskBlock):
    """When the stimulus ends (CoenRigs.Trials StimulusTiming, TrialTiming.StimulusDurationSeconds and ResponseToStimulusOffSeconds):
    the earlier of its onset plus durationSeconds and the response (the outcome) plus responseToStimulusOffSeconds, logged as
    stimulusOffTime. A task's own stimulus model takes it by inheritance, keeping its keys in the stimulus block."""

    duration_seconds: Many[Annotated[float, Field(gt=0)] | None] = Field(
        default=[None], description="The longest the stimulus lasts from its onset, in seconds; off before the next trial's stimulus can come (the soonest outcome plus the shortest penalty timeout, 0 where a reward can come, plus itiMinSeconds). Null: no cap, the stimulus ends only responseToStimulusOffSeconds after the response (both null is refused)"
    )
    response_to_stimulus_off_seconds: Many[Annotated[float, Field(ge=0)] | None] = Field(
        default=[None],
        description="From the response (the outcome; on a miss, the response window's end) to the stimulus off, in seconds, unless the duration ends it first: 0, off at the response; null, the response does not end it (it runs durationSeconds); at most the shortest penalty timeout (0 where a reward can come) plus itiMinSeconds",
    )

    def check_fits(
        self, iti_min_seconds: float, stimulus_to_response_end_seconds: float = math.inf, *, stimulus_to_earliest_outcome_seconds: float, min_outcome_to_iti_seconds: float
    ) -> None:
        """Refuses a stimulus that never ends (both null), one still on at the next trial's, or one past the response
        window's close (CoenRigs.Trials StimulusTiming.Problems, the same rules). The next stimulus comes at the soonest
        stimulus_to_earliest_outcome_seconds (the stimulus to the soonest outcome, the response window's opening; 0 when
        unknown) + min_outcome_to_iti_seconds + iti_min_seconds after this one: min_outcome_to_iti_seconds is the shortest
        outcome to next interval over the outcomes a trial can have (a penalised one's timeout, 0 for one rewarded or
        neither, such as a probe). The next trial's lead moves its start, never its
        stimulus. Each task's model calls it per combination, with that combination's values (one entry each)."""
        after = one(self.response_to_stimulus_off_seconds, "stimulus.response_to_stimulus_off_seconds")
        duration = one(self.duration_seconds, "stimulus.duration_seconds")
        if duration is None and after is None:
            raise ValueError("stimulus.durationSeconds and stimulus.responseToStimulusOffSeconds are both null: the stimulus would never end")
        if after is not None and after > min_outcome_to_iti_seconds + iti_min_seconds + 1e-9:
            raise ValueError(
                f"stimulus.response_to_stimulus_off_seconds ({after} s) is longer than the shortest outcome to next interval "
                f"({min_outcome_to_iti_seconds} s: the shortest penalty timeout, 0 after a reward) plus iti_min_seconds ({iti_min_seconds} s): the stimulus could still be on at the next trial's"
            )
        if duration is None:
            return
        past = duration - stimulus_to_earliest_outcome_seconds
        if past > min_outcome_to_iti_seconds + iti_min_seconds + 1e-9:
            raise ValueError(
                f"stimulus.duration_seconds ({duration} s) runs {past:g} s past the soonest outcome, longer than the shortest outcome "
                f"to next interval ({min_outcome_to_iti_seconds} s: the shortest penalty timeout, 0 after a reward) plus iti_min_seconds ({iti_min_seconds} s): "
                "the stimulus could still be on at the next trial's"
            )
        if duration > stimulus_to_response_end_seconds + 1e-9:
            raise ValueError(
                f"stimulus.duration_seconds ({duration} s) is longer than the stimulus to the response window's close "
                f"({stimulus_to_response_end_seconds} s)"
            )


class AutoReward(TaskBlock):
    """Auto-reward: the chance a trial is rewarded without a correct response. How it is given is the task's."""

    auto_reward_probability: Many[Annotated[float, Field(ge=0, le=1)]] = Field(
        description="Probability that a trial is an auto-reward trial, rewarded without a correct response (how is the task's); 0: never, 1: every trial"
    )


# The lab's sound levels, in dBFS RMS: the RMS of a sound over its samples outside silent stretches (a silent stretch a
# run of exactly-zero samples at least 1 ms long), as the task gives it (before the speaker's equalisation), against full
# scale (CoenRigs.Audio SoundLevel, the same numbers and rule). Defaults only: each task file states its own; they become
# dB SPL once the speakers are calibrated for loudness. The background noise has no task setting: rig.yml's speakerArray.backgroundNoiseLevelDbfs.
STIMULUS_LEVEL_DBFS = -30.0
PENALTY_LEVEL_DBFS = -35.0
PENALTY_TIMEOUT_SECONDS = 4.0  # penalty.incorrect and penalty.noResponse's timeoutSeconds
PENALTY_FLASH_RATE_HZ = 10.0  # penalty.<kind>.flash.rateHz (CoenRigs.Trials PenaltyFlash.DefaultRateHz)
PROJECTOR_RENDER_HZ = 240.0  # ProjectorDisplay's render loop, the projector's refresh with VSync on (CoenRigs.Trials PenaltyFlash.RenderLoopHz)
PENALTY_FLASH_MAX_RATE_HZ = PROJECTOR_RENDER_HZ / 2  # PenaltyFlash.MaxRateHz
PEAK_LIMIT_DBFS = -1.0  # every buffer's peak stays under this after equalisation, checked as the buffer is built
QUIETEST_LEVEL_DBFS = -120.0
MUTE = "mute"  # a level that plays nothing (CoenRigs.Trials SoundLevels.Mute); not `off`, which YAML 1.1 reads as false

# A sound level: dBFS RMS, or "mute". oneOf, not pydantic's anyOf: Bonsai.Sgen makes an empty class of an anyOf item.
SoundLevelDbfs = Annotated[
    Annotated[float, Field(ge=QUIETEST_LEVEL_DBFS, le=PEAK_LIMIT_DBFS)] | Literal["mute"],
    WithJsonSchema({"oneOf": [{"type": "number", "minimum": QUIETEST_LEVEL_DBFS, "maximum": PEAK_LIMIT_DBFS}, {"const": MUTE, "type": "string"}]}),
]


def level_dbfs(default: float | str, sound: str) -> Any:
    """A sound's levelDbfs field, with its lab default."""
    return Field(
        default=[default],
        description=f"{sound}'s level in dBFS RMS: the RMS of the sound over its samples outside silent stretches (runs of exactly-zero samples "
        f"at least 1 ms long), as the task gives it, before the speaker's equalisation, against full scale (a full-scale sine is -3); "
        f"{MUTE}: no sound. The lab's default {default if default == MUTE else format(default, 'g')}. The workflow stops at Go if any peak at the highest level a trial can draw would reach "
        f"{PEAK_LIMIT_DBFS:g} dBFS after equalisation. Sounds overlapping on a speaker share its headroom: each buffer's peak is checked, not their mix",
    )


class RewardTone(TaskBlock):
    """A task's reward tone, played at each rewarded trial's levelDbfs (CoenRigs.Blocks PlayRewardTone): reward.tone."""

    level_dbfs: Many[SoundLevelDbfs] = level_dbfs(MUTE, "The reward tone")


class Reward(TaskBlock):
    """Reward delivery: the reward size, the large-reward trials and its tone. A rewarded trial's next interval starts
    at its outcome; moving spouts go out spouts.rewardConsumptionSeconds into it."""

    size_ul: Many[Annotated[Double, Field(gt=0, le=MAX_REWARD_UL)]] = Field(
        description=f"Reward size, in microlitres, planned into valve pulses from the valve's calibration; at most {MAX_REWARD_UL}, the most one reward may ask for"
    )
    large_multiplier: Many[Annotated[Double, Field(gt=1)]] = Field(default=[2.0], description="Reward size multiplier on large-reward trials, above 1")
    large_probability: Many[Annotated[Double, Field(ge=0, le=1)]] = Field(default=[0.0], description="Probability that a trial is a large-reward trial; 0: none (the only off)")
    tone: RewardTone = Field(default=RewardTone(), description="The reward tone, with every reward")


class PenaltySound(TaskBlock):
    """The lab's penalty sound (CoenRigs.Blocks PlayPenaltySound, the same in every task), on rig.yml's speakerArray.penaltySoundChannel alone,
    equalised for that speaker, at each penalised trial's levelDbfs."""

    level_dbfs: Many[SoundLevelDbfs] = level_dbfs(PENALTY_LEVEL_DBFS, "The penalty sound")


class PenaltyFlash(TaskBlock):
    """The penalty flash (CoenRigs.Blocks PlayPenaltyFlash, the same in every task with a projector): the whole projector
    field at brightness of full white, flashing at rateHz from the outcome for the penalty sound's length, which must fit in
    the kind's timeout (checked at Go against the sound file, CoenRigs.Trials PenaltyFlashRules, the same rules)."""

    brightness: Many[Annotated[float, Field(ge=0, le=1)]] = Field(
        default=[0.0],
        description="Brightness of the flash, 0 to 1 of the projector's full white after gamma correction (1: full white), over the whole "
        "field and everything drawn, a stimulus still on included; 0: no flash (as the sound's mute). Logged as penaltyFlashBrightness",
    )
    rate_hz: Many[Annotated[float, Field(gt=0, le=PENALTY_FLASH_MAX_RATE_HZ)]] = Field(
        default=[PENALTY_FLASH_RATE_HZ],
        description=f"Flash rate in Hz: the field is white for the first half of each 1/rateHz cycle and the normal display the other half, "
        f"from the outcome for the penalty sound's length (refused at Go when longer than timeoutSeconds); at most {PENALTY_FLASH_MAX_RATE_HZ:g}, "
        f"half the projector's {PROJECTOR_RENDER_HZ:g} Hz render loop",
    )


class PenaltyCost(TaskBlock):
    """What one kind of penalised outcome costs: its timeout (the trial log's penaltyTimeoutSeconds), the penalty sound and
    the penalty flash (penaltyFlashBrightness)."""

    timeout_seconds: Many[Annotated[float, Field(ge=0)]] = Field(default=[PENALTY_TIMEOUT_SECONDS], description="Timeout after the penalised outcome, in seconds; the next interval starts after it")
    sound: PenaltySound = Field(default=PenaltySound(), description="The penalty sound, with the timeout")
    flash: PenaltyFlash = Field(default=PenaltyFlash(), description="The penalty flash, with the sound; off (brightness 0) by default")


class Penalty(TaskBlock):
    """What a penalised trial costs, by its kind (CoenRigs.Trials Penalties.For): incorrect (a wrong choice, a go/no-go
    false alarm, a probe's tails) or noResponse (a miss), each its own full values, nothing inherited. noResponse null:
    misses are never penalised, and a task that penalises one refuses it at Go (check_misses). Which trials are penalised,
    and of which kind, is the task's."""

    incorrect: PenaltyCost = Field(default=PenaltyCost(), description="What a penalised wrong choice costs (a go/no-go false alarm, a probe's tails)")
    no_response: PenaltyCost | None = Field(
        default=PenaltyCost(), description="What a penalised miss costs; null: misses are never penalised (refused at Go by a task that penalises one)"
    )

    def check_misses(self, misses_penalised: bool) -> None:
        """Refuses noResponse null in a task that penalises a miss (CoenRigs.Trials Penalties.Problems, the same rule)."""
        if misses_penalised and self.no_response is None:
            raise ValueError("penalty.no_response is null, but this task penalises a miss: give penalty.no_response its timeout_seconds and sound")