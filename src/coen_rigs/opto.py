"""A conditioned task's trial optogenetics: the task file's block and its Go rules.

The task file's optogenetics.device chooses the opto system (none or zapitBonsai) and laserEnd when each laser
ends (duration, stimulusOff or outcome). The rules here are CoenRigs.Opto OptoExperiment's, one rule for every device:
the C# runs them at Go, this module before it (the task's model) and in the launching app (laser_limit,
trigger_pulse_width_ms, zapit_trial_seconds). The laser-limit vectors (VECTORS_PATH) hold both to the same verdicts.
"""

import math
from collections.abc import Mapping, Sequence
from dataclasses import dataclass
from enum import StrEnum
from pathlib import PurePosixPath
from typing import Annotated, Any, ClassVar

from pydantic import ConfigDict, Field, field_validator, model_validator

from coen_rigs.components.zapit import ZAPIT_ARM_SECONDS, ZAPIT_FREE_MARGIN_SECONDS
from coen_rigs.core.task import Many, TaskBlock

# The laser-limit vectors, relative to the repository root: the source; the launching app's tests hold a byte-identical copy.
VECTORS_PATH = PurePosixPath("src/CoenRigs.Opto.Tests/Data/zapit-laser-limit-vectors.json")

LASER_CAP_MARGIN_SECONDS = 0.25  # OptoExperiment.LaserCapMarginSeconds: the outcome cap past the longest trigger to window close
LEAD_STEP_SECONDS = 0.05  # OptoExperiment.LeadStepSeconds: laserToStimulusSeconds is whole steps
MAX_LEAD_SECONDS = 0.2  # OptoExperiment.MaxLeadSeconds: the furthest the trigger may come before stimulus onset
UNLIMITED_WINDOW_TRIGGER_AFTER_SECONDS = 2.0  # OptoExperiment.UnlimitedWindowTriggerAfterSeconds
TRIGGER_PULSE_MARGIN_SECONDS = 1.0  # OptoExperiment.TriggerPulseMarginSeconds: the ZapitTrigger pulse past the task's longest trial and ramp-down
MAX_PULSE_WIDTH_MS = 65535  # CoenRigs.Devices PulseLines.MaxPulseWidthMs: a Behavior board PulseDO register, U16 ms
LONGEST_TRIAL_SECONDS = 60.0  # CoenRigs.Zapit ZapitBank.LongestTrialSeconds: a memory bound, not a rig setting
EARLY_STOP_LEAD_SECONDS = 0.1  # CoenRigs.Zapit ZapitDaq.EarlyStopLeadSeconds

# The device a record of a MATLAB Zapit run holds (retired 2026): a record label, never a device (CoenRigs.Trials OptoTaskFile).
ZAPIT_MATLAB_RECORD = "zapitMatlab"
ZAPIT_MATLAB_RETIRED = "MATLAB Zapit is retired: set the device to zapitBonsai or none"


class OptoDevice(StrEnum):
    """The opto system that runs an experiment's trials, or none."""

    NONE = "none"
    ZAPIT_BONSAI = "zapitBonsai"


def opto_device(value: Any) -> OptoDevice:
    """A task's optogenetics.device as an OptoDevice; ValueError ZAPIT_MATLAB_RETIRED for MATLAB Zapit's record label, never none."""
    if value == ZAPIT_MATLAB_RECORD:
        raise ValueError(ZAPIT_MATLAB_RETIRED)
    return OptoDevice(value)


class LaserEndMode(StrEnum):
    """When each trial's laser ends."""

    DURATION = "duration"
    STIMULUS_OFF = "stimulusOff"
    OUTCOME = "outcome"


# The block's experiment fields (x-experiment-fields), which a trial condition may not set.
OPTO_EXPERIMENT_FIELDS = {
    "optogenetics.device": "the opto system opens at launch and is checked at Go",
    "optogenetics.zapitConditionsPath": "the conditions file the bank is built from or Zapit loads, counted at Go",
    "optogenetics.laserEnd": "one laser timing (LaserTiming) for the experiment, set at Go",
}


@dataclass(frozen=True)
class BankTiming:
    """What a laser leaves after its end (CoenRigs.Opto BankTiming): the bank's longest scan cycle and the longest ramp-down
    (the bank's, or the conditions file's), in seconds."""

    scan_cycle_seconds: float
    ramp_down_seconds: float

    @classmethod
    def none(cls) -> "BankTiming":
        """Before Go, when neither is known: the rules then count only the arm time."""
        return cls(0.0, 0.0)


@dataclass(frozen=True)
class LaserLimit:
    """The laser limit's verdict (OptoExperiment.Limit): the longest weighted laser, the limit across combinations, whether
    every laser fits, and why not ("" when it does)."""

    laser_seconds: float
    limit_seconds: float
    ok: bool
    problem: str


class Optogenetics(TaskBlock):
    """A conditioned task's optogenetics block. device chooses the opto system: zapitBonsai (ZapitDaq on the rig's NI card,
    its bank built by Zapit's setup before Go) or none. zapitMatlab, MATLAB Zapit's record label, is refused in so many words
    (ZAPIT_MATLAB_RETIRED), never read as none, unless the task's own device enum keeps it: then a record loads as it ran
    and only the launch checks refuse it.
    Every trial of an experiment with a device is sent a condition, laser-off trials at 0 mW, so galvo noise and masking
    light are the same on every trial. A task restricts laserEnd with LASER_ENDS."""

    LASER_ENDS: ClassVar[tuple[LaserEndMode, ...]] = tuple(LaserEndMode)

    # The launcher checks the task file against the schema, not this model: a device needs a conditions file and a power. One
    # if/then, as Bonsai.Sgen turns an allOf or else into a class it cannot compile; additionalProperties spelt out, as the
    # launcher closes every object that lists properties. laserDurationSeconds against laserEnd is the model's (_block_rules).
    model_config = ConfigDict(
        extra="forbid",
        json_schema_extra={
            "if": {"properties": {"device": {"enum": [OptoDevice.ZAPIT_BONSAI.value]}}, "required": ["device"],
                   "additionalProperties": True},
            "then": {"properties": {"zapitConditionsPath": {"minLength": 1}, "laserPowerMw": {"type": "array", "items": {"type": "number"}}}, "required": ["laserPowerMw"],
                     "additionalProperties": True},
        },
    )

    device: OptoDevice = Field(
        default=OptoDevice.NONE,
        description="The opto system: none; zapitBonsai, ZapitDaq on this rig's NI card (rig.yml's Zapit-Bonsai fields), opened at launch only when the task file then says zapitBonsai",
    )
    zapit_conditions_path: str = Field(
        default="",
        description="Path to the Zapit conditions file. Its top-level stimLocations01, stimLocations02, ... entries are the conditions, numbered 1 to N with no gaps. Required with a device; the launching app keeps a copy beside the task file at Go",
    )
    laser_power_mw: Many[Annotated[float, Field(gt=0)] | None] = Field(
        default=[None],
        description="Laser power on laser-on trials, in mW, the same for every Zapit condition, logged as laserPowerMw (0 on laser-off trials). Required with a device",
    )
    laser_on_probability: Many[Annotated[float, Field(ge=0, le=1)]] = Field(
        description="Probability that a trial after trialsBeforeLaser is a laser-on trial, shared equally by every condition in the conditions file; all other trials are sent a condition with the laser off",
    )
    laser_to_stimulus_seconds: Many[float] = Field(
        description="Signed, in seconds: the trigger (the ZapitTrigger line) comes this long before stimulus onset; 0 with it; negative after it. Whole 0.05 s steps, at most 0.2. The stimulus comes the lead after the trial's start in every experiment, device or not, so timing never reveals the laser",
    )
    trials_before_laser: Many[Annotated[int, Field(ge=0)]] = Field(
        description="Trials at the experiment's start with no laser-on trial among them (each still sent a condition, at 0 mW); laserOnProbability applies from the next trial"
    )
    laser_end: LaserEndMode = Field(
        default=LaserEndMode.DURATION,
        description="When the laser and the masking light end: duration, laserDurationSeconds after the trigger; stimulusOff, at the trial's stimulus off, at most laserDurationSeconds after the trigger; outcome, at the trial's outcome, at most the longest trigger to response window's close plus 0.25 s, derived at Go. One for the experiment (an experiment field)",
    )
    laser_duration_seconds: Many[Annotated[float, Field(gt=0)] | None] = Field(
        default=[None],
        description="How long the laser stays on from the trigger (laserEnd duration), or the most it stays on (stimulusOff); required unless laserEnd is outcome, and absent then",
    )

    @field_validator("device", mode="before")
    @classmethod
    def _retired_device(cls, value: Any) -> Any:
        # A task whose own device enum keeps the record label reads it, so its old records load as they ran; every launch
        # check refuses it (check_task.problems, optogenetics_problems, opto_device, the C# Start and Go).
        own = cls.model_fields["device"].annotation
        if value == ZAPIT_MATLAB_RECORD and not (isinstance(own, type) and issubclass(own, StrEnum) and value in {d.value for d in own}):
            raise ValueError(ZAPIT_MATLAB_RETIRED)
        return value

    @property
    def on(self) -> bool:
        """Whether the experiment has a device."""
        return self.device != OptoDevice.NONE

    @model_validator(mode="after")
    def _block_rules(self):
        if self.laser_end not in self.LASER_ENDS:
            raise ValueError(f"optogenetics.laserEnd {self.laser_end.value} is not this task's: one of {', '.join(m.value for m in self.LASER_ENDS)}")
        if self.laser_end == LaserEndMode.OUTCOME and any(d is not None for d in self.laser_duration_seconds):
            raise ValueError("optogenetics.laserDurationSeconds must be absent with optogenetics.laserEnd outcome: the cap is derived from the response window")
        if self.laser_end != LaserEndMode.OUTCOME and None in self.laser_duration_seconds:
            raise ValueError(f"optogenetics.laserDurationSeconds must be given with optogenetics.laserEnd {self.laser_end.value}")
        for lead in self.laser_to_stimulus_seconds:
            if (problem := lead_step_problem(lead)):
                raise ValueError(problem)
        if self.on and not self.zapit_conditions_path:
            raise ValueError(f"optogenetics.device is {self.device.value} but optogenetics.zapitConditionsPath is empty")
        if self.on and None in self.laser_power_mw:
            raise ValueError(f"optogenetics.device is {self.device.value} but optogenetics.laserPowerMw is not set")
        return self


def lead_step_problem(lead: float) -> str:
    """Why a lead is refused on its own, or "": whole 0.05 s steps, at most 0.2 s (OptoExperiment's lead rules)."""
    if not math.isfinite(lead):
        return "optogenetics.laserToStimulusSeconds must be a finite number"
    if abs(lead / LEAD_STEP_SECONDS - round(lead / LEAD_STEP_SECONDS)) >= 1e-6:
        return f"optogenetics.laserToStimulusSeconds ({lead:g} s) must be a whole number of {LEAD_STEP_SECONDS:g} s steps"
    if lead > MAX_LEAD_SECONDS + 1e-9:
        return f"optogenetics.laserToStimulusSeconds ({lead:g} s) must be at most {MAX_LEAD_SECONDS:g} s"
    return ""


def _opto(combination: Mapping) -> Mapping:
    return (combination or {}).get("optogenetics") or {}


def _structure(combination: Mapping) -> Mapping:
    return (combination or {}).get("trialStructure") or {}


def _number(value: Any) -> float | None:
    return float(value) if isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value) else None


def _entry(block: Mapping, key: str, where: str) -> Any:
    """A combination's value of a task value field (a list): its one entry, or a bare value as a Settings_Combinations row
    holds it. ValueError for several entries: only a task's own values hold them, and these rules take each combination's."""
    value = block.get(key)
    if isinstance(value, list):
        if len(value) != 1:
            raise ValueError(f"{where}.{key} has {len(value)} entries: the opto rules take each combination's values, one entry each")
        return value[0]
    return value


def _structure_value(combination: Mapping, key: str) -> Any:
    return _entry(_structure(combination), key, "trialStructure")


def _opto_value(combination: Mapping, key: str) -> Any:
    return _entry(_opto(combination), key, "optogenetics")


def _window(combination: Mapping) -> float | None:
    return _number(_structure_value(combination, "responseWindowSeconds"))


def _end(combination: Mapping) -> float:
    """From stimulus onset to the trial's end (OptoExperiment.TrialEndSeconds): the window's opening plus the window, 0 without."""
    return (_number(_structure_value(combination, "stimulusToResponseWindowSeconds")) or 0.0) + (_window(combination) or 0.0)


def _lead(combination: Mapping) -> float:
    return _number(_opto_value(combination, "laserToStimulusSeconds")) or 0.0


def _iti(combination: Mapping) -> float:
    return _number(_structure_value(combination, "itiMinSeconds")) or 0.0


def _where(combination: Mapping) -> str:
    label = (combination or {}).get("label")
    return f" in Stage {label}" if label else ""


def outcome_cap_seconds(combinations: Sequence[Mapping]) -> float | None:
    """The outcome cap from the trigger (OptoExperiment.OutcomeCapSeconds): the longest stimulusToResponseWindowSeconds +
    responseWindowSeconds + laserToStimulusSeconds plus LASER_CAP_MARGIN_SECONDS; None when a combination has no window."""
    caps = []
    for combination in combinations:
        window = _window(combination)
        if window is None:
            return None
        caps.append(_end(combination) + _lead(combination))
    return max(caps) + LASER_CAP_MARGIN_SECONDS if caps else None


def overhead_seconds(device: OptoDevice, laser_end: LaserEndMode, bank_timing: BankTiming) -> float:
    """What a device needs after a laser's end before the next trigger (OptoExperiment.OverheadSeconds): Zapit-Bonsai a scan
    cycle, the ramp-down, the 0.05 s free margin, with an early stop (stimulusOff, outcome) ZapitDaq's 0.1 s early-stop lead, and
    the 0.2 s arm time."""
    early = LaserEndMode(laser_end) != LaserEndMode.DURATION
    device = opto_device(device)
    if device == OptoDevice.ZAPIT_BONSAI:
        return (bank_timing.scan_cycle_seconds + bank_timing.ramp_down_seconds + ZAPIT_FREE_MARGIN_SECONDS
                + (EARLY_STOP_LEAD_SECONDS if early else 0.0) + ZAPIT_ARM_SECONDS)
    return 0.0


def _laser_end(combinations: Sequence[Mapping]) -> LaserEndMode:
    first = _opto(combinations[0]) if combinations else {}
    return LaserEndMode(first.get("laserEnd") or LaserEndMode.DURATION)


def laser_limit(combinations: Sequence[Mapping], device: OptoDevice, bank_timing: BankTiming) -> LaserLimit:
    """The laser limit, one rule for every device (OptoExperiment.Limit): each combination's laser (its laserDurationSeconds;
    under laserEnd outcome the derived cap) within its own trial end plus itiMinSeconds less overhead_seconds, and the longest
    weighted one within the shortest lead plus trial end, plus the shortest interval less the lead, over the weighted
    combinations, less that overhead (limit_seconds, whichever rule refuses). Each combination is a whole taskParameters, by alias as JSON, and may carry a "weight"
    (1 without): weight 0 is held to its own limit only."""
    device = opto_device(device)
    weighted = [c for c in combinations if (c or {}).get("weight", 1) > 0]
    if device == OptoDevice.NONE or not weighted:
        return LaserLimit(0.0, math.inf, True, "")
    end = _laser_end(combinations)
    cap = outcome_cap_seconds(weighted) if end == LaserEndMode.OUTCOME else None
    if end == LaserEndMode.OUTCOME and cap is None:
        return LaserLimit(math.nan, math.nan, False, "optogenetics.laserEnd outcome needs trialStructure.responseWindowSeconds in every combination: the laser's cap is derived from it")
    overhead = overhead_seconds(device, end, bank_timing)
    name = "the laser's outcome cap" if end == LaserEndMode.OUTCOME else "optogenetics.laserDurationSeconds"

    def laser(c: Mapping) -> float:
        return cap if cap is not None else (_number(_opto_value(c, "laserDurationSeconds")) or 0.0)

    across = min(_lead(c) + _end(c) for c in weighted) + min(_iti(c) - _lead(c) for c in weighted) - overhead
    longest = max(laser(c) for c in weighted)
    for c in combinations:
        own = _end(c) + _iti(c) - overhead
        if laser(c) > own + 1e-9:
            return LaserLimit(longest, across, False, f"{name} ({laser(c):g} s) must be at most {own:g} s{_where(c)} (stimulusToResponseWindowSeconds + "
                                                      f"responseWindowSeconds + itiMinSeconds - {overhead:g} s the device needs after a laser)")
    if longest > across + 1e-9:
        return LaserLimit(longest, across, False, f"{name} ({longest:g} s) must be at most {across:g} s across the combinations: the shortest lead plus "
                                                  f"stimulus to trial end, plus the shortest interval less the lead, less {overhead:g} s the device needs after a laser")
    return LaserLimit(longest, across, True, "")


def trigger_pulse_width_ms(combinations, ramp_down_seconds: float) -> tuple[int, str]:
    """The ZapitTrigger line's pulse width the workflow writes at Go, in ms, and why there is none ("" when there is): the
    longest the workflow holds the line, the task's longest trial (zapit_trial_seconds) and the ramp-down it is held past the
    laser's end, at most LONGEST_TRIAL_SECONDS, plus TRIGGER_PULSE_MARGIN_SECONDS, rounded up (OptoExperiment.TriggerPulseWidthMs).
    The ramp-down cancels out: the width is the shortest trigger to the next less the arm time, so a longer ramp-down never
    shortens it. Refused above MAX_PULSE_WIDTH_MS, the Behavior board's PulseDO register (U16 ms).
    rig.yml's ZapitTrigger line is a TaskPulse: its width is never the rig's."""
    seconds, why = zapit_trial_seconds(combinations, ramp_down_seconds)
    if why:
        return 0, why
    width = math.ceil((min(seconds + float(ramp_down_seconds), LONGEST_TRIAL_SECONDS) + TRIGGER_PULSE_MARGIN_SECONDS) * 1000 - 1e-6)
    if width > MAX_PULSE_WIDTH_MS:
        return width, (f"the ZapitTrigger line's pulse width, the task's longest trial and its {float(ramp_down_seconds):g} s ramp-down plus "
                       f"{TRIGGER_PULSE_MARGIN_SECONDS:g} s, is {width} ms, "
                       f"more than the {MAX_PULSE_WIDTH_MS} ms a Behavior board's pulse can be")
    return width, ""


def optogenetics_problems(task: Mapping, combinations: Sequence[Mapping], bank_timing: BankTiming | None = None) -> list[str]:
    """Every problem of a task's optogenetics across the combinations it may draw (OptoExperiment.Create's rules short of the
    rig): task and combinations are taskParameters by alias as JSON, combinations the weighted ones (the task's own when
    empty). Per combination, the lead with the device's arm lead inside the shortest interval and the trigger no later than
    the response window's close (2 s without one); with a device, outcome's response window, stimulusOff's own off within
    the cap, the ramp-down within the interval, and laser_limit. bank_timing is the bank's or conditions file's, None
    before Go (BankTiming.none(): the arm time alone; Go has the last word)."""
    combinations = list(combinations) or [task]
    timing = bank_timing or BankTiming.none()
    device_value = _opto(task).get("device") or OptoDevice.NONE
    if device_value == ZAPIT_MATLAB_RECORD:
        return [ZAPIT_MATLAB_RETIRED]
    device = OptoDevice(device_value)
    arm = ZAPIT_ARM_SECONDS
    problems: list[str] = []
    for c in combinations:
        lead, iti, window = _lead(c), _iti(c), _window(c)
        if lead + arm > iti + 1e-9:
            problems.append(f"optogenetics.laserToStimulusSeconds ({lead:g} s) plus the {arm:g} s arm time must be at most "
                            f"trialStructure.itiMinSeconds ({iti:g} s){_where(c)}, the shortest interval")
        after = (_number(_structure_value(c, "stimulusToResponseWindowSeconds")) or 0.0) + (window if window is not None else UNLIMITED_WINDOW_TRIGGER_AFTER_SECONDS)
        if -lead > after + 1e-9:
            problems.append(f"optogenetics.laserToStimulusSeconds ({lead:g} s) puts the trigger more than {after:g} s after stimulus onset{_where(c)}, "
                            f"past the {'response window' if window is not None else 'limit without responseWindowSeconds'}")
    if device == OptoDevice.NONE:
        return list(dict.fromkeys(problems))
    end = _laser_end(combinations)
    for c in combinations:
        if end == LaserEndMode.OUTCOME and _window(c) is None:
            problems.append(f"optogenetics.laserEnd outcome needs trialStructure.responseWindowSeconds{_where(c)}: the laser's cap is derived from it")
        stimulus = _number(_entry((c or {}).get("stimulus") or {}, "durationSeconds", "stimulus"))
        duration = _number(_opto_value(c, "laserDurationSeconds"))
        if end == LaserEndMode.STIMULUS_OFF and stimulus is not None and duration is not None:
            lead = _lead(c)
            if -lead >= stimulus - 1e-9:
                problems.append(f"optogenetics.laserToStimulusSeconds ({lead:g} s) triggers the laser {-lead:g} s after stimulus onset, when the stimulus "
                                f"({stimulus:g} s) is already off: with optogenetics.laserEnd stimulusOff the laser would stop as it starts")
            elif lead + stimulus > duration + 1e-9:
                problems.append(f"optogenetics.laserDurationSeconds ({duration:g} s) is the laser's cap with optogenetics.laserEnd stimulusOff, but the stimulus "
                                f"goes off {lead + stimulus:g} s after the trigger: the cap would end the laser before the stimulus off")
        hold_max = _iti(c) - _lead(c) - arm
        if timing.ramp_down_seconds > hold_max + 1e-9:
            problems.append(f"the Zapit ramp-down ({timing.ramp_down_seconds:g} s) must be at most {hold_max:g} s{_where(c)} (itiMinSeconds - "
                            f"laserToStimulusSeconds - the {arm:g} s arm time): the trigger line is held that long past the laser's end")
    if not any(p.startswith("optogenetics.laserEnd outcome") for p in problems):
        limit = laser_limit(combinations, device, timing)
        if not limit.ok:
            problems.append(limit.problem)
    return list(dict.fromkeys(problems))


def zapit_trial_seconds(combinations, ramp_down_seconds: float) -> tuple[float, str]:
    """The task's Zapit trial buffer in seconds, for an experiment on Zapit-Bonsai that may draw any of `combinations`, and
    why the experiment cannot run ("" when it can). The rig app that launches the experiment calls it at launch and at Go. Each
    combination is a whole taskParameters, by alias as JSON (a trainingStages row or a trial condition over the task's own):
    the buffer comes from trialStructure.itiMinSeconds, stimulusToResponseWindowSeconds and responseWindowSeconds, and
    optogenetics.laserToStimulusSeconds alone:

    - a trial's end: stimulusToResponseWindowSeconds + responseWindowSeconds (0 without), as OptoExperiment.TrialEndSeconds
      and laser_limit count it, whatever responseWindowAlwaysFull says;
    - the shortest laser trigger to the next trigger: the shortest lead plus trial end, plus the shortest interval less the
      lead, each over the combinations (any may follow any);
    - less CoenRigs.Trials OptoLimits.OverheadSeconds: the conditions file's largest ramp-down (`ramp_down_seconds`) plus
      Zapit's ZAPIT_ARM_SECONDS arm time.

    Why not: OptoLimits.LeadProblem's words (a combination's lead plus the arm time must fit its own interval), a combination
    lacking a timing field, or no buffer left (0). The buffer is at most LONGEST_TRIAL_SECONDS, the longest Zapit trial
    (OptoExperiment.TrialBufferSeconds the same)."""
    leads, ends, itis = [], [], []
    for combination in combinations:
        values = {"trialStructure.itiMinSeconds": _structure_value(combination, "itiMinSeconds"),
                  "trialStructure.stimulusToResponseWindowSeconds": _structure_value(combination, "stimulusToResponseWindowSeconds"),
                  "optogenetics.laserToStimulusSeconds": _opto_value(combination, "laserToStimulusSeconds")}
        numbers: dict[str, float] = {}
        for name, value in values.items():
            if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
                return 0.0, f"{name}: it is {value!r}, not a number, so the task's Zapit trial buffer cannot be worked out"
            numbers[name] = float(value)
        window = _structure_value(combination, "responseWindowSeconds") or 0.0
        if isinstance(window, bool) or not isinstance(window, (int, float)) or not math.isfinite(window):
            return 0.0, f"trialStructure.responseWindowSeconds: it is {window!r}, not a number, so the task's Zapit trial buffer cannot be worked out"
        lead, iti = numbers["optogenetics.laserToStimulusSeconds"], numbers["trialStructure.itiMinSeconds"]
        if lead + ZAPIT_ARM_SECONDS > iti + 1e-9:  # OptoLimits.LeadProblem
            where = _where(combination) or " in the Task's Own Parameters"
            return 0.0, (f"trialStructure.itiMinSeconds: the shortest interval{where} is {iti:g} s, but optogenetics.laserToStimulusSeconds "
                         f"({lead:g} s) plus Zapit's {ZAPIT_ARM_SECONDS:g} s arm time must fit within it: lengthen the interval "
                         "or shorten the lead")
        leads.append(lead)
        ends.append(numbers["trialStructure.stimulusToResponseWindowSeconds"] + float(window))
        itis.append(iti)
    if not leads:
        return 0.0, "the task has no trial combination, so the task's Zapit trial buffer cannot be worked out"
    gap = min(lead + end for lead, end in zip(leads, ends)) + min(iti - lead for lead, iti in zip(leads, itis))
    ramp = float(ramp_down_seconds)
    if not math.isfinite(ramp) or ramp < 0:
        return 0.0, f"the Zapit conditions file's largest ramp-down is {ramp:g} s, so the task's Zapit trial buffer cannot be worked out"
    overhead = ramp + ZAPIT_ARM_SECONDS  # OptoLimits.OverheadSeconds
    seconds = min(max(gap - overhead, 0.0), LONGEST_TRIAL_SECONDS)
    if seconds <= 1e-9:
        return 0.0, (f"trialStructure.itiMinSeconds: the shortest laser trigger to the next ({gap:g} s) leaves no Zapit trial buffer "
                     f"after the Zapit conditions file's {ramp:g} s ramp-down and Zapit's {ZAPIT_ARM_SECONDS:g} s arm time: "
                     "lengthen it or shorten the conditions file's ramp-down")
    return seconds, ""


def zapit_open_ended_laser(combinations) -> str:
    """Why Zapit cannot run an experiment that may draw any of `combinations` (as zapit_trial_seconds takes them), "" when it
    can: a combination whose laser has no finite length, laserDurationSeconds above 0 or, under laserEnd outcome, a response
    window to derive the cap from. A combination with device none is not asked. Names the field and the stage row (its `label`)."""
    for combination in combinations:
        opto = _opto(combination)
        if (opto.get("device") or OptoDevice.NONE) == OptoDevice.NONE:
            continue
        where = _where(combination) or " in the Task's Own Parameters"
        if (opto.get("laserEnd") or LaserEndMode.DURATION) == LaserEndMode.OUTCOME:
            if _window(combination) is None:
                return f"trialStructure.responseWindowSeconds: Zapit needs a laser cap, which laserEnd outcome derives from the response window, and none is set{where}"
        elif not (_number(_opto_value(combination, "laserDurationSeconds")) or 0) > 0:
            return f"optogenetics.laserDurationSeconds: Zapit needs a laser duration, and none is set{where}"
    return ""
