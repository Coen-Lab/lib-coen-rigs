"""A conditioned task's trial optogenetics: the task file's block, its Go rules and the migration from the old block.

The task file's optogenetics.device chooses the opto system (none, zapitBonsai or zapitMatlab) and laserEnd when each laser
ends (duration, stimulusOff or outcome). The rules here are OpenRigs.Opto OptoExperiment's, one rule for every device:
the C# runs them at Go, this module before it (the task's model) and in the launching app (laser_limit,
trigger_hold_problem, zapit_trial_seconds). The laser-limit vectors (VECTORS_PATH) hold both to the same verdicts.
"""

import json
import math
import re
import shutil
from collections.abc import Mapping, Sequence
from dataclasses import dataclass
from datetime import datetime
from enum import StrEnum
from pathlib import Path, PurePosixPath
from typing import Any, ClassVar

from pydantic import ConfigDict, Field, model_validator

from open_rigs.components.zapit import ZAPIT_ARM_SECONDS, ZAPIT_FREE_MARGIN_SECONDS, ZAPIT_REPLY_MARGIN_SECONDS
from open_rigs.core.task import TaskBlock

# The laser-limit vectors, relative to the repository root: the source; the launching app's tests hold a byte-identical copy.
VECTORS_PATH = PurePosixPath("src/OpenRigs.Opto.Tests/Data/zapit-laser-limit-vectors.json")

LASER_CAP_MARGIN_SECONDS = 0.25  # OptoExperiment.LaserCapMarginSeconds: the outcome cap past the longest trigger to window close
LEAD_STEP_SECONDS = 0.05  # OptoExperiment.LeadStepSeconds: laserToStimulusSeconds is whole steps
MAX_LEAD_SECONDS = 0.2  # OptoExperiment.MaxLeadSeconds: the furthest the trigger may come before stimulus onset
UNLIMITED_WINDOW_TRIGGER_AFTER_SECONDS = 2.0  # OptoExperiment.UnlimitedWindowTriggerAfterSeconds
TRIGGER_PULSE_MARGIN_SECONDS = 1.0  # OptoExperiment.TriggerPulseMarginSeconds
LONGEST_TRIAL_SECONDS = 60.0  # OpenRigs.Zapit ZapitBank.LongestTrialSeconds: a memory bound, not a rig setting
EARLY_STOP_LEAD_SECONDS = 0.1  # OpenRigs.Zapit ZapitDaq.EarlyStopLeadSeconds
STOP_REPLY_MARGIN_SECONDS = 0.25  # OpenRigs.Opto.ZapitMatlab ZapitMatlabOptoSystem.StopReplyMarginSeconds


class OptoDevice(StrEnum):
    """The opto system that runs an experiment's trials, or none."""

    NONE = "none"
    ZAPIT_BONSAI = "zapitBonsai"
    ZAPIT_MATLAB = "zapitMatlab"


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
    """What a laser leaves after its end (OpenRigs.Opto BankTiming): the bank's longest scan cycle (0 for MATLAB Zapit) and
    the longest ramp-down (the bank's, or the conditions file's), in seconds."""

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
    its bank built by Zapit's setup before Go), zapitMatlab (MATLAB Zapit over TCP; goes when MATLAB Zapit is retired) or none.
    Every trial of an experiment with a device is sent a condition, laser-off trials at 0 mW, so galvo noise and masking
    light are the same on every trial. A task restricts laserEnd with LASER_ENDS."""

    LASER_ENDS: ClassVar[tuple[LaserEndMode, ...]] = tuple(LaserEndMode)

    # The launcher checks the task file against the schema, not this model: a device needs a conditions file and a power, and
    # every laserEnd but outcome a laserDurationSeconds. additionalProperties spelt out, as the launcher closes every object.
    model_config = ConfigDict(
        extra="forbid",
        json_schema_extra={
            "allOf": [
                {
                    "if": {"properties": {"device": {"enum": [OptoDevice.ZAPIT_BONSAI.value, OptoDevice.ZAPIT_MATLAB.value]}}, "required": ["device"]},
                    "then": {"properties": {"zapitConditionsPath": {"minLength": 1}, "laserPowerMw": {"type": "number"}}, "required": ["laserPowerMw"]},
                },
                {
                    "if": {"properties": {"laserEnd": {"const": LaserEndMode.OUTCOME.value}}, "required": ["laserEnd"]},
                    "then": {"properties": {"laserDurationSeconds": {"type": "null"}}},
                    "else": {"properties": {"laserDurationSeconds": {"type": "number"}}, "required": ["laserDurationSeconds"]},
                },
            ]
        },
    )

    device: OptoDevice = Field(
        default=OptoDevice.NONE,
        description="The opto system: none; zapitBonsai, ZapitDaq on this rig's NI card (rig.yml's Zapit-Bonsai fields), opened at launch only when the task file then says zapitBonsai; zapitMatlab, MATLAB Zapit over TCP to rig.yml's zapit host and port (goes when MATLAB Zapit is retired)",
    )
    zapit_conditions_path: str = Field(
        default="",
        description="Path to the Zapit conditions file. Its top-level stimLocations01, stimLocations02, ... entries are the conditions, numbered 1 to N with no gaps. Required with a device; the launching app keeps a copy beside the task file at Go",
    )
    laser_power_mw: float | None = Field(
        default=None,
        gt=0,
        description="Laser power on laser-on trials, in mW, the same for every condition, logged as laserPowerMw (0 on laser-off trials). Required with a device",
    )
    laser_on_probability: float = Field(
        ge=0,
        le=1,
        description="Probability that a trial after trialsBeforeLaser is a laser-on trial, shared equally by every condition in the conditions file; all other trials are sent a condition with the laser off",
    )
    laser_to_stimulus_seconds: float = Field(
        description="Signed, in seconds: the trigger (the ZapitTrigger line) comes this long before stimulus onset; 0 with it; negative after it. Whole 0.05 s steps, at most 0.2. The stimulus comes the lead after the trial's start in every experiment, device or not, so timing never reveals the laser",
    )
    trials_before_laser: int = Field(
        ge=0, description="Trials at the experiment's start with no laser-on trial among them (each still sent a condition, at 0 mW); laserOnProbability applies from the next trial"
    )
    laser_end: LaserEndMode = Field(
        default=LaserEndMode.DURATION,
        description="When the laser and the masking light end: duration, laserDurationSeconds after the trigger; stimulusOff, at the trial's stimulus off, at most laserDurationSeconds after the trigger; outcome, at the trial's outcome, at most the longest trigger to response window's close plus 0.25 s, derived at Go. One for the experiment (an experiment field)",
    )
    laser_duration_seconds: float | None = Field(
        default=None,
        gt=0,
        description="How long the laser stays on from the trigger (laserEnd duration), or the most it stays on (stimulusOff); required unless laserEnd is outcome, and absent then",
    )

    @property
    def on(self) -> bool:
        """Whether the experiment has a device."""
        return self.device != OptoDevice.NONE

    @model_validator(mode="after")
    def _block_rules(self):
        if self.laser_end not in self.LASER_ENDS:
            raise ValueError(f"optogenetics.laserEnd {self.laser_end.value} is not this task's: one of {', '.join(m.value for m in self.LASER_ENDS)}")
        if self.laser_end == LaserEndMode.OUTCOME and self.laser_duration_seconds is not None:
            raise ValueError("optogenetics.laserDurationSeconds must be absent with optogenetics.laserEnd outcome: the cap is derived from the response window")
        if self.laser_end != LaserEndMode.OUTCOME and self.laser_duration_seconds is None:
            raise ValueError(f"optogenetics.laserDurationSeconds must be given with optogenetics.laserEnd {self.laser_end.value}")
        if (problem := lead_step_problem(self.laser_to_stimulus_seconds)):
            raise ValueError(problem)
        if self.on and not self.zapit_conditions_path:
            raise ValueError(f"optogenetics.device is {self.device.value} but optogenetics.zapitConditionsPath is empty")
        if self.on and self.laser_power_mw is None:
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


def _window(combination: Mapping) -> float | None:
    return _number(_structure(combination).get("responseWindowSeconds"))


def _end(combination: Mapping) -> float:
    """From stimulus onset to the trial's end (OptoExperiment.TrialEndSeconds): the window's opening plus the window, 0 without."""
    return (_number(_structure(combination).get("stimulusToResponseWindowSeconds")) or 0.0) + (_window(combination) or 0.0)


def _lead(combination: Mapping) -> float:
    return _number(_opto(combination).get("laserToStimulusSeconds")) or 0.0


def _iti(combination: Mapping) -> float:
    return _number(_structure(combination).get("itiMinSeconds")) or 0.0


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
    the 0.2 s arm time; Zapit-MATLAB the ramp-down, the 0.2 s reply margin and with an early stop the 0.25 s stop reply margin."""
    early = LaserEndMode(laser_end) != LaserEndMode.DURATION
    device = OptoDevice(device)
    if device == OptoDevice.ZAPIT_BONSAI:
        return (bank_timing.scan_cycle_seconds + bank_timing.ramp_down_seconds + ZAPIT_FREE_MARGIN_SECONDS
                + (EARLY_STOP_LEAD_SECONDS if early else 0.0) + ZAPIT_ARM_SECONDS)
    if device == OptoDevice.ZAPIT_MATLAB:
        return bank_timing.ramp_down_seconds + (STOP_REPLY_MARGIN_SECONDS if early else 0.0) + ZAPIT_REPLY_MARGIN_SECONDS
    return 0.0


def _laser_end(combinations: Sequence[Mapping]) -> LaserEndMode:
    first = _opto(combinations[0]) if combinations else {}
    return LaserEndMode(first.get("laserEnd") or LaserEndMode.DURATION)


def _longest_laser(combinations: Sequence[Mapping], laser_end: LaserEndMode) -> float:
    if not combinations:
        return 0.0
    if laser_end == LaserEndMode.OUTCOME:
        return outcome_cap_seconds(combinations) or 0.0
    return max(_number(_opto(c).get("laserDurationSeconds")) or 0.0 for c in combinations)


def laser_limit(combinations: Sequence[Mapping], device: OptoDevice, bank_timing: BankTiming) -> LaserLimit:
    """The laser limit, one rule for every device (OptoExperiment.Limit): each combination's laser (its laserDurationSeconds;
    under laserEnd outcome the derived cap) within its own trial end plus itiMinSeconds less overhead_seconds, and the longest
    weighted one within the shortest lead plus trial end, plus the shortest interval less the lead, over the weighted
    combinations, less that overhead (limit_seconds, whichever rule refuses). Each combination is a whole taskParameters, by alias as JSON, and may carry a "weight"
    (1 without): weight 0 is held to its own limit only."""
    device = OptoDevice(device)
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
        return cap if cap is not None else (_number(_opto(c).get("laserDurationSeconds")) or 0.0)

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


def trigger_hold_problem(combinations: Sequence[Mapping], ramp_down_seconds: float, pulse_width_ms: float | None) -> str:
    """Why the rig's ZapitTrigger pulse (pulse_width_ms; None for no such line) cannot hold the trigger line for the task's
    longest laser from the trigger (duration, stimulusOff cap or outcome cap), its ramp-down and TRIGGER_PULSE_MARGIN_SECONDS,
    or "" (OptoExperiment.TriggerHoldProblem). The caller asks only when the line is used: Zapit-Bonsai, or Zapit-MATLAB on a
    hardware-triggered rig."""
    longest = _longest_laser(list(combinations), _laser_end(list(combinations)))
    needed = longest + float(ramp_down_seconds) + TRIGGER_PULSE_MARGIN_SECONDS
    if pulse_width_ms is None or (isinstance(pulse_width_ms, float) and math.isnan(pulse_width_ms)):
        return "rig.yml has no ZapitTrigger line with a FixedPulse width, so the board cannot end the trigger line should the workflow die: wire one"
    if pulse_width_ms / 1000 + 1e-9 >= needed:
        return ""
    return (f"rig.yml's ZapitTrigger pulseWidthMs ({pulse_width_ms:g}) is shorter than the task's longest trigger hold ({longest:g} s of laser, "
            f"the {ramp_down_seconds:g} s ramp-down and {TRIGGER_PULSE_MARGIN_SECONDS:g} s margin), so the board would end the line, and any "
            f"masking light on it, mid-trial: make it at least {math.ceil(needed * 1000 - 1e-6):g}")


def optogenetics_problems(task: Mapping, combinations: Sequence[Mapping], bank_timing: BankTiming | None = None) -> list[str]:
    """Every problem of a task's optogenetics across the combinations it may draw (OptoExperiment.Create's rules short of the
    rig): task and combinations are taskParameters by alias as JSON, combinations the weighted ones (the task's own when
    empty). Per combination, the lead with the device's arm lead inside the shortest interval and the trigger no later than
    the response window's close (2 s without one); with a device, outcome's response window, stimulusOff's own off within
    the cap, the ramp-down within the interval, and laser_limit. bank_timing is the bank's or conditions file's, None
    before Go (BankTiming.none(): the arm time alone; Go has the last word)."""
    combinations = list(combinations) or [task]
    timing = bank_timing or BankTiming.none()
    device = OptoDevice(_opto(task).get("device") or OptoDevice.NONE)
    arm = ZAPIT_REPLY_MARGIN_SECONDS if device == OptoDevice.ZAPIT_MATLAB else ZAPIT_ARM_SECONDS
    problems: list[str] = []
    for c in combinations:
        lead, iti, window = _lead(c), _iti(c), _window(c)
        if lead + arm > iti + 1e-9:
            problems.append(f"optogenetics.laserToStimulusSeconds ({lead:g} s) plus the {arm:g} s arm time must be at most "
                            f"trialStructure.itiMinSeconds ({iti:g} s){_where(c)}, the shortest interval")
        after = (_number(_structure(c).get("stimulusToResponseWindowSeconds")) or 0.0) + (window if window is not None else UNLIMITED_WINDOW_TRIGGER_AFTER_SECONDS)
        if -lead > after + 1e-9:
            problems.append(f"optogenetics.laserToStimulusSeconds ({lead:g} s) puts the trigger more than {after:g} s after stimulus onset{_where(c)}, "
                            f"past the {'response window' if window is not None else 'limit without responseWindowSeconds'}")
    if device == OptoDevice.NONE:
        return list(dict.fromkeys(problems))
    end = _laser_end(combinations)
    for c in combinations:
        if end == LaserEndMode.OUTCOME and _window(c) is None:
            problems.append(f"optogenetics.laserEnd outcome needs trialStructure.responseWindowSeconds{_where(c)}: the laser's cap is derived from it")
        stimulus = _number(((c or {}).get("stimulus") or {}).get("durationSeconds"))
        duration = _number(_opto(c).get("laserDurationSeconds"))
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
    the buffer comes from trialStructure.itiMinSeconds, stimulusToResponseWindowSeconds, responseWindowSeconds and
    responseWindowAlwaysFull, and optogenetics.laserToStimulusSeconds alone:

    - a trial's end: stimulusToResponseWindowSeconds + responseWindowSeconds (0 without), the window counted unless
      trialStructure.responseWindowAlwaysFull is explicitly false (the next interval then starts at the choice, so a window of 0);
    - the shortest laser trigger to the next trigger: the shortest lead plus trial end, plus the shortest interval less the
      lead, each over the combinations (any may follow any);
    - less OpenRigs.Trials OptoLimits.OverheadSeconds: the conditions file's largest ramp-down (`ramp_down_seconds`) plus
      Zapit's ZAPIT_ARM_SECONDS arm time.

    Why not: OptoLimits.LeadProblem's words (a combination's lead plus the arm time must fit its own interval), a combination
    lacking a timing field, or no buffer left (0). A trial is at most LONGEST_TRIAL_SECONDS whatever the buffer."""
    leads, ends, itis = [], [], []
    for combination in combinations:
        structure = _structure(combination)
        values = {"trialStructure.itiMinSeconds": structure.get("itiMinSeconds"),
                  "trialStructure.stimulusToResponseWindowSeconds": structure.get("stimulusToResponseWindowSeconds"),
                  "optogenetics.laserToStimulusSeconds": _opto(combination).get("laserToStimulusSeconds")}
        numbers: dict[str, float] = {}
        for name, value in values.items():
            if isinstance(value, bool) or not isinstance(value, (int, float)) or not math.isfinite(value):
                return 0.0, f"{name}: it is {value!r}, not a number, so the task's Zapit trial buffer cannot be worked out"
            numbers[name] = float(value)
        window = structure.get("responseWindowSeconds") or 0.0
        if isinstance(window, bool) or not isinstance(window, (int, float)) or not math.isfinite(window):
            return 0.0, f"trialStructure.responseWindowSeconds: it is {window!r}, not a number, so the task's Zapit trial buffer cannot be worked out"
        if structure.get("responseWindowAlwaysFull") is False:
            window = 0.0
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
    seconds = max(gap - overhead, 0.0)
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
        elif not (_number(opto.get("laserDurationSeconds")) or 0) > 0:
            return f"optogenetics.laserDurationSeconds: Zapit needs a laser duration, and none is set{where}"
    return ""


# The migration from the old block (enabled, or zapitBonsai and zapitMatlab) to device: run once per place, backups first.
_OLD_KEYS = ("enabled", "zapitBonsai", "zapitMatlab", "laserCapSeconds")
# A project whose old enabled: true was MATLAB Zapit (its name before any @branch ends so); any other's was ignored (none).
_ENABLED_MEANT_MATLAB = "-navigation"


def _truthy(value: Any) -> bool:
    return str(value).strip().strip('"').strip("'").lower() == "true"


def _old_device(old: Mapping[str, Any], project: str) -> OptoDevice:
    if _truthy(old.get("zapitBonsai")):
        return OptoDevice.ZAPIT_BONSAI
    if _truthy(old.get("zapitMatlab")):
        return OptoDevice.ZAPIT_MATLAB
    if _truthy(old.get("enabled")) and project.split("@")[0].endswith(_ENABLED_MEANT_MATLAB):
        return OptoDevice.ZAPIT_MATLAB
    return OptoDevice.NONE


def migrate_task_file(text: str, project: str) -> str:
    """A task file's text with its taskParameters' optogenetics block moved to device: enabled, zapitBonsai, zapitMatlab and
    laserCapSeconds removed and device written first in the block; a block with no laserEnd (until the outcome) gains
    laserEnd: outcome and loses laserDurationSeconds. The text unchanged when the block has none of the old keys. Lines
    outside the block, and the block's other lines with their comments, are kept as they are."""
    lines = text.splitlines(keepends=True)
    start = next((i for i, line in enumerate(lines) if re.match(r"^(\s+)optogenetics:\s*(#.*)?$", line)), None)
    if start is None:
        return text
    outer = len(lines[start]) - len(lines[start].lstrip())
    end = start + 1
    while end < len(lines) and (not lines[end].strip() or len(lines[end]) - len(lines[end].lstrip()) > outer):
        end += 1
    block = lines[start + 1:end]
    key = re.compile(r"^(\s+)([A-Za-z]+):\s*([^#\n]*?)\s*(#.*)?$")
    found = {m.group(2): m.group(3) for line in block if (m := key.match(line.rstrip("\r\n")))}
    if not any(k in found for k in _OLD_KEYS):
        return text
    indent = next((m.group(1) for line in block if (m := key.match(line.rstrip("\r\n")))), " " * (outer + 2))
    newline = "\r\n" if lines[start].endswith("\r\n") else "\n"
    outcome = "laserEnd" not in found
    drop = set(_OLD_KEYS) | ({"laserDurationSeconds"} if outcome else set())
    kept = [line for line in block if not ((m := key.match(line.rstrip("\r\n"))) and m.group(2) in drop)]
    added = [f"{indent}device: {_old_device(found, project).value}{newline}"]
    if outcome:
        kept.append(f"{indent}laserEnd: {LaserEndMode.OUTCOME.value}{newline}")
    return "".join(lines[:start + 1] + added + kept + lines[end:])


def migrate_values(values: Mapping[str, str], project: str) -> dict[str, str]:
    """A launch's dotted task values (Experiments.jsonl task_values, go_values: keys such as
    taskParameters.optogenetics.zapitBonsai, values JSON text such as "true") with the old opto keys replaced by device (JSON
    text, such as "\\"zapitMatlab\\""); unchanged when they have none. project is the workflow's, before any @branch."""
    out = dict(values)
    prefixes = {key.rsplit(".", 1)[0] for key in values if key.rsplit(".", 1)[-1] in _OLD_KEYS and key.rsplit(".", 1)[0].endswith("optogenetics")}
    for prefix in prefixes:
        old = {name: values.get(f"{prefix}.{name}") for name in _OLD_KEYS if f"{prefix}.{name}" in values}
        for name in old:
            del out[f"{prefix}.{name}"]
        out[f"{prefix}.device"] = json.dumps(_old_device(old, project).value)
    return out


def migrate_experiments_jsonl(path: Path, backup_dir: Path) -> int:
    """Each line of an Experiments.jsonl with every *_values dict moved by migrate_values, a go line taking its project from
    the launch line of the same run. Writes the file, after a copy to backup_dir (<stem>_<time>_opto-device<ext>), only when a
    line changed; returns how many did."""
    path = Path(path)
    raw = path.read_bytes().decode("utf-8")
    newline = "\r\n" if "\r\n" in raw else "\n"
    lines = raw.splitlines()
    projects: dict[str, str] = {}
    out, changed = [], 0
    for line in lines:
        if not line.strip():
            out.append(line)
            continue
        record = json.loads(line)
        if record.get("project") and record.get("run"):
            projects[record["run"]] = record["project"]
        project = record.get("project") or projects.get(record.get("run", ""), "")
        moved = False
        for key, values in list(record.items()):
            if key.endswith("_values") and isinstance(values, dict):
                new = migrate_values(values, project)
                if new != values:
                    record[key] = new
                    moved = True
        if moved:
            changed += 1
            line = json.dumps(record, ensure_ascii=False, separators=(",", ":"))
        out.append(line)
    if changed:
        backup_dir = Path(backup_dir)
        backup_dir.mkdir(parents=True, exist_ok=True)
        stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
        shutil.copy2(path, backup_dir / f"{path.stem}_{stamp}_opto-device{path.suffix}")
        path.write_bytes((newline.join(out) + (newline if raw.endswith(("\n", "\r\n")) else "")).encode("utf-8"))
    return changed
