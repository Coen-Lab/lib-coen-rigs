"""coen_rigs.trials.trials: each laser trial held to ZapitDaq's events, and a run that reads as empty."""

import csv
import re
from pathlib import Path

import pytest

from coen_rigs.opto import ZAPIT_MATLAB_RECORD
from coen_rigs.trials import trials as trials_module
from coen_rigs.trials.trials import summarise
from test_shared_trials import COLUMNS, TASK
from test_shared_trials import _chain, _experiment  # pyright: ignore[reportPrivateUsage]

OPTO = ["laserCondition", "laserPowerMw", "laserTriggerTime", "laserOn", "laserStarted"]
SAMPLES = 30000


def _zapit(kind, trial, on=True, power=1.25, generated=0):
    """A ZapitDaq event's Detail, as CoenRigs.Opto ZapitEventRow writes it."""
    return (f"{kind} trial {trial} condition 2 laserOn {on} powerMw {1.5 if on else 0} cappedPowerMw {power if on else 0} powerCapped {on} "
            f"armSeconds 0.0625 samples {generated}/{SAMPLES} streamed True minSamplesAhead -1 earlyStopAt -1 rampFrom -1 underflows 0 detail")


def _played(trial, on=True, end="Ended", generated=SAMPLES):
    return [_zapit("Armed", trial, on), _zapit("Started", trial, on, generated=40), _zapit(end, trial, on, generated=generated)]


def _run(tmp_path, events, n=3, off=(2,), change=None, columns=(*COLUMNS, *OPTO), outcome="completed", task=TASK):
    """A run of n trials, those in `off` laser-off controls, with these Zapit details; change: trial number to changed cells."""
    trials = _chain(n)
    for t in trials:
        on = t["trialNumber"] not in off
        t.update(laserCondition=2, laserPowerMw=1.25 if on else 0, laserTriggerTime=t["stimulusOnsetTime"] - 0.1, laserOn=on, laserStarted=True)
        t.update((change or {}).get(t["trialNumber"], {}))
    folder = _experiment(tmp_path, trials, [(t["outcomeTime"], 2.0) for t in trials if t["rewarded"]], outcome=outcome, columns=columns, task=task)
    with open(folder / "WorkflowData" / "WorkflowData_Events_2026-11-14T01-00-00.csv", "a", newline="") as f:
        csv.writer(f).writerows([1000.0, "Zapit", detail, 0] for detail in events)
    return folder


def _clean():
    return [_zapit("BankLoaded", 0, False), *_played(0), *_played(1), *_played(2, on=False), *_played(3, end="Stopped", generated=12000)]


def test_the_rows_here_are_zapit_event_rows():
    source = (Path(__file__).parents[2] / "src/CoenRigs.Opto/ZapitEventRow.cs").read_text(encoding="utf-8")
    written = re.search(r'"(\{0\} trial .*?)"', source)
    assert written
    assert written.group(1).split()[1::2] == _zapit("Armed", 1).split()[1::2]


def test_the_ends_are_zapit_daq_events():
    source = (Path(__file__).parents[2] / "src/CoenRigs.Zapit/ZapitDaqMessages.cs").read_text(encoding="utf-8")
    kinds = re.findall(r"^        (\w+),$", source, re.M)
    assert {"Armed", "Started", *trials_module.LASER_ENDS} <= set(kinds)


def test_laser_trials_that_played_are_clean(tmp_path):
    # Play Condition's trial 0 before Go, a laser-off trial and one stopped early by its outcome among them.
    s = summarise(_run(tmp_path, _clean()))
    assert (s.problems, s.notes) == ([], [])


def test_a_run_with_no_laser_reports_nothing(tmp_path):
    none = {n: {"laserTriggerTime": "NaN", "laserStarted": False, "laserCondition": 0} for n in (1, 2, 3)}
    s = summarise(_run(tmp_path, [], off=(1, 2, 3), change=none))
    assert (s.problems, s.notes) == ([], [])


def test_a_laser_trial_answered_before_its_trigger_is_clean(tmp_path):
    events = [*_played(1), *_played(2, on=False), _zapit("Armed", 3), _zapit("Stopped", 3)]
    assert summarise(_run(tmp_path, events, change={3: {"laserTriggerTime": "NaN", "laserPowerMw": 0, "laserStarted": False}})).problems == []


def test_a_lost_trigger_is_named_on_every_laser_trial(tmp_path):
    lost = {n: {"laserPowerMw": 0, "laserStarted": False} for n in (1, 2, 3)}
    events = [_zapit(kind, n, on=n != 2) for n in (1, 2, 3) for kind in ("Armed", "Stopped")]
    assert summarise(_run(tmp_path, events, change=lost)).problems == [
        f"trial {n}: its laser was triggered but never started (its Zapit rows: Armed, Stopped)" for n in (1, 3)]


@pytest.mark.parametrize("seconds, power, problems, notes", [
    (0.03, 1.25, [], ["trial 1: answered 0.030 s after its laser's trigger, before the laser started: its laserPowerMw is the power armed, none delivered"]),
    (0.03, 3, ["trial 1: laserPowerMw 3, but its Zapit rows (Armed, Stopped) say 1.25 mW was armed"], None),
    (0.06, 0, ["trial 1: its laser was triggered but never started (its Zapit rows: Armed, Stopped)"], [])])
def test_an_outcome_before_the_laser_could_start_is_one_note(tmp_path, seconds, power, problems, notes):
    # An outcome within 50 ms of the trigger logs the armed power before Started can come (TrialLoop), and ZapitDaq stops unplayed.
    trial = _chain(1)[0]
    trigger = trial["outcomeTime"] - seconds
    task = {**TASK, "optogenetics": {**TASK["optogenetics"], "laserToStimulusSeconds": trial["stimulusOnsetTime"] - trigger}}
    change = {1: {"laserTriggerTime": trigger, "laserStarted": False, "laserPowerMw": power, "trialStartTime": trial["stimulusOnsetTime"]}}
    s = summarise(_run(tmp_path, [_zapit("Armed", 1), _zapit("Stopped", 1)], n=1, change=change, task=task))
    assert s.problems == problems and notes in (None, s.notes)


def test_the_grace_is_zapit_daq_s():
    source = (Path(__file__).parents[2] / "src/CoenRigs.Opto/ZapitDaqOpto.cs").read_text(encoding="utf-8")
    grace = re.search(r"StartedGraceSeconds \{ get \{ return ([\d.]+); \} \}", source)
    assert grace and float(grace.group(1)) == trials_module.STARTED_GRACE_S


def test_power_logged_for_a_laser_that_never_started_is_named(tmp_path):
    events = [_zapit("Armed", 1), _zapit("Stopped", 1), *_played(2, on=False), *_played(3)]
    assert summarise(_run(tmp_path, events, change={1: {"laserStarted": False}})).problems == [
        "trial 1: its laser was triggered but never started (its Zapit rows: Armed, Stopped)",
        "trial 1: laserPowerMw 1.25, but its Zapit rows (Armed, Stopped) say 0 mW was delivered"]


@pytest.mark.parametrize("power", [0, 1.5, ""])
def test_a_logged_power_other_than_the_one_delivered_is_named(tmp_path, power):
    assert summarise(_run(tmp_path, _clean(), change={1: {"laserPowerMw": power}})).problems == [
        f"trial 1: laserPowerMw {power}, but its Zapit rows (Armed, Started, Ended) say 1.25 mW was delivered"]


@pytest.mark.parametrize("end", ["Underflowed", "Ended"])
def test_a_laser_cut_short_is_named_on_the_last_trial_too(tmp_path, end):
    events = [*_played(1, end=end, generated=9000), *_played(2, on=False), *_played(3, end=end, generated=100)]
    assert summarise(_run(tmp_path, events)).problems == [
        f"trial 1: its laser was cut short ({end} at sample 9000 of 30000)", f"trial 3: its laser was cut short ({end} at sample 100 of 30000)"]


def test_an_end_missing_or_zeroed_mid_run_is_a_problem_and_on_the_last_trial_a_note(tmp_path):
    missing = [*_played(1)[:2], *_played(2, on=False), *_played(3)[:2]]
    s = summarise(_run(tmp_path / "a", missing))
    assert s.problems == ["trial 1: its laser started but its end was never logged"]
    assert s.notes == ["trial 3: the run stopped with its laser still playing (its Zapit rows: Armed, Started)"]
    zeroed = [*_played(1, end="Zeroed"), *_played(2, on=False), *_played(3, end="Zeroed")]
    s = summarise(_run(tmp_path / "b", zeroed))
    assert s.problems == ["trial 1: its laser started but was zeroed mid-run"]
    assert s.notes == ["trial 3: the run stopped with its laser still playing (its Zapit rows: Armed, Started, Zeroed)"]


def test_an_end_missing_before_trials_with_no_zapit_rows_is_a_problem(tmp_path):
    s = summarise(_run(tmp_path, _played(1)[:2], off=(2, 3)))
    assert (s.problems, s.notes) == (["trial 1: its laser started but its end was never logged"], [])


def test_a_trial_started_twice_is_named(tmp_path):
    events = [*_played(1), *_played(1)[1:], *_played(2, on=False), *_played(3)]
    assert summarise(_run(tmp_path, events)).problems == [
        "trial 1: its Zapit rows are Armed, Started, Ended, Started, Ended, not one Armed, one Started and one end"]


def test_laser_events_of_no_laser_trial_are_named(tmp_path):
    # Trial 2's row is laser-off, trial 4 is the one the run stopped in, and trial 9 has no row.
    events = [*_played(1), *_played(2), *_played(3), *_played(4)[:2], *_played(9)]
    assert summarise(_run(tmp_path, events, outcome="stopped")).problems == [
        "trial 2: laserOn is False, but its Zapit rows (Armed, Started, Ended) have the laser on",
        "WorkflowData_Events: Zapit rows with the laser on for trial 9 (Armed, Started, Ended), which has no row in WorkflowData_Trials"]


def test_an_unreadable_trial_row_s_laser_is_not_called_unmatched(tmp_path):
    assert summarise(_run(tmp_path, _clean(), change={1: {"itiSeconds": ""}})).problems == [
        "row 1: itiSeconds '' not a number, so the trial is not checked"]


def test_a_log_without_the_laser_s_columns_but_with_laser_events_is_a_problem(tmp_path):
    assert summarise(_run(tmp_path, _clean(), columns=COLUMNS)).problems == [
        "WorkflowData_Trials has no laserOn, laserTriggerTime, laserPowerMw column: the laser's delivery not checked"]


def test_a_zapit_row_that_cannot_be_read_is_a_problem(tmp_path):
    assert summarise(_run(tmp_path, ["Armed trial", *_clean()])).problems == [
        "WorkflowData_Events: the Zapit row at harpTime 1000.0 cannot be read: 'Armed trial'"]


def test_the_free_text_of_a_zapit_row_is_not_read_as_its_fields(tmp_path):
    events = _clean()
    events[6] += " ZapitDaq's trial 4 failed at samples x/y"  # trial 1's Ended
    assert summarise(_run(tmp_path, events)).problems == []


def test_a_matlab_zapit_record_is_a_note(tmp_path):
    task = {**TASK, "optogenetics": {**TASK["optogenetics"], "device": ZAPIT_MATLAB_RECORD}}
    s = summarise(_run(tmp_path, [], change={n: {"laserStarted": ""} for n in (1, 3)}, task=task))
    assert s.problems == [] and ["not checked" in n for n in s.notes] == [True]


@pytest.mark.parametrize("file, said", [(True, "WorkflowData_Trials has no rows"), (False, "there is no WorkflowData/WorkflowData_Trials_<time>.csv")])
def test_a_completed_run_with_no_trials_is_a_problem_and_a_stopped_one_is_not(tmp_path, file, said):
    for outcome, problems in (("completed", [f"the run completed, but {said}"]), ("stopped", [])):
        folder = _experiment(tmp_path / outcome, [], [], outcome=outcome)
        if not file:
            next((folder / "WorkflowData").glob("WorkflowData_Trials_*")).unlink()
        assert summarise(folder).problems == problems


def test_a_folder_that_cannot_be_read_is_a_problem_and_the_next_is_still_summarised(tmp_path, monkeypatch, capsys):
    bad, good = (_experiment(tmp_path / name, [], [], outcome="stopped") for name in ("bad", "good"))
    real = trials_module.summarise

    def refuse(folder, videos=False):
        if folder == bad:
            raise PermissionError(13, "Access is denied", str(folder))
        return real(folder, videos)

    monkeypatch.setattr(trials_module, "summarise", refuse)
    monkeypatch.setattr("sys.argv", ["summarise-experiment", str(bad), str(good)])
    with pytest.raises(SystemExit) as ended:
        trials_module.main()
    said = capsys.readouterr().out
    assert ended.value.code == 1 and said.count("PROBLEM") == 1
    assert f"PROBLEM {bad} cannot be read: [Errno 13] Access is denied" in said and ": stopped, 0 trials" in said


def test_a_manifest_or_folder_that_cannot_be_read_is_an_error_not_an_empty_run(tmp_path, monkeypatch):
    folder = _experiment(tmp_path, [], [])
    for refused, method in (("manifest.json", "read_text"), ("WorkflowData", "iterdir")):
        real = getattr(Path, method)

        def refuse(self, *args, real=real, refused=refused, **kwargs):
            if self.name == refused:
                raise PermissionError(13, "Access is denied", str(self))
            return real(self, *args, **kwargs)

        with monkeypatch.context() as patched:
            patched.setattr(Path, method, refuse)
            with pytest.raises(PermissionError):
                summarise(folder)
