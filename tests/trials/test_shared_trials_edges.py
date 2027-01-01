"""coen_rigs.trials.trials: the edges of the shared block and of summarise's checks that a mutation run found untested."""

import json
import math
import sys

import pytest
import yaml

from coen_rigs.core.task import PENALTY_TIMEOUT_SECONDS
from coen_rigs.trials import trials as trials_module
from coen_rigs.trials.trials import shared_block_problems, shared_columns, summarise
from test_shared_trials import COLUMNS, TASK
from test_shared_trials import UNCLAIMED, _chain, _experiment, _stimulus_state, _trial  # pyright: ignore[reportPrivateUsage]

BOTH = ("optogenetics", "quietWait")


def _block(blocks=BOTH):
    return {name: {"type": kind, **({"unit": unit} if unit else {}), "description": description or f"this task's {name}"}
            for name, kind, unit, description in shared_columns(blocks)}


def test_a_shared_block_without_its_last_column_is_named():
    columns = _block(())
    del columns["penalised"]
    columns["outcomeReason"] = {"type": "string", "description": "the task's own"}
    assert shared_block_problems(columns, ())[0].startswith("the first 15 columns are")


def test_a_shared_column_s_wrong_unit_is_named():
    columns = _block()
    columns["itiSeconds"]["unit"] = "ms"
    assert shared_block_problems(columns, BOTH) == ["itiSeconds's unit is ms, not s"]


def test_a_rewritten_description_keeps_the_keys_after_it(tmp_path):
    # A key straight after the description, and one after a blank line, are the column's own, not the description's.
    columns = _block()
    columns["harpTime"]["description"], columns["itiSeconds"]["description"] = "Old words.", "Older words."
    text = yaml.safe_dump(columns, sort_keys=False, width=1_000_000)
    text = text.replace("  description: Old words.\n", "  description: Old words.\n  note: kept straight after\n")
    text = text.replace("  description: Older words.\n", "  description: Older words.\n\n  note: kept after a blank line\n")
    path = tmp_path / "trial-columns.yml"
    path.write_text(text, encoding="utf-8")
    assert trials_module.regenerate_shared_descriptions(path) == ["harpTime", "itiSeconds"]
    written = path.read_text(encoding="utf-8")
    assert "\n\n  note: kept after a blank line\n" in written  # every other line as it was, the blank one too
    loaded = yaml.safe_load(written)
    assert loaded["harpTime"]["note"] == "kept straight after" and loaded["itiSeconds"]["note"] == "kept after a blank line"
    assert shared_block_problems(loaded, BOTH) == []


def test_a_description_the_rewrite_cannot_reach_raises_and_writes_nothing(tmp_path):
    # A column in flow style is not rewritten line by line: the file would still be wrong, so nothing is written.
    columns = _block()
    columns["harpTime"]["description"], columns["itiSeconds"]["description"] = "Old words.", "Older words."
    text = yaml.safe_dump(columns, sort_keys=False, width=1_000_000)
    text = text.replace("harpTime:\n  type: double\n  unit: s\n  description: Old words.\n",
                        "harpTime: {type: double, unit: s, description: Old words.}\n")
    path = tmp_path / "trial-columns.yml"
    path.write_text(text, encoding="utf-8")
    with pytest.raises(ValueError, match="harpTime's description is not the shared block's"):
        trials_module.regenerate_shared_descriptions(path)
    assert path.read_text(encoding="utf-8") == text


def test_a_go_no_go_task_s_response_rate_is_its_go_trials_alone():
    # A noReward probe in a go/no-go run is not a go trial: never asked, whatever its choice.
    rows = [{"target": "go", "outcome": "correct", "choice": "go"},
            {"target": "noReward", "outcome": "probe", "choice": "noResponse"}]
    assert trials_module.performance(rows) == (1.0, 1.0)


def test_a_probe_without_a_choice_column_is_left_out_of_the_response_rate():
    # Its outcome, probe, does not say whether the mouse responded.
    assert trials_module.performance([{"outcome": "noResponse"}, {"outcome": "probe"}])[1] == 0.0


def test_with_no_trial_to_count_each_figure_is_nan_not_zero():
    assert all(math.isnan(x) for x in trials_module.performance([]))
    # Only noGo trials: performance counts them, the response rate has no go trial to ask.
    performance, responded = trials_module.performance([{"target": "noGo", "outcome": "correct", "choice": "noResponse"}])
    assert performance == 1.0 and math.isnan(responded)


@pytest.mark.parametrize("column, cell", [("laserTriggerTime", "x"), ("penaltyFlashBrightness", "x"), ("trialEndTime", "x"),
                                          ("rewardOfferedUl", "x"), ("outcomeTime", "inf"), ("trialEndTime", "nan")])
def test_every_number_column_is_held_to_a_number(tmp_path, column, cell):
    # Each optional block's numbers too: a cell that is not one is a problem and the trial is not checked, never a crash.
    trials = _chain(3)
    for t in trials:
        t.update(laserTriggerTime=float("nan"), penaltyFlashBrightness=0.0, trialEndTime=t["outcomeTime"])
    trials[1][column] = cell
    rewards = [(t["outcomeTime"], 2.0) for t in trials if t["outcome"] == "correct"]
    columns = COLUMNS + ["laserTriggerTime", "penaltyFlashBrightness", "trialEndTime"]
    s = summarise(_experiment(tmp_path, trials, rewards, columns=columns))
    assert s.problems == [f"row 2: {column} {cell!r} not a number, so the trial is not checked"]


def test_an_earlier_events_chunk_without_a_last_line_end_is_still_read(tmp_path):
    # Only the last chunk can be cut by a kill; an earlier one was closed, its last row whole however it ends.
    trials = _chain(2)
    folder = _experiment(tmp_path, trials, [])
    first = folder / "WorkflowData" / "WorkflowData_Events_2026-11-14T01-00-00.csv"
    first.write_text(f"harpTime,Event,Detail,Value\n{trials[0]['outcomeTime']},RewardDelivered,left DO1,2", newline="")
    (folder / "WorkflowData" / "WorkflowData_Events_2026-11-14T02-00-00.csv").write_text("harpTime,Event,Detail,Value\n", newline="")
    s = summarise(folder)
    assert (s.problems, s.notes, s.delivered_ul) == ([], [], 2.0)


def test_a_combination_id_the_table_does_not_have_is_named(tmp_path):
    trials = _chain(1)
    trials[0]["trialCombinationId"] = 9
    folder = _experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], columns=COLUMNS + ["trialCombinationId"])
    (folder / "Settings" / "Settings_Combinations_2026-11-14T01-00-00.json").write_text(json.dumps({"rows": [{"trialCombinationId": 0, "values": {}}]}))
    assert summarise(folder).problems == ["trial 1: trialCombinationId 9 is not a row of Settings_Combinations, so its lead is not checked"]


def test_an_empty_task_list_is_a_problem_not_a_crash(tmp_path):
    trials = _chain(1)
    task = {**TASK, "spouts": {"stimulusToSpoutsInSeconds": []}}
    problems = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], task=task)).problems
    assert problems == ["trial 1: spouts.stimulusToSpoutsInSeconds has 0 entries in the task file and no combination gives the trial's, "
                        "so its lead is not checked"]


def test_a_laser_after_the_stimulus_gives_no_lead(tmp_path):
    # The trigger 100 ms after the stimulus and the spouts in 300 ms after it: the trial starts at its interval's end, the lead never negative.
    trials = [{**t, "trialStartTime": t["stimulusOnsetTime"], "laserTriggerTime": t["stimulusOnsetTime"] + 0.1} for t in _chain(2)]
    task = {**TASK, "optogenetics": {"laserToStimulusSeconds": [-0.1]}, "spouts": {"stimulusToSpoutsInSeconds": [0.3]}}
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], columns=COLUMNS + ["laserTriggerTime"], task=task))
    assert s.problems == []


@pytest.mark.parametrize("outcome", ["incorrect", "noResponse"])
def test_a_task_without_a_timeout_holds_a_penalised_trial_to_the_lab_s(tmp_path, outcome):
    trials = [_trial(1, 1000.0, 2.5, 3.0, outcome=outcome, timeout=PENALTY_TIMEOUT_SECONDS)]
    task = {"optogenetics": TASK["optogenetics"]}
    assert summarise(_experiment(tmp_path, trials, [], task=task)).problems == []


def test_a_task_without_a_flash_holds_a_penalised_trial_to_none(tmp_path):
    trials = [{**t, "penaltyFlashBrightness": 0.0} for t in _chain(2)]  # trial 2 penalised, the task names no flash
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], columns=COLUMNS + ["penaltyFlashBrightness"]))
    assert s.problems == []


@pytest.mark.parametrize("text", ['{"taskParameters": null}', '{"taskParameters": [1]}', "{not json", '{"other": {}}'])
def test_a_task_file_that_cannot_be_read_is_one_problem_not_a_crash_or_a_pass(tmp_path, text):
    trials = _chain(2)
    folder = _experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], task=None)
    (folder / "Settings").mkdir()
    (folder / "Settings" / "Settings_Task_2026-11-14T01-00-00.json").write_text(text)
    assert summarise(folder).problems == ["no readable Settings/Settings_Task_*.json: Go, the laser trigger and the timeout not checked"]


@pytest.mark.parametrize("column", ["trialNumber", "outcome", "itiStartTime", "itiSeconds", "trialStartTime", "stimulusOnsetTime",
                                    "outcomeTime", "rewardOfferedUl", "rewarded", "penaltyTimeoutSeconds", "penalised"])
def test_a_trial_log_without_a_column_the_checks_read_is_one_problem(tmp_path, column):
    s = summarise(_experiment(tmp_path, _chain(2), [], columns=[c for c in COLUMNS if c != column]))
    assert s.problems == [f"WorkflowData_Trials has no {column} column"]


@pytest.mark.parametrize("column", ["harpTime", "Event", "Value"])
def test_an_events_log_without_a_column_the_checks_read_is_one_problem(tmp_path, column):
    trials = _chain(2)
    folder = _experiment(tmp_path, trials, [])
    names = [c for c in ("harpTime", "Event", "Detail", "Value") if c != column]
    row = {"harpTime": trials[0]["outcomeTime"], "Event": "RewardDelivered", "Detail": "left DO1", "Value": 2.0}
    (folder / "WorkflowData" / "WorkflowData_Events_2026-11-14T01-00-00.csv").write_text(
        ",".join(names) + "\n" + ",".join(str(row[c]) for c in names) + "\n")
    assert summarise(folder).problems == [f"WorkflowData_Events has no {column} column"]


def test_only_reward_delivered_rows_are_rewards(tmp_path):
    # Every other event, at an outcome or not, is neither water nor a reward.
    trials = _chain(2)
    folder = _experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)])
    with open(folder / "WorkflowData" / "WorkflowData_Events_2026-11-14T01-00-00.csv", "a", newline="") as f:
        f.write(f"{trials[1]['outcomeTime']},PenaltyStarted,incorrect,4\n{trials[1]['outcomeTime'] + 0.01},Control,Go,1\n")
    s = summarise(folder)
    assert (s.problems, s.delivered_ul) == ([], 2.0)


def test_a_reward_whose_time_is_not_a_number_is_a_problem(tmp_path):
    trials = _chain(2)
    folder = _experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)])
    with open(folder / "WorkflowData" / "WorkflowData_Events_2026-11-14T01-00-00.csv", "a", newline="") as f:
        f.write("x,RewardDelivered,left DO1,1\n")
    s = summarise(folder)
    assert (s.problems, s.delivered_ul) == (["WorkflowData_Events: a RewardDelivered row's harpTime 'x' is not a number"], 3.0)


def test_a_repeated_trial_number_is_named(tmp_path):
    trials = _chain(3)
    trials[1]["trialNumber"] = 1
    rewards = [(t["outcomeTime"], 2.0) for t in trials if t["outcome"] == "correct"]
    assert summarise(_experiment(tmp_path, trials, rewards)).problems == ["row 2 is trial 1: trial numbers should run 1, 2, 3 ..."]


def test_the_response_time_runs_to_the_outcome_not_the_trial_s_end(tmp_path):
    trials, start = [], 1000.0
    for i in (1, 2):
        t = _trial(i, start, 2.5, 1.0)
        t["trialEndTime"] = t["stimulusOnsetTime"] + 3.5  # the response window run in full
        trials.append(t)
        start = t["trialEndTime"]
    s = summarise(_experiment(tmp_path, trials, [(t["outcomeTime"], 2.0) for t in trials], columns=COLUMNS + ["trialEndTime"]))
    assert s.problems == [] and s.response_seconds == [1.0, 1.0]


def test_a_stimulus_early_on_its_interval_is_named(tmp_path):
    trials = _chain(2)
    trials[1]["stimulusOnsetTime"] -= 0.01
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)]))
    assert s.problems == ["trial 2: stimulus 2.4900 s after its interval started, not itiSeconds + quietWaitSeconds = 2.5000 s"]


@pytest.mark.parametrize("late, named", [(0.0015, False), (0.0025, True)])
def test_the_tolerance_is_two_harp_ticks(tmp_path, late, named):
    trials = _chain(2)
    trials[1]["stimulusOnsetTime"] += late
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)]))
    assert bool(s.problems) == named


def test_any_negative_quiet_wait_is_named(tmp_path):
    trials = [_trial(1, 1000.0, 2.5, 3.0, quiet=-0.001)]
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)]))
    assert s.problems == ["trial 1: quietWaitSeconds -0.0010 is negative"]


def test_a_lead_that_cannot_be_worked_out_is_one_problem_and_not_checked_as_zero(tmp_path):
    trials = [{**_chain(1)[0]}]
    trials[0]["trialStartTime"] = trials[0]["stimulusOnsetTime"] - 0.3
    task = {**TASK, "spouts": {"stimulusToSpoutsInSeconds": [-0.3, 0.0]}}
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], task=task))
    assert s.problems == ["trial 1: spouts.stimulusToSpoutsInSeconds has 2 entries in the task file and no combination gives the trial's, "
                          "so its lead is not checked"]


def test_the_laser_trigger_keeps_its_own_lead_when_the_spouts_lead_is_longer(tmp_path):
    # The trial starts 0.3 s early for the spouts; the trigger still comes laserToStimulusSeconds (0.1 s) before the stimulus.
    trials = [{**t, "trialStartTime": t["stimulusOnsetTime"] - 0.3, "laserTriggerTime": t["stimulusOnsetTime"] - 0.1} for t in _chain(2)]
    task = {**TASK, "spouts": {"stimulusToSpoutsInSeconds": [-0.3]}}
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], columns=COLUMNS + ["laserTriggerTime"], task=task))
    assert s.problems == []


def test_an_early_laser_trigger_is_named(tmp_path):
    trials = [{**t, "laserTriggerTime": t["stimulusOnsetTime"] - 0.11} for t in _chain(1)]
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], columns=COLUMNS + ["laserTriggerTime"]))
    assert s.problems == ["trial 1: laser trigger -0.0100 s from laserToStimulusSeconds (0.1 s) before the stimulus was due"]


def test_a_trial_end_a_few_ms_before_its_outcome_is_named(tmp_path):
    trials = [{**t, "trialEndTime": t["outcomeTime"] - 0.01} for t in _chain(1)]
    s = summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], columns=COLUMNS + ["trialEndTime"]))
    assert s.problems == ["trial 1: trialEndTime -0.0100 s from its outcome, before it"]


@pytest.mark.parametrize("offset, problems", [
    (-0.001, []),  # a tick before the outcome: the same Harp time, at it
    (-0.05, ["trial 1: rewarded with rewardOfferedUl 2.0 but no RewardDelivered at its outcome (the nearest -50 ms from it)", UNCLAIMED.format(1005.45)]),
    (0.099, []),
    (0.15, ["trial 1: rewarded with rewardOfferedUl 2.0 but no RewardDelivered at its outcome (the nearest +150 ms from it)", UNCLAIMED.format(1005.65)]),
])
def test_a_reward_is_at_its_outcome_from_a_tick_before_to_the_board_s_answer(tmp_path, offset, problems):
    trials = _chain(1)
    assert summarise(_experiment(tmp_path, trials, [(trials[0]["outcomeTime"] + offset, 2.0)])).problems == problems


@pytest.mark.parametrize("columns", [("harpTime", "auditoryLevelDbfs"), ("trialNumber", "visualContrast")])
def test_stimulus_state_without_its_time_or_trial_number_is_a_problem(tmp_path, columns):
    trials = _chain(1)
    folder = _experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], outcome="stopped")
    _stimulus_state(folder, [[2, -40]], columns)
    assert summarise(folder).problems == ["WorkflowData_StimulusState lacks harpTime, trialNumber, or a stimulus column "
                                          "(auditoryLevelDbfs, visualContrast): the unfinished trial not looked for"]


def test_only_the_next_trial_s_rows_are_the_unfinished_trial_s(tmp_path):
    trials = _chain(1)
    end = trials[0]["outcomeTime"]
    folder = _experiment(tmp_path, trials, [(end, 2.0)], outcome="stopped")
    _stimulus_state(folder, [[end + 1.0, 2, 0, "NaN", 0], [end + 9.0, 3, 0, -40, 1]])  # trial 3's onset is no interval of trial 1's
    s = summarise(folder)
    assert s.unfinished == 2 and s.interval_seconds == []


def test_the_unfinished_trial_s_interval_runs_from_the_last_trial_s_end(tmp_path):
    trials = [{**t, "trialEndTime": t["outcomeTime"] + 0.5} for t in _chain(1)]  # the response window run in full
    end = trials[0]["trialEndTime"]
    folder = _experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)], outcome="stopped", columns=COLUMNS + ["trialEndTime"])
    _stimulus_state(folder, [[end + 2.5, 2, 0, -40, 1]])
    s = summarise(folder)
    assert s.unfinished == 2 and [round(x, 6) for x in s.interval_seconds] == [2.5]


def test_the_command_fails_when_any_folder_has_a_problem(tmp_path, monkeypatch, capsys):
    bad = _experiment(tmp_path / "bad", _chain(1), [])  # its reward missing
    good = _experiment(tmp_path / "good", _chain(1), [(_chain(1)[0]["outcomeTime"], 2.0)])
    monkeypatch.setattr(sys, "argv", ["summarise-experiment", str(bad), str(good)])
    with pytest.raises(SystemExit) as stop:
        trials_module.main()
    assert stop.value.code == 1 and "PROBLEM trial 1" in capsys.readouterr().out


def test_a_run_stopped_in_its_first_trial_reports_it_unfinished(tmp_path):
    # No trial finished: the trial after the last finished one is trial 1, and with no outcome before it there is no interval.
    folder = _experiment(tmp_path, [], [], outcome="stopped")
    _stimulus_state(folder, [[1001.0, 1, 0, "NaN", 0], [1002.5, 1, 0, -40, 1]])
    s = summarise(folder)
    assert (s.trials, s.unfinished, s.problems, s.interval_seconds) == (0, 1, [], [])
    assert trials_module.describe(s).splitlines()[0].endswith("stopped, 0 trials, 0 correct, and trial 1 unfinished at the stop")


def _trials_file(folder):
    return folder / "WorkflowData" / "WorkflowData_Trials_2026-11-14T01-00-00.csv"


@pytest.mark.parametrize("damage, cells", [
    (lambda line: line.split(",")[0], 1),
    (lambda line: ",".join(line.split(",")[:9]), 9),
    (lambda line: line + ",7,8", len(COLUMNS) + 2)])
def test_a_trial_row_that_does_not_fit_its_header_is_one_problem_and_the_rest_are_checked(tmp_path, damage, cells):
    # A short row crashed the summary (KeyError), and a long one was cut to the header without a word.
    trials = _chain(3)
    folder = _experiment(tmp_path, trials, [(t["outcomeTime"], 2.0) for t in trials if t["outcome"] == "correct"])
    log = _trials_file(folder)
    lines = log.read_text().splitlines()
    lines[2] = damage(lines[2])
    log.write_text("\n".join(lines) + "\n")
    s = summarise(folder)
    assert s.problems == [f"{log.name} line 3: {cells} cells, its header has {len(COLUMNS)}: not read"]
    assert s.trials == 2


def test_a_last_trial_row_that_does_not_fit_leaves_no_unfinished_trial_to_name(tmp_path):
    trials = _chain(2)
    folder = _experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)])
    log = _trials_file(folder)
    log.write_text("\n".join([*log.read_text().splitlines()[:2], "1,2"]) + "\n")
    _stimulus_state(folder, [(1001, 2, 0, -40, 0)])
    s = summarise(folder)
    assert s.unfinished is None and s.problems == [f"{log.name} line 3: 2 cells, its header has {len(COLUMNS)}: not read"]


def test_a_half_written_last_trial_row_is_a_note_not_read(tmp_path):
    trials = _chain(2)
    folder = _experiment(tmp_path, trials, [(trials[0]["outcomeTime"], 2.0)])
    log = _trials_file(folder)
    with open(log, "ab") as f:
        f.write(b"3,corr")
    s = summarise(folder)
    assert (s.trials, s.problems) == (2, [])
    assert s.notes == [f"{log.name}: its last line has no line end, a row a killed run left half-written: not read"]
