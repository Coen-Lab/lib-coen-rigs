"""The lab's shared trial columns, and one experiment summarised from its files.

Every task's schemas/trial-columns.yml starts with the shared block, in order, with these types, units and descriptions
word for word (each task's own tests hold it to them with shared_block_problems), so one analysis reads every task.
The block is the lab's core (CORE_COLUMNS) with the opt-in blocks the task uses, each in its place: quietWait
(QUIET_WAIT_COLUMNS: quietWaitSeconds) after itiSeconds, trialEnd (TRIAL_END_COLUMNS: trialEndTime, for a task whose
response window always runs in full) after outcomeTime, optogenetics (OPTOGENETICS_COLUMNS: laserCondition, laserPointsMm,
laserPowerMw, laserTriggerTime, laserOn, laserStarted) after penalised, then a conditioned task's conditions (CONDITIONS_COLUMNS), stimulus (STIMULUS_COLUMNS)
and autoReward (AUTO_REWARD_COLUMNS) blocks, in that order. trialType and outcome are in the core by name, type and place,
each described by its task. A task's own columns follow the block.

summarise reads one experiment's WorkflowData/WorkflowData_Trials_<time>.csv, WorkflowData/WorkflowData_Events_<time>.csv (each
RewardDelivered row, Value the microlitres delivered and Detail the microlitres requested=), Settings/Settings_Task_<time>.json
(the lead and the penalty) and manifest.json (how the run ended), and checks the rows against each other and the task. It reads only files named <Name>_<time><suffix>
(coen_rigs.chunks); any other file named like one it reads is a NOTE, not read:

- trial numbers run 1, 2, 3 ... with none missing, and each outcome is correct, incorrect, noResponse, probe or auto;
- each trial's start (trialStartTime) came at its interval's end less the lead, max(laserToStimulusSeconds, -spouts.stimulusToSpoutsInSeconds
  unless spouts.alwaysIn, 0), its combination's values where it has them, plus quietWaitSeconds (never negative), within 2 ms;
- each stimulus came itiSeconds plus quietWaitSeconds after its interval started (itiStartTime), within 2 ms;
- each laser trigger (laserTriggerTime, when there was one) came laserToStimulusSeconds before the stimulus was due,
  within 2 ms;
- each interval after the first started at the last trial's outcome (its trialEndTime in a log with the trialEnd block,
  never before its outcome) plus its penaltyTimeoutSeconds, within 2 ms;
- each penalised trial (penalised) had its kind's timeout as its penaltyTimeoutSeconds (penalty.incorrect.timeoutSeconds, or on a miss
  penalty.noResponse.timeoutSeconds), an unpenalised one 0, and, in a log with penaltyFlashBrightness, its kind's
  flash.brightness as that (0 unpenalised);
- each trial with the laser on (laserOn) that was triggered has ZapitDaq's Armed, Started and one end (Ended, Stopped,
  Zeroed or Underflowed) in WorkflowData_Events' Zapit rows, played to that end, and its laserPowerMw is what they say was
  delivered (_laser_delivery; the power armed when its outcome came before the laser could start); no other trial has
  Zapit rows with the laser on. A laser-off trial is not checked;
- a run its manifest says completed has trials;
- each rewarded trial (rewarded) has a RewardDelivered row at its outcome (from 2 ms before it to REWARD_ANSWER_S after it,
  or after the rewards its valve was still firing: the row is the board's answer to the valve's write) requesting its rewardOfferedUl, on the trial's own valve where its
  row names a side (_valve), and no RewardDelivered but a manual drop's comes at the outcome of a trial not rewarded;
- every other RewardDelivered is a manual drop's: within MANUAL_ANSWER_S of when its valve could fire it, its own
  RewardValve-<Name>.Reward command or the end of the rewards it was still firing, one for each. Any left is a problem: a
  trial's answer that came late, its trial logged not rewarded;
- no RewardAnswerMissing row: a pulse the board had not answered 1 s after it was due (CoenRigs.Devices RewardsFired). One
  a RewardDelivered of its valve and volume follows is said so.

These checks run on finished trials, the rows of WorkflowData_Trials. A run stopped mid-trial has no row for that trial, but
a task that logs WorkflowData/WorkflowData_StimulusState_*.csv (harpTime, trialNumber, and auditoryLevelDbfs,
visualContrast or both: StimulusState's instantaneous columns, not the trial log's auditoryInitialLevelDbfs and
visualInitialContrast) shows it: rows for the trial after the last finished one are an
unfinished trial, reported in the summary (never a problem), and the first of them with a stimulus on (auditoryLevelDbfs
not NaN, or visualContrast above 0) is its stimulus onset, which gives the last outcome's interval
to the next stimulus. A task without that log has no unfinished trial.

A log without quietWaitSeconds has none (0), and a task file without optogenetics a lead of 0.
Performance and the response rate are performance()'s, which says what each counts.

A file without a column the checks read (harpTime, outcomeTime and the rest of the core) is one problem,
not checked further; without a Settings_Task file the checks that need the task are one problem. A trial row with an
empty cell, text, an infinity or NaN in a number column is a problem and its trial is not checked, except a NaN stimulusOnsetTime
(the stimulus never commanded), which is a NOTE, the trial left out of the response and interval times, and a NaN
laserTriggerTime (no trigger), which is not checked. An empty rewarded or penalised cell is a NOTE and read as False. A killed run can leave the last line of WorkflowData_Trials, or of the
last WorkflowData_Events or WorkflowData_StimulusState file, half-written, without a line end: a NOTE, that row not read; any other row
with more or fewer cells than its header is a problem, not read. `summarise-experiment <experiment folder> ...` prints each summary,
note and failed check, exiting 1 when a check fails.

With videos (`summarise-experiment --videos`), each camera video is also checked against its CSV, its frames counted
from the file (coen_rigs.video.video_frames): minutes for a long experiment, so it is asked for, not done by default. A killed
run's last frame with no CSV row is printed as a NOTE, not a problem (see video_frames).
"""

from __future__ import annotations

import argparse
import csv
import io
import json
import math
import re
import statistics
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Dict, Iterable, List, Optional, Set, Tuple

import yaml

from coen_rigs import chunks, trial_log
from coen_rigs.core.task import PENALTY_TIMEOUT_SECONDS
from coen_rigs.opto import ZAPIT_MATLAB_RECORD
from coen_rigs.video import video_frames

# (name, type, unit or None, description or None: None where each task describes it)
Column = Tuple[str, str, Optional[str], Optional[str]]

CORE_COLUMNS: List[Column] = [
    ("harpTime", "double", "s",
     "Harp time the row was complete, when the outcome was known (outcomeTime). The lab's time column, first in every "
     "log (lib-coen-rigs specs/logging.md, section 4); a trial's moments are read from their own columns."),
    ("trialNumber", "int", None, "The trial's number in the experiment, from 1."),
    ("trialType", "string", None, None),
    ("outcome", "string", None, None),
    ("itiStartTime", "double", "s",
     "Harp time the inter-trial interval before this trial began: the last trial's trialEndTime (its "
     "outcomeTime in a log without trialEndTime) plus its penaltyTimeoutSeconds, exactly; on trial 1 the first Harp clock tick once the trials started."),
    ("itiSeconds", "double", "s",
     "The inter-trial interval drawn for this trial (every trial draws its own), uniformly between "
     "trialStructure.itiMinSeconds and itiMaxSeconds: from itiStartTime to this trial's stimulus with a quiet mouse, "
     "the time to drink included. A task's quiet waits add quietWaitSeconds, so the stimulus was due at "
     "itiStartTime + itiSeconds + quietWaitSeconds (stimulusOnsetTime)."),
    ("trialStartTime", "double", "s",
     "Harp time the trial started: the end of its interval less the lead, max(laserToStimulusSeconds, "
     "-spouts.stimulusToSpoutsInSeconds unless spouts.alwaysIn, 0) in the task file (Settings_Task), each 0 for a task file without its block, plus quietWaitSeconds where the task has quiet waits."),
    ("stimulusOnsetTime", "double", "s",
     "Harp time the workflow commanded the stimulus on, NaN if it never was: the first tick of the 1 ms Harp clock at "
     "or after trialStartTime plus the lead, in every experiment. The physical onset is in the hardware logs."),
    ("stimulusOffTime", "double", "s",
     "Harp time the workflow commanded the stimulus off (CoenRigs.Trials StimulusTiming): the earlier of stimulusOnsetTime "
     "plus stimulus.durationSeconds and outcomeTime plus stimulus.responseToStimulusOffSeconds (unless null), at the first tick at "
     "or after it; known at the outcome, so logged in the row although it may come later. NaN if the stimulus never came "
     "on, or in a task whose stimulus the trial loop does not time. A task that ends it sooner itself says so (its note)."),
    ("outcomeTime", "double", "s",
     "Harp time the workflow knew the outcome, the same time as harpTime, as its own column so that every moment of a "
     "trial is named; the reward, the penalty sound and the timeout are timed from it. On a lick it is the Harp clock's "
     "latest tick when the workflow saw the lick, a few ms after it; each lick's own Harp time is in the lick "
     "detectors' logs."),
    ("rewardOfferedUl", "double", "ul",
     "Microlitres a reward on this trial gives, on every trial whether or not it was rewarded: the size the task drew "
     "for it (the task file's reward size, or a larger reward where the task has one); 0 on a trial that offers none. "
     "rewarded says whether it was given; what was delivered is RewardDelivered in WorkflowData_Events."),
    ("rewarded", "bool", None,
     "True when the board answered the write that opened the valve for the trial's reward (rewardOfferedUl; its "
     "RewardDelivered row in WorkflowData_Events, a few ms after outcomeTime); false on an outcome that earned it when the "
     "board had not answered by the next outcome. A stop before the board answered leaves the trial with no row. Which "
     "outcomes are rewarded is the task's (its note)."),
    ("penaltyTimeoutSeconds", "double", "s",
     "The timeout after this trial when it was penalised, else 0: the trial's penalty.incorrect.timeoutSeconds, or on a "
     "miss its penalty.noResponse.timeoutSeconds. The next interval starts after it (itiStartTime)."),
    ("penaltyFlashBrightness", "double", None,
     "The brightness of the penalty flash after this trial when it was penalised, else 0: the trial's "
     "penalty.incorrect.flash.brightness, or on a miss its penalty.noResponse.flash.brightness, 0 to 1 of the projector's "
     "full white after gamma correction; 0 when no flash played. A flash covers the whole projector field at its kind's "
     "flash.rateHz (white the first half of each cycle) from the outcome for the penalty sound's length (CoenRigs.Blocks "
     "PlayPenaltyFlash)."),
    ("penalised", "bool", None,
     "True when the trial was penalised: the timeout (penaltyTimeoutSeconds) and the penalty sound at the trial's "
     "penalty.incorrect.sound.levelDbfs, or on a miss its penalty.noResponse.sound.levelDbfs (none when mute), followed "
     "its outcome. Which trials are penalised, and which are misses, is the task's (its note)."),
]

QUIET_WAIT_COLUMNS: List[Column] = [
    ("quietWaitSeconds", "double", "s",
     "How long the quiet waits (lickQuietSeconds, wheelQuietSeconds and wheelQuietCm; CoenRigs.Core QuietWait), and the "
     "trial loop's start gate where the task has one, held this trial's start past the end of its interval less the lead; "
     "0 with the waits off or a quiet mouse."),
]

TRIAL_END_COLUMNS: List[Column] = [
    ("trialEndTime", "double", "s",
     "Harp time the trial ended and its timeout began: its outcomeTime; in a task whose response window always runs in full after a "
     "choice (responseWindowAlwaysFull; CoenRigs.Trials TrialTiming.ResponseWindowAlwaysFull), the response window's end, rewarded "
     "or not (outcomeTime on a miss). The next interval starts at it plus penaltyTimeoutSeconds (itiStartTime). Known at "
     "the outcome, so logged in the row although it may come later."),
]

OPTOGENETICS_COLUMNS: List[Column] = [
    ("laserCondition", "int", None,
     "The Zapit condition sent to Zapit this trial (its conditions file's number, from 1), laser on or off: every trial "
     "of an optogenetics experiment has one, so laser on is laserOn (drawn) or laserPowerMw > 0 (delivered), not laserCondition > 0. 0 without "
     "optogenetics."),
    ("laserPointsMm", "string", "mm",
     "Where Zapit aimed the laser this trial: laserCondition's points in the conditions file (Settings_ZapitConditions), "
     "in mm as written there, each point its AP then its ML separated by a space, points in the file's order separated "
     "by ; (stimLocations01 with ML [1.5, -1.5] and AP [-0.7, -0.7] is -0.7 1.5;-0.7 -1.5). Filled whenever "
     "laserCondition is above 0, laser on or off (at 0 mW the galvos still move there); empty without optogenetics."),
    ("laserPowerMw", "double", "mW",
     "Laser power delivered this trial, time-averaged per point: the Zapit bank's power for the trial's condition after "
     "the laser's maximum and rig.yml's zapit.ceilingMw (a peak) capped it (ZapitDaq's Armed event's cappedPowerMw), "
     "from calibration, not measured. Below the task's power when the "
     "bank capped it (the Zapit event rows' powerCapped). 0 on laser-off trials, without optogenetics, on a trial answered "
     "before its trigger, and on one ZapitDaq never started (laserStarted false: its trigger was missed, or LaserOff or a "
     "stop came first), unless its outcome came within 50 ms of the trigger, before Started could arrive (the Zapit event "
     "rows' samples settle that case)."),
    ("laserTriggerTime", "double", "s",
     "Harp time the workflow raised the Zapit trigger line (the laser, or at 0 mW the galvos and masking light alone): "
     "the first tick of the 1 ms Harp clock at or after laserToStimulusSeconds before the stimulus was due. NaN without "
     "optogenetics and on a trial that ended before its trigger, so a laser-off trial (a time, laserPowerMw 0) and one "
     "answered first (NaN) differ."),
    ("laserOn", "bool", None,
     "True when the trial drew the laser on (laserOnProbability, once trialsBeforeLaser trials are past), whether or not "
     "it fired: a laser-off trial (false) is a control, its galvos and masking light played as on a laser trial. False "
     "without optogenetics."),
    ("laserStarted", "bool", None,
     "True when ZapitDaq reported the trial's Started after its trigger by the outcome: its samples (laser, galvos and "
     "masking light) began. A laser trial or a control with laserStarted false did not play, unless its outcome came "
     "within 50 ms of the trigger, before Started could arrive (the Zapit event rows settle that case). A Started before "
     "the trigger stops the workflow. False without optogenetics."),
]

CONDITIONS_COLUMNS: List[Column] = [
    ("trialConditionId", "int", None,
     "The 0-based index of the trial's condition in trialConditions of the task file as run (Settings_Task), which gives its "
     "weight, pairs and condition-level values (set), from which its trialType is derived at Go. A repeat keeps the condition of "
     "the trial it repeats."),
    ("trialCombinationId", "int", None,
     "The trial's row in the experiment's Settings_Combinations (0-based, experiment-wide): the combination it was drawn from, one "
     "pick of every list (pairs zipped), whose values that differ between combinations or from Settings_Task are the row's "
     "values; the row's trialConditionId and trialType are this trial's. A repeat keeps the combination of the trial it repeats."),
]

STIMULUS_COLUMNS: List[Column] = [
    ("visualInitialContrast", "double", None,
     "Grating contrast as the trial starts, as BonVision's Contrast, 1 full contrast; 0 when no grating was shown."),
    ("visualPhaseRad", "double", "rad",
     "The grating's phase, drawn uniformly from 0 to 2 pi for every trial from the seeded stream (CoenRigs.Trials ConditionedTrial)."),
    ("auditoryInitialLevelDbfs", "double", "dBFS",
     "The sound's level in dBFS RMS as the trial starts, the trial's auditoryStimulus.initialLevelDbfs; NaN when no sound played (mute)."),
    ("auditoryInitialAzimuthDeg", "double", "deg",
     "Azimuth of the speaker that played, rig.yml's nearest to the initial azimuth drawn; NaN when none played "
     "(auditoryInitialLevelDbfs NaN) or when every speaker played (auditoryStimulus.initialAzimuthDeg all)."),
    ("auditoryInitialElevationDeg", "double", "deg",
     "Elevation of the speaker that played as the trial starts; NaN when none or every speaker played, as auditoryInitialAzimuthDeg."),
]

AUTO_REWARD_COLUMNS: List[Column] = [
    ("autoReward", "bool", None,
     "True on an auto-reward trial (drawn with the task's autoRewardProbability): one rewarded without a correct response, "
     "its outcome auto when the auto-reward answered it with no response of the mouse's own; "
     "how, and so whether its reward came from the auto-reward, is the task's (its note)."),
]

# Each opt-in block by the name a task gives it, with the core column it follows; blocks after the same column follow it in
# this order.
BLOCKS: Dict[str, Tuple[str, List[Column]]] = {
    "quietWait": ("itiSeconds", QUIET_WAIT_COLUMNS),
    "trialEnd": ("outcomeTime", TRIAL_END_COLUMNS),
    "optogenetics": ("penalised", OPTOGENETICS_COLUMNS),
    "conditions": ("penalised", CONDITIONS_COLUMNS),
    "stimulus": ("penalised", STIMULUS_COLUMNS),
    "autoReward": ("penalised", AUTO_REWARD_COLUMNS),
}

TIME_COLUMN = "harpTime"
TOLERANCE_S = 0.002  # Harp-clock waits land within a tick or two of 1 ms
REWARD_ANSWER_S = 0.1  # a RewardDelivered row is the board's answer to the valve's write: 2 to 26 ms after the outcome on a rig
MANUAL_ANSWER_S = 5.0  # a manual drop's comes this soon after its command, or after the rewards its valve was still firing then
MANUAL_DROP = re.compile(r"Command RewardValve-(\S+)\.Reward\b")  # its Events row's Detail (CoenRigs.Logging LogControlEvents)


def shared_columns(blocks: Iterable[str]) -> List[Column]:
    """The shared block of a task using the opt-in `blocks` (names in BLOCKS): the core with each block in its place."""
    chosen = set(blocks)
    unknown = sorted(chosen - set(BLOCKS))
    if unknown:
        raise ValueError(f"no shared block {', '.join(unknown)}; the blocks are {', '.join(BLOCKS)}")
    columns: List[Column] = []
    for column in CORE_COLUMNS:
        columns.append(column)
        for name, (after, block) in BLOCKS.items():
            if name in chosen and after == column[0]:
                columns += block
    return columns


def shared_block_problems(columns: Dict[str, Any], blocks: Iterable[str]) -> List[str]:
    """What keeps a task's trial columns (its schemas/trial-columns.yml, read as a dict) from starting with the shared
    block of the opt-in `blocks` it uses (names in BLOCKS): each a sentence; none when the block is there, in order,
    with its types, units and descriptions."""
    shared = shared_columns(blocks)
    names = list(columns)
    problems = []
    want = [name for name, _, _, _ in shared]
    if names[: len(want)] != want:
        problems.append(f"the first {len(want)} columns are {names[:len(want)]}, not the shared block {want}")
    for name, kind, unit, description in shared:
        entry = columns.get(name)
        if not isinstance(entry, dict):
            continue
        if entry.get("type") != kind:
            problems.append(f"{name} is {entry.get('type')}, not {kind}")
        if entry.get("unit") != unit:
            problems.append(f"{name}'s unit is {entry.get('unit')}, not {unit}")
        if description is not None and entry.get("description") != description:
            problems.append(f"{name}'s description is not the shared block's (coen_rigs.trials.trials)")
    return problems


def regenerate_shared_descriptions(path: Path) -> List[str]:
    """A task's trial columns file (its schemas/trial-columns.yml) with each shared column described in this release's
    words, every other line as it was; returns the columns rewritten. The blocks are the ones whose columns the file has
    all of; a file that does not start with their shared block is not a shared-block task's and is left alone. Run by
    the workflow update (the setup tool's update-workflows, as regenerate-trial-columns) when it moves a task to a new
    release, so a reworded shared column reaches each task in the same commit. Raises when a description is still not
    the shared block's after the rewrite. A byte order mark is kept, and written back as it was read."""
    data = path.read_bytes()
    bom = data.startswith(b"\xef\xbb\xbf")
    text = data.decode("utf-8-sig")
    columns = yaml.safe_load(text) or {}
    blocks = [name for name, (_, block) in BLOCKS.items() if all(column[0] in columns for column in block)]
    shared = {name: description for name, _, _, description in shared_columns(blocks)}
    if list(columns)[: len(shared)] != list(shared):
        return []
    newline = "\r\n" if "\r\n" in text else "\n"
    lines = text.splitlines(keepends=True)
    changed: List[str] = []
    column, child, i = "", "", 0  # the column the line is in, and the indent of that column's own keys
    while i < len(lines):
        top = re.match(r"([A-Za-z]\w*):\s*(#.*)?$", lines[i])
        if top:
            column, child = top.group(1), ""
        elif not child and lines[i].strip():
            child = lines[i][: len(lines[i]) - len(lines[i].lstrip())]
        key = re.match(r"(\s+)description:", lines[i])
        end = i + 1
        if key and key.group(1) == child and shared.get(column) is not None:
            indent = key.group(1)
            # A description folded over several lines: those indented past its key are its own, and so is a blank line
            # inside them (a block of two paragraphs).
            while end < len(lines):
                if lines[end].strip():
                    if len(lines[end]) - len(lines[end].lstrip()) <= len(indent):
                        break
                    end += 1
                    continue
                after = next((line for line in lines[end:] if line.strip()), "")
                if len(after) - len(after.lstrip()) <= len(indent):
                    break
                end += 1
            if yaml.safe_load("".join(line[len(indent):] for line in lines[i:end]))["description"] != shared[column]:
                said = yaml.safe_dump({"description": shared[column]}, width=1_000_000, allow_unicode=True)
                lines[i:end] = [indent + said.rstrip("\n") + newline]
                changed.append(column)
                end = i + 1
        i = end
    if changed:
        written = "".join(lines)
        problems = [p for p in shared_block_problems(yaml.safe_load(written), blocks) if "description" in p]
        if problems:
            raise ValueError(f"{path}: {'; '.join(problems)} after the rewrite; nothing written")
        path.write_bytes(written.encode("utf-8-sig" if bom else "utf-8"))
    return changed


def regenerate_main() -> None:
    """regenerate-trial-columns [file]: regenerate_shared_descriptions on the file (schemas/trial-columns.yml by
    default), each column rewritten said."""
    path = Path(sys.argv[1] if len(sys.argv) > 1 else "schemas/trial-columns.yml")
    for name in regenerate_shared_descriptions(path):
        print(f"{path}: {name}'s description is the shared block's")


OUTCOMES = ("correct", "incorrect", "noResponse", "probe", "auto")  # in the task's camelCase, as its targets and trialType
GO_NO_GO = ("go", "noGo")  # a go/no-go task's own targets (one spout by design); noReward is a probe in either kind


def _auto(r: Dict[str, Any]) -> bool:
    """Whether the auto-reward answered a trial row: outcome auto, or in a log from before that outcome, autoReward and
    rewarded with no choice made (choice noResponse) or, with no choice column, correct."""
    if r.get("outcome") == "auto":
        return True
    if not (_true(r.get("autoReward", False)) and _true(r.get("rewarded", False))):
        return False
    return str(r.get("choice") or "noResponse") == "noResponse" if "choice" in r else r.get("outcome") == "correct"


def _responded(r: Dict[str, Any]) -> bool:
    """Whether the mouse responded in a trial row: its choice where the row has one, else an outcome other than noResponse."""
    if "choice" in r:
        return str(r.get("choice") or "noResponse") != "noResponse"
    return str(r.get("outcome") or "noResponse") != "noResponse"


def performance(rows: Iterable[Dict[str, Any]], licks: Optional[Dict[int, bool]] = None) -> Tuple[float, float]:
    """Performance and the response rate of trial rows (text or typed cells), each NaN with no trial to count.

    Performance is correct / (correct + incorrect) over the trials not offered a single spout as a guide (singleSpoutOffered
    False, as where the task does not record it) and every go/no-go trial (target go or noGo; one spout by design), a go
    trial with no lick (noResponse) counted incorrect. The response rate is the share of trials the mouse responded to: in
    a go/no-go task (a target go or noGo; a noReward probe alone does not make one) the go trials, else every trial, probes too, of those the ones responded to:
    where the row has a choice, any choice but noResponse (a withheld noGo is none; an auto-reward trial where the mouse
    chose a side is one); with no choice column, an outcome not noResponse. A trial the auto-reward answered (outcome auto,
    or in an older log autoReward and rewarded with no choice made, or correct with no choice column: a trial the drift
    carried into the reward zone) is responded to when the mouse licked in it, between its stimulus onset and its end
    (licks, by trialNumber), and not when it did not; where its licks are unknown it is left out. A probe (no right
    answer) is left out of Performance; in the response rate it is responded to when the mouse made a choice and not when
    its choice is noResponse, and left out with no choice column (its outcome, probe, does not say)."""
    rows = list(rows)
    licks = licks or {}
    go_no_go = any(str(r.get("target")) in GO_NO_GO for r in rows)
    correct = counted = 0
    for r in rows:
        target, outcome = str(r.get("target")), r["outcome"]
        go_miss = target == "go" and outcome == "noResponse"
        if (not _true(r.get("singleSpoutOffered", False)) or target in ("go", "noGo")) and (outcome in ("correct", "incorrect") or go_miss):
            counted += 1
            correct += outcome == "correct"
    answered = asked = 0
    for r in rows:
        if go_no_go and str(r.get("target")) != "go" or r["outcome"] == "probe" and "choice" not in r:
            continue
        if _auto(r):
            number = _trial_number(r)
            licked = licks.get(number) if number is not None else None
            if licked is None:
                continue  # licks unknown: left out
            answered += bool(licked)
        else:
            answered += _responded(r)
        asked += 1
    return (correct / counted if counted else float("nan"), answered / asked if asked else float("nan"))


def _trial_number(r: Dict[str, Any]) -> Optional[int]:
    try:
        return int(float(str(r.get("trialNumber"))))
    except (TypeError, ValueError):  # no number there: the row has no trial number
        return None


@dataclass
class Summary:
    folder: str
    run_outcome: str  # the manifest's run outcome (completed, stopped, ...), "not final" when it never closed; or unknown
    trials: int
    correct: int
    performance: float  # performance()'s first: correct / (correct + incorrect), two-spout and go/no-go trials; NaN with none
    responded: float = float("nan")  # performance()'s second: the share responded to; NaN with none
    response_seconds: List[float] = field(default_factory=list)  # each trial's outcome less its stimulus onset
    interval_seconds: List[float] = field(default_factory=list)  # each trial's end (trialEndTime, else outcomeTime) to the next stimulus onset
    requested_ul: float = 0.0  # the task's rewards: rewardOfferedUl of each rewarded trial
    delivered_ul: float = 0.0  # every RewardDelivered row's Value (manual rewards included)
    problems: List[str] = field(default_factory=list)
    videos: List[str] = field(default_factory=list)  # each camera video's frames and CSV rows, when checked
    notes: List[str] = field(default_factory=list)  # accepted, not problems: a killed run's video frames with no CSV row
    unfinished: Optional[int] = None  # the number of a trial the run stopped in (StimulusState rows, no Trial row), or None


# The chunked files summarise reads, as (folder, name, suffix): each <name>_<time><suffix> (coen_rigs.chunks).
TRIALS_FILES = ("WorkflowData", trial_log.LOG, ".csv")
EVENTS_FILES = ("WorkflowData", "WorkflowData_Events", ".csv")
STIMULUS_FILES = ("WorkflowData", "WorkflowData_StimulusState", ".csv")
TASK_FILES = ("Settings", "Settings_Task", ".json")


def _chunks(folder: Path, files: Tuple[str, str, str]) -> List[Path]:
    return chunks.files(folder / files[0], files[1], files[2])[0]


def skipped(folder: Path) -> List[str]:
    """A note for each file summarise does not read though it is named like one it does: not <Name>_<time><suffix>."""
    return [f"{p.relative_to(folder).as_posix()}: not read, not named {name}_<time>{suffix}"
            for sub, name, suffix in (TRIALS_FILES, EVENTS_FILES, STIMULUS_FILES, TASK_FILES)
            for p in chunks.files(folder / sub, name, suffix)[1]]


def _rows(folder: Path, files: Tuple[str, str, str], problems: List[str], notes: List[str]) -> List[Dict[str, str]]:
    """Every row of the chunked CSVs, in time order. The last file's last line without a line end is a row a killed run
    left half-written: a note, not read. Any other row whose cells do not match its header is a problem, not read."""
    rows: List[Dict[str, str]] = []
    logs = _chunks(folder, files)
    for log in logs:
        data = log.read_bytes()
        if log == logs[-1] and data and not data.endswith(b"\n"):
            notes.append(f"{log.name}: its last line has no line end, a row a killed run left half-written: not read")
            data = data[: data.rfind(b"\n") + 1]  # cut before decoding: the cut can fall inside a character
        text = data.decode("utf-8-sig")
        reader = csv.DictReader(io.StringIO(text, newline=""))
        for row in reader:
            if None in row or None in row.values():  # more cells than the header (key None), or fewer (value None)
                cells = sum(v is not None for k, v in row.items() if k is not None) + len(row.get(None) or [])
                problems.append(f"{log.name} line {reader.line_num}: {cells} cells, its header has {len(reader.fieldnames or [])}: not read")
                continue
            rows.append(row)
    return rows


def _f(row: Dict[str, str], column: str) -> float:
    return float(row[column])


def _quiet(row: Dict[str, str]) -> float:
    """quietWaitSeconds, 0 in a log without the quietWait block."""
    return _f(row, "quietWaitSeconds") if "quietWaitSeconds" in row else 0.0


def _end(row: Dict[str, str]) -> float:
    """When a trial ended and its timeout began: trialEndTime, or outcomeTime in a log without the trialEnd block."""
    return _f(row, "trialEndTime") if "trialEndTime" in row else _f(row, "outcomeTime")


def _true(text: Any) -> bool:
    return str(text).strip().lower() == "true"


# The columns summarise reads: of a trial row, and of an Events row.
TRIAL_NEEDS = ("trialNumber", "outcome", "itiStartTime", "itiSeconds", "trialStartTime", "stimulusOnsetTime", "outcomeTime", "rewardOfferedUl", "rewarded", "penaltyTimeoutSeconds", "penalised")
EVENT_NEEDS = (TIME_COLUMN, "Event", "Value")
# A trial row's numbers, and those of them that may be NaN, by their descriptions above; any other NaN, an infinity, an
# empty cell or text is a problem and the row's checks are skipped.
TRIAL_NUMBERS = ("trialNumber", "itiStartTime", "itiSeconds", "trialStartTime", "stimulusOnsetTime", "outcomeTime",
                 "rewardOfferedUl", "penaltyTimeoutSeconds", "penaltyFlashBrightness", "quietWaitSeconds", "laserTriggerTime",
                 "trialEndTime")
NAN_ALLOWED = ("stimulusOnsetTime", "laserTriggerTime")


def _not_numbers(row: Dict[str, str]) -> List[str]:
    """Each of a trial row's number columns that is not a number it may hold, as `column 'cell'`."""
    bad = []
    for column in TRIAL_NUMBERS:
        if column not in row:
            continue
        try:
            value = float(row[column])
        except (TypeError, ValueError):
            bad.append(f"{column} {row[column]!r}")
            continue
        if math.isinf(value) or (math.isnan(value) and column not in NAN_ALLOWED):
            bad.append(f"{column} {row[column]!r}")
    return bad


def _rewarded(row: Dict[str, str]) -> bool:
    return _true(row["rewarded"])


def _requested(detail: str) -> Optional[float]:
    """A RewardDelivered row's requested microlitres (`requested=` in its Detail), or None without one. Raises ValueError
    for a `requested=` that is not a number (a comma-decimal PC once wrote 2,5, which the row's writer made 2;5)."""
    for part in str(detail or "").split():
        if part.startswith("requested="):
            value = part[len("requested="):]
            try:
                return float(value)
            except ValueError:
                raise ValueError(f"requested={value} is not a number") from None
    return None


LASER_NEEDS = ("laserOn", "laserTriggerTime", "laserPowerMw")  # the trial columns _laser_delivery reads
LASER_ENDS = ("Ended", "Stopped", "Zeroed", "Underflowed")  # the ZapitDaq events that end a trial, one each
STARTED_GRACE_S = 0.05  # ZapitDaqOptoSystem.StartedGraceSeconds: an outcome sooner after the trigger logs the armed power
PLAY_CONDITION_TRIAL = 0  # CoenRigs.Zapit ZapitPlay.SetupTrial: Play Condition's, before Go, no trial of the run


@dataclass
class _ZapitEvent:
    """A Zapit row of WorkflowData_Events (CoenRigs.Opto ZapitEventRow)."""
    kind: str
    trial: int
    laser_on: bool
    power_mw: float  # cappedPowerMw
    generated: int  # samples generated when the event was seen, of the trial's samples
    samples: int


def _zapit_event(detail: str) -> _ZapitEvent:
    """A Zapit row's Detail: its kind, then `name value` pairs up to `detail`, free text. Raises KeyError or ValueError
    for one not written so."""
    kind, *words = detail.split(" detail", 1)[0].split()
    said = dict(zip(words[::2], words[1::2]))
    generated, samples = said["samples"].split("/")
    return _ZapitEvent(kind, int(said["trial"]), _true(said["laserOn"]), float(said["cappedPowerMw"]), int(generated), int(samples))


def _laser_delivery(s: Summary, rows: List[Optional[Dict[str, str]]], events: List[Dict[str, str]], task: Optional[_Task]) -> None:
    """Each laser trial's row against its ZapitDaq events, by trial number. ZapitDaq logs a trial's end before it arms the
    next, so only the run's last trial's may be missing or Zeroed (the run stopped with its laser still playing): a NOTE. The
    trial after the last row is the one the run stopped in. A trial answered within STARTED_GRACE_S of its trigger and
    stopped before it started logs the armed power by design: a NOTE. A record of MATLAB Zapit has no such events: a NOTE."""
    if task is not None and _at(task.params, "optogenetics.device") == ZAPIT_MATLAB_RECORD:
        s.notes.append("optogenetics.device zapitMatlab: MATLAB Zapit logged no start or end, so the laser's delivery is not checked")
        return
    zapit: Dict[int, List[_ZapitEvent]] = {}
    for e in events:
        if e["Event"] != "Zapit":
            continue
        try:
            event = _zapit_event(e.get("Detail", ""))
        except (KeyError, ValueError):
            s.problems.append(f"WorkflowData_Events: the Zapit row at {TIME_COLUMN} {e[TIME_COLUMN]} cannot be read: {e.get('Detail', '')!r}")
            continue
        if event.trial != PLAY_CONDITION_TRIAL:
            zapit.setdefault(event.trial, []).append(event)
    lasers = {number for number, mine in zapit.items() if any(e.laser_on for e in mine)}
    columns = next((row for row in rows if row is not None), None)
    missing = [c for c in LASER_NEEDS if columns is not None and c not in columns]
    if missing:
        if lasers or "laserOn" not in missing:
            s.problems.append(f"WorkflowData_Trials has no {', '.join(missing)} column: the laser's delivery not checked")
        return
    # A row that cannot be read is a problem already; its place is its number.
    readable = [None if row is None or _not_numbers(row) else row for row in rows]
    numbers = {n + 1 if row is None else int(_f(row, "trialNumber")) for n, row in enumerate(readable)}
    last = max(numbers | set(zapit), default=0)
    for row in readable:
        if row is None:
            continue
        number = int(_f(row, "trialNumber"))
        mine = zapit.get(number, [])
        kinds = [e.kind for e in mine]
        said = ", ".join(kinds) or "none"
        if not _true(row["laserOn"]):
            if number in lasers:
                s.problems.append(f"trial {number}: laserOn is {row['laserOn']}, but its Zapit rows ({said}) have the laser on")
            continue
        delivered = mine[kinds.index("Started")].power_mw if "Started" in kinds else 0.0
        answered = _f(row, "outcomeTime") - _f(row, "laserTriggerTime")  # NaN: answered before its trigger
        power = "was delivered"
        if kinds == ["Armed", "Stopped"] and answered < STARTED_GRACE_S:
            delivered, power = mine[0].power_mw, "was armed"
            s.notes.append(f"trial {number}: answered {answered:.3f} s after its laser's trigger, before the laser started: "
                           "its laserPowerMw is the power armed, none delivered")
        elif "Started" not in kinds:
            if not math.isnan(answered):
                s.problems.append(f"trial {number}: its laser was triggered but never started (its Zapit rows: {said})")
        elif kinds[:2] != ["Armed", "Started"] or len(kinds) > 3 or any(k not in LASER_ENDS for k in kinds[2:]):
            s.problems.append(f"trial {number}: its Zapit rows are {said}, not one Armed, one Started and one end")
        elif kinds[-1] in ("Started", "Zeroed"):
            if number == last:
                s.notes.append(f"trial {number}: the run stopped with its laser still playing (its Zapit rows: {said})")
            else:
                s.problems.append(f"trial {number}: its laser started but "
                                  + ("was zeroed mid-run" if kinds[-1] == "Zeroed" else "its end was never logged"))
        elif kinds[-1] == "Underflowed" or kinds[-1] == "Ended" and mine[-1].generated < mine[-1].samples:
            s.problems.append(f"trial {number}: its laser was cut short ({kinds[-1]} at sample {mine[-1].generated} of {mine[-1].samples})")
        try:
            logged = float(row["laserPowerMw"])
        except ValueError:  # no number agrees with nothing
            logged = float("nan")
        if not math.isclose(logged, delivered, rel_tol=1e-6, abs_tol=1e-9):
            s.problems.append(f"trial {number}: laserPowerMw {row['laserPowerMw']}, but its Zapit rows ({said}) say {delivered:g} mW {power}")
    for number in sorted(lasers - numbers - {max(numbers, default=0) + 1}):
        s.problems.append(f"WorkflowData_Events: Zapit rows with the laser on for trial {number} "
                          f"({', '.join(e.kind for e in zapit[number])}), which has no row in WorkflowData_Trials")


INCORRECT_TIMEOUT_PATH = "penalty.incorrect.timeoutSeconds"  # a penalised choice's timeout
MISS_TIMEOUT_PATH = "penalty.noResponse.timeoutSeconds"  # a penalised miss's; penalty.noResponse null: misses never penalised
_MISSING = object()


def _at(values: Any, path: str) -> Any:
    """A dotted path in nested task values, _MISSING where a key is not there, None under a null block."""
    for key in path.split("."):
        if values is None:
            return None
        if not isinstance(values, dict) or key not in values:
            return _MISSING
        values = values[key]
    return values


@dataclass
class _Task:
    params: Dict[str, Any]  # the task file's taskParameters
    combinations: Optional[Dict[int, Dict[str, Any]]]  # Settings_Combinations' values by trialCombinationId; None without it

    def value(self, row: Dict[str, str], path: str, default: Any) -> Any:
        """A trial's value at a dotted path: its combination's where it sets it (or a block above it), else the task
        file's one entry, else default. Raises ValueError for a trialCombinationId the table does not have, or a task file
        list of several entries no combination picks from."""
        if self.combinations is not None and trial_log.ID in row:
            combination = self.combinations.get(int(float(row[trial_log.ID])))
            if combination is None:
                raise ValueError(f"{trial_log.ID} {row[trial_log.ID]} is not a row of {trial_log.COMBINATIONS_FILE[1]}")
            parts = path.split(".")
            for n in range(len(parts), 0, -1):
                key = ".".join(parts[:n])
                if key in combination:
                    found = _at({"v": combination[key]}, ".".join(["v"] + parts[n:]))
                    return default if found is _MISSING else found
        found = _at(self.params, path)
        if isinstance(found, list):  # a task value is a list; a combination holds the entry it drew
            if len(found) != 1:
                raise ValueError(f"{path} has {len(found)} entries in the task file and no combination gives the trial's")
            found = found[0]
        return default if found is _MISSING else found

    def laser_to_stimulus(self, row: Dict[str, str]) -> float:
        return float(self.value(row, "optogenetics.laserToStimulusSeconds", 0.0) or 0.0)

    def lead(self, row: Dict[str, str]) -> float:
        """max(laserToStimulusSeconds, -spouts.stimulusToSpoutsInSeconds unless spouts.alwaysIn, 0)."""
        spouts = 0.0 if self.value(row, "spouts.alwaysIn", False) else -float(self.value(row, "spouts.stimulusToSpoutsInSeconds", 0.0) or 0.0)
        return max(self.laser_to_stimulus(row), spouts, 0.0)

    def timeout(self, row: Dict[str, str]) -> float:
        """A penalised trial's timeout: penalty.incorrect.timeoutSeconds, or on a miss (no choice where the row has one,
        else outcome noResponse) penalty.noResponse.timeoutSeconds, its combination's where it sets it. Raises ValueError
        for a penalised miss whose penalty.noResponse is null."""
        if _responded(row):
            return float(self.value(row, INCORRECT_TIMEOUT_PATH, PENALTY_TIMEOUT_SECONDS))
        miss = self.value(row, MISS_TIMEOUT_PATH, PENALTY_TIMEOUT_SECONDS)
        if miss is None:
            raise ValueError("a penalised miss, but penalty.noResponse is null")
        return float(miss)

    def flash_brightness(self, row: Dict[str, str]) -> float:
        """A penalised trial's flash brightness: its kind's flash.brightness (as timeout() picks the kind), 0 by default."""
        kind = "penalty.incorrect" if _responded(row) else "penalty.noResponse"
        return float(self.value(row, kind + ".flash.brightness", 0.0) or 0.0)


def _task(folder: Path) -> Optional[_Task]:
    """The experiment's task file values the checks need (Settings/Settings_Task_<time>.json), and its combinations'
    (Settings/Settings_Combinations_<time>.json) where it has one, or None."""
    for path in _chunks(folder, TASK_FILES):
        try:
            params = json.loads(path.read_text(encoding="utf-8-sig"))["taskParameters"]
            if not isinstance(params, dict):
                return None
            tables = _chunks(folder, trial_log.COMBINATIONS_FILE)
            combinations = None
            if tables:
                rows = json.loads(tables[0].read_text(encoding="utf-8-sig"))["rows"]
                combinations = {int(r[trial_log.ID]): r["values"] for r in rows}
            return _Task(params, combinations)
        except (OSError, ValueError, KeyError, TypeError):  # unreadable: None, as the docstring says; the caller notes it
            return None
    return None


def summarise(folder: Path, videos: bool = False) -> Summary:
    """One experiment's summary and failed checks, from its files alone; with videos, each camera video against its CSV."""
    folder = Path(folder)
    if not folder.is_dir():  # mistyped, or on a share that cannot be reached
        return Summary(folder.name, "unknown", 0, 0, float("nan"), problems=[f"{folder} is not a folder"])
    s = _summarise(folder)
    s.notes += skipped(folder)
    if videos:
        checks = video_frames.check_videos(folder)
        s.videos = [video_frames.describe(check).strip() for check in checks]
        s.problems += [p for check in checks for p in check.problems]
        s.notes += [n for check in checks for n in check.notes] + video_frames.skipped(folder)
    return s


def _summarise(folder: Path) -> Summary:
    read_problems: List[str] = []
    read_notes: List[str] = []
    rows = trial_log.text_rows(folder, read_problems, read_notes)  # None: a row that could not be read, so each keeps its place
    trials = [row for row in rows if row is not None]
    events = _rows(folder, EVENTS_FILES, read_problems, read_notes)
    try:
        run = json.loads((folder / "manifest.json").read_text(encoding="utf-8-sig"))["run"]
        run_outcome = (run["outcome"] or "unknown") + (" (not final: the workflow never finished closing)" if run.get("final") is False else "")
    except (FileNotFoundError, ValueError, KeyError, TypeError):
        run_outcome = "unknown"
    if not rows and run_outcome.startswith("completed"):
        read_problems.append("the run completed, but " + ("WorkflowData_Trials has no rows" if _chunks(folder, TRIALS_FILES)
                                                          else "there is no WorkflowData/WorkflowData_Trials_<time>.csv"))
    missing = [f"WorkflowData_Trials has no {c} column" for c in TRIAL_NEEDS if trials and c not in trials[0]]
    missing += [f"WorkflowData_Events has no {c} column" for c in EVENT_NEEDS if events and c not in events[0]]
    if missing:
        return Summary(folder.name, run_outcome, len(trials), 0, float("nan"), problems=read_problems + missing, notes=read_notes)
    correct = sum(r["outcome"] == "correct" for r in trials)
    # It reads no lick data (licks are in the lick detectors' logs), so an auto trial's licks are unknown: left out.
    s = Summary(folder.name, run_outcome, len(trials), correct, *performance(trials), problems=read_problems, notes=read_notes)
    task = _task(folder)
    _laser_delivery(s, rows, events, task)
    if trials and task is None:
        s.problems.append("no readable Settings/Settings_Task_*.json: Go, the laser trigger and the timeout not checked")
    rewards = [e for e in events if e["Event"] == "RewardDelivered"]
    deliveries: List[_Delivery] = []
    for e in rewards:
        try:
            s.delivered_ul += float(e["Value"] or 0)
        except (TypeError, ValueError):
            s.problems.append(f"WorkflowData_Events: a RewardDelivered row's Value {e['Value']!r} is not a number")
        try:
            at = _f(e, TIME_COLUMN)
        except (TypeError, ValueError):
            s.problems.append(f"WorkflowData_Events: a RewardDelivered row's {TIME_COLUMN} {e[TIME_COLUMN]!r} is not a number")
            continue
        try:
            requested = _requested(e.get("Detail", ""))
        except ValueError as error:
            s.problems.append(f"WorkflowData_Events: the RewardDelivered row at {TIME_COLUMN} {e[TIME_COLUMN]}: {error}, "
                              "so its request is not checked")
            requested = None
        detail = str(e.get("Detail") or "")
        deliveries.append(_Delivery(at, requested, (detail.split() or [""])[0].lower(), _train_s(detail)))
    drops = _manual_drops(events, deliveries, range(len(deliveries)))  # what a manual drop could explain
    unclaimed = list(range(len(deliveries)))  # the deliveries at no outcome yet
    unread = None in rows  # an outcome whose time is not known: which RewardDelivered was its, neither
    last: Optional[Dict[str, str]] = None  # the row before, when its numbers could be read
    for n, row in enumerate(rows):
        if row is None:
            last = None
            continue
        bad = _not_numbers(row)
        if bad:
            s.problems.append(f"row {n + 1}: {', '.join(bad)} not a number, so the trial is not checked")
            unread = True
            last = None
            continue
        number = int(_f(row, "trialNumber"))
        if number != n + 1:
            s.problems.append(f"row {n + 1} is trial {number}: trial numbers should run 1, 2, 3 ...")
        empty = [c for c in ("rewarded", "penalised") if not row[c].strip()]
        if empty:
            s.notes.append(f"trial {number}: {' and '.join(empty)} empty, read as False")
        if row["outcome"] not in OUTCOMES:
            s.problems.append(f"trial {number}: outcome {row['outcome']!r} is not one of {', '.join(OUTCOMES)}")
        onset, end = _f(row, "stimulusOnsetTime"), _f(row, "outcomeTime")
        shown = not math.isnan(onset)
        planned = _f(row, "itiSeconds") + _quiet(row)
        if not shown:
            s.notes.append(f"trial {number}: stimulusOnsetTime NaN, the stimulus never commanded: left out of the "
                           "response and interval times")
        else:
            s.response_seconds.append(end - onset)
            if abs(onset - _f(row, "itiStartTime") - planned) > TOLERANCE_S:
                s.problems.append(f"trial {number}: stimulus {onset - _f(row, 'itiStartTime'):.4f} s after its interval started, "
                                  f"not itiSeconds + quietWaitSeconds = {planned:.4f} s")
        if _quiet(row) < 0:
            s.problems.append(f"trial {number}: quietWaitSeconds {_quiet(row):.4f} is negative")
        if task is not None:
            try:
                lead, laser_lead = task.lead(row), task.laser_to_stimulus(row)
            except (ValueError, TypeError) as e:
                s.problems.append(f"trial {number}: {e}, so its lead is not checked")
                lead = laser_lead = float("nan")
            go = _f(row, "itiStartTime") + planned - lead
            if not math.isnan(lead) and abs(_f(row, "trialStartTime") - go) > TOLERANCE_S:
                s.problems.append(f"trial {number}: trial start (trialStartTime) {_f(row, 'trialStartTime') - go:+.4f} s from its "
                                  f"interval's end less the lead ({lead:g} s) plus quietWaitSeconds")
            trigger = _f(row, "laserTriggerTime") if "laserTriggerTime" in row else float("nan")
            due = _f(row, "itiStartTime") + planned - laser_lead
            if not math.isnan(trigger) and not math.isnan(laser_lead) and abs(trigger - due) > TOLERANCE_S:
                s.problems.append(f"trial {number}: laser trigger {trigger - due:+.4f} s from laserToStimulusSeconds "
                                  f"({laser_lead:g} s) before the stimulus was due")
            penalised, timeout = _true(row["penalised"]), _f(row, "penaltyTimeoutSeconds")
            try:
                want = task.timeout(row) if penalised else 0.0
            except (ValueError, TypeError) as e:
                s.problems.append(f"trial {number}: {e}, so its timeout is not checked")
                want = timeout
            if abs(timeout - want) > 1e-9:
                s.problems.append(f"trial {number}: penaltyTimeoutSeconds {timeout:g} on a trial "
                                  f"{'penalised' if penalised else 'not penalised'}, not {want:g}")
            if "penaltyFlashBrightness" in row:
                flash = _f(row, "penaltyFlashBrightness")
                try:
                    want = task.flash_brightness(row) if penalised else 0.0
                except (ValueError, TypeError) as e:
                    s.problems.append(f"trial {number}: {e}, so its flash is not checked")
                    want = flash
                if abs(flash - want) > 1e-9:
                    s.problems.append(f"trial {number}: penaltyFlashBrightness {flash:g} on a trial "
                                      f"{'penalised' if penalised else 'not penalised'}, not {want:g}")
        if "trialEndTime" in row and _f(row, "trialEndTime") < end - TOLERANCE_S:
            s.problems.append(f"trial {number}: trialEndTime {_f(row, 'trialEndTime') - end:+.4f} s from its outcome, before it")
        if last is not None:
            due = _end(last) + _f(last, "penaltyTimeoutSeconds")
            if abs(_f(row, "itiStartTime") - due) > TOLERANCE_S:
                s.problems.append(f"trial {number}: interval started {_f(row, 'itiStartTime') - due:+.4f} s from the last "
                                  + ("trial's end (trialEndTime)" if "trialEndTime" in last else "outcome") + " plus its timeout")
            if shown:
                s.interval_seconds.append(onset - _end(last))
        last = row
        valve = _valve(row)
        offered = _f(row, "rewardOfferedUl")
        here = [i for v in {d.valve for d in deliveries} if valve is None or v in (valve, "") for i in _fired_from(deliveries, v, end, REWARD_ANSWER_S)]
        if _rewarded(row):
            here = [i for i in here if i in unclaimed]  # one answer is one trial's
            if all(i in drops for i in here):  # only drops: none that had to queue stands for the trial's
                here = [i for i in here if deliveries[i].at <= end + REWARD_ANSWER_S]
            # its own first: the microlitres it offered, then one no manual drop explains, then the earliest
            here.sort(key=lambda i: (abs((deliveries[i].requested or offered) - offered) > 1e-6, i in drops, deliveries[i].at))
        else:
            here = [i for i in here if i not in drops and deliveries[i].at <= end + REWARD_ANSWER_S]
        at_outcome = [deliveries[i].requested for i in here]
        for i in here[:1] if _rewarded(row) else here:  # a rewarded trial has one; any at another's outcome are named below
            if i in unclaimed:
                unclaimed.remove(i)
        if _rewarded(row):
            s.requested_ul += offered
            if not at_outcome:
                nearest = min((d.at for d in deliveries if valve is None or d.valve in (valve, "")), key=lambda t: abs(t - end), default=None)
                s.problems.append(f"trial {number}: rewarded with rewardOfferedUl {row['rewardOfferedUl']} but no RewardDelivered at its outcome"
                                  + (f" (the nearest {(nearest - end) * 1000:+.0f} ms from it)" if nearest is not None else ""))
            elif not any(r is None or abs(r - offered) <= 1e-6 for r in at_outcome):
                s.problems.append(f"trial {number}: rewarded with rewardOfferedUl {row['rewardOfferedUl']} but its RewardDelivered "
                                  f"requested {', '.join(f'{r:g}' for r in at_outcome)} ul")
        elif at_outcome:
            s.problems.append(f"trial {number}: a RewardDelivered at its outcome, but rewarded is False")
    if not unread:
        taken = _manual_drops(events, deliveries, unclaimed)
        s.problems += [f"WorkflowData_Events: the RewardDelivered row at {TIME_COLUMN} {deliveries[i].at} is at no trial's outcome and is no manual "
                       "drop's: an answer that came late, or a trial with no row" for i in unclaimed if i not in taken]
    s.problems += [f"WorkflowData_Events: RewardAnswerMissing at {TIME_COLUMN} {e[TIME_COLUMN]} ({e.get('Detail')}): {_missing_answer(e, deliveries)}"
                   for e in events if e["Event"] == "RewardAnswerMissing"]
    if not rows or rows[-1] is not None:  # the last row not read: which trial it was, so which was cut, is unknown
        _unfinished(s, folder, trials, last)
    return s


@dataclass
class _Delivery:
    at: float  # the board's answer to the first pulse
    requested: Optional[float]  # microlitres
    valve: str  # its rig.yml name, lower case; empty in a row that names none
    train_s: float  # from it until its valve can fire again


def _fields(detail: str) -> Dict[str, str]:
    return dict(part.split("=", 1) for part in detail.split() if "=" in part)


def _train_s(detail: str) -> float:
    """How long a RewardDelivered row's pulses keep its valve: each a width and a gap. 0 in a row that does not say (a converted run's)."""
    values = _fields(detail)
    try:
        seconds = float(values["pulses"]) * (float(values["pulseWidthMs"]) + float(values["pulseGapMs"])) / 1000
    except (KeyError, ValueError):
        return 0.0
    return seconds if math.isfinite(seconds) else 0.0


def _valve(row: Dict[str, str]) -> Optional[str]:
    """The valve a trial's reward comes from, where its row names a side: its target's, or on a random trial its choice's."""
    side = row.get("choice") if row.get("target") == "random" else row.get("target")
    return side if side in ("left", "right") else None


def _fired_from(deliveries: List[_Delivery], valve: str, at: float, limit: float) -> List[int]:
    """The valve's deliveries from `at` on, in time order, each within limit of when the valve could fire it: at, or the end
    of the rewards it was still firing."""
    found, due = [], at
    for i, d in sorted(enumerate(deliveries), key=lambda each: each[1].at):
        if d.valve != valve:
            continue
        if at - TOLERANCE_S <= d.at <= due + limit:
            found.append(i)
        if d.at <= due + REWARD_ANSWER_S:  # fired before, or straight after the one before it
            due = max(due, d.at + d.train_s)
    return found


def _missing_answer(event: Dict[str, str], deliveries: List[_Delivery]) -> str:
    """What became of a RewardAnswerMissing row's reward: RewardsFired gives the valve's next answer to a reward
    whose first pulse's was missing, its own come late or, that one lost, a reward's queued behind it."""
    detail = str(event.get("Detail") or "")
    fields = _fields(detail)
    try:
        at, requested = _f(event, TIME_COLUMN), float(fields["requested"])
    except (KeyError, TypeError, ValueError):
        at = requested = float("nan")  # matches none
    after = min((d for d in deliveries if d.valve == detail.split(" ")[0].lower() and d.at >= at), key=lambda d: d.at, default=None)
    if fields.get("pulse") == "1" and after is not None and after.requested == requested:
        return f"an answer followed, its RewardDelivered at {TIME_COLUMN} {after.at}"
    return "the board's answer was late or lost, so whether that reward was given is not known"


def _manual_drops(events: List[Dict[str, str]], deliveries: List[_Delivery], free: Iterable[int]) -> Set[int]:
    """The deliveries among `free` that are manual drops': for each command the first on its valve within MANUAL_ANSWER_S of
    when the valve could fire it, the command or the end of the rewards it was still firing."""
    free, taken = set(free), set()
    for e in events:
        command = MANUAL_DROP.match(str(e.get("Detail") or ""))
        if not command:
            continue
        try:
            at = _f(e, TIME_COLUMN)
        except (TypeError, ValueError):  # a command with no time claims nothing
            continue
        taken.update([i for i in _fired_from(deliveries, command[1].lower(), at, MANUAL_ANSWER_S) if i in free and i not in taken][:1])
    return taken


# WorkflowData_StimulusState's stimulus columns (instantaneous values, never renamed: not the trial log's
# auditoryInitialLevelDbfs and visualInitialContrast), each with when its value says the stimulus is on.
STIMULUS_ON_COLUMNS = {
    "auditoryLevelDbfs": lambda v: not math.isnan(float(v)),
    "visualContrast": lambda v: float(v) > 0,
}


def _unfinished(s: Summary, folder: Path, trials: List[Dict[str, str]], last: Optional[Dict[str, str]]) -> None:
    """The trial after the last finished one (trial 1 when none finished), when StimulusState has rows for it: the run stopped in it. Its first
    row with a stimulus on (auditoryLevelDbfs not NaN or visualContrast above 0, whichever columns the log has) is the stimulus the last outcome's interval ran to."""
    rows = _rows(folder, STIMULUS_FILES, s.problems, s.notes)
    if not rows:
        return
    onsets = [c for c in STIMULUS_ON_COLUMNS if c in rows[0]]
    if any(c not in rows[0] for c in ("harpTime", "trialNumber")) or not onsets:
        s.problems.append("WorkflowData_StimulusState lacks harpTime, trialNumber, or a stimulus column "
                          "(auditoryLevelDbfs, visualContrast): the unfinished trial not looked for")
        return
    try:
        cut = int(_f(trials[-1], "trialNumber")) + 1 if trials else 1
    except (TypeError, ValueError):  # the last trial has no number: no unfinished trial to look for
        return
    mine = []
    for r in rows:
        try:
            if int(_f(r, "trialNumber")) == cut:
                mine.append(r)
        except (TypeError, ValueError):  # a row without a trial number belongs to no trial
            continue
    if not mine:
        return
    s.unfinished = cut
    if last is None:
        return
    for r in mine:
        try:
            if any(STIMULUS_ON_COLUMNS[c](r[c]) for c in onsets):
                s.interval_seconds.append(_f(r, TIME_COLUMN) - _end(last))
                return
        except (TypeError, ValueError):  # a stimulus or time that is not a number: passed over
            continue


def describe(s: Summary) -> str:
    """The summary as lines of text, each failed check a PROBLEM line."""
    def spread(values: List[float]) -> str:
        return f"median {statistics.median(values):.2f} s (range {min(values):.2f} to {max(values):.2f})" if values else "none"

    def percent(x: float) -> str:
        return "none" if math.isnan(x) else f"{x:.0%}"

    cut = f", and trial {s.unfinished} unfinished at the stop" if s.unfinished is not None else ""
    lines = [f"{s.folder}: {s.run_outcome}, {s.trials} trials, {s.correct} correct{cut}",
             f"  performance {percent(s.performance)} (correct / (correct + incorrect), two-spout and go/no-go trials),"
             f" responded {percent(s.responded)}",
             f"  response (outcome less stimulus onset): {spread(s.response_seconds)}",
             f"  trial end to next stimulus: {spread(s.interval_seconds)}",
             f"  water: {s.requested_ul:g} ul asked by the task, {s.delivered_ul:g} ul delivered (RewardDelivered)"]
    lines += [f"  video {v}" for v in s.videos]
    lines += [f"  NOTE {n}" for n in s.notes]
    lines += [f"  PROBLEM {p}" for p in s.problems]
    return "\n".join(lines)


def main() -> None:
    parser = argparse.ArgumentParser(description="One experiment summarised from its files, with its consistency checks.")
    parser.add_argument("folders", nargs="+", type=Path, help="experiment folders (ses-...)")
    parser.add_argument("--videos", action="store_true", help="also count each camera video's frames against its CSV (minutes)")
    args = parser.parse_args()
    failed = False
    for folder in args.folders:
        try:
            s = summarise(folder, args.videos)
        except OSError as error:  # the other folders are still summarised
            s = Summary(folder.name, "unknown", 0, 0, float("nan"), problems=[f"{folder} cannot be read: {error}"])
        print(describe(s))
        failed |= bool(s.problems)
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
