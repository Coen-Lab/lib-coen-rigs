"""coen_rigs.trial_log: the edges of reading and checking a trial log that a mutation run found untested."""

import json

import pytest

from coen_rigs import trial_log
from test_trial_log import COLUMNS, TABLE, TABLE_COLUMNS, TABLE_LOG, YAML_TEXT, manifest, table_run, write


def test_a_manifest_of_a_later_version_is_refused(tmp_path):
    # A version this does not know may have moved trial_columns or source.commit (records.md, rule 3).
    write(tmp_path, "manifest.json", json.dumps({"version": 7, "trial_columns": {"columns": COLUMNS}}))
    with pytest.raises(ValueError, match="manifest version 7 is not one this reads"):
        trial_log.columns(tmp_path)


def test_a_repo_without_the_file_is_no_columns(tmp_path):
    write(tmp_path / "ses" / "WorkflowData", "WorkflowData_Trials_2026-11-05T10-00-00.csv", "trialNumber\n1\n")
    (tmp_path / "repo").mkdir()
    with pytest.raises(ValueError, match="no trial columns"):
        trial_log.read(tmp_path / "ses", repo=tmp_path / "repo")


def test_a_commit_the_repo_cannot_show_falls_back_to_its_current_file(tmp_path):
    # A clone without the experiment's commit (or not a git clone at all) gives its current file, never no columns.
    write(tmp_path / "repo" / "schemas", "trial-columns.yml", YAML_TEXT)
    experiment = tmp_path / "ses"
    manifest(experiment, source={"commit": "0123456789abcdef0123456789abcdef01234567"})
    write(experiment / "WorkflowData", "WorkflowData_Trials_2026-11-05T10-00-00.csv", "trialNumber,trialType\n1,1\n")
    assert trial_log.read(experiment, repo=tmp_path / "repo") == [{"trialNumber": 1, "trialType": "Audio"}]


def test_an_empty_cell_is_none_in_every_type(tmp_path):
    manifest(tmp_path, trial_columns={"columns": COLUMNS})
    write(tmp_path / "WorkflowData", "WorkflowData_Trials_2026-11-05T10-00-00.csv",
          "Seconds,trialNumber,trialType,singleSpoutOffered,outcome\n,,,,\n")
    assert trial_log.read(tmp_path) == [{"Seconds": None, "trialNumber": None, "trialType": None, "singleSpoutOffered": None, "outcome": None}]


@pytest.mark.parametrize("cell", ["NaN", "nan"])
def test_an_int_cell_of_nan_is_none(tmp_path, cell):
    manifest(tmp_path, trial_columns={"columns": COLUMNS})
    write(tmp_path / "WorkflowData", "WorkflowData_Trials_2026-11-05T10-00-00.csv", f"trialNumber\n{cell}\n")
    assert trial_log.read(tmp_path) == [{"trialNumber": None}]


def test_a_bool_cell_is_read_whatever_its_case_and_spaces(tmp_path):
    manifest(tmp_path, trial_columns={"columns": COLUMNS})
    write(tmp_path / "WorkflowData", "WorkflowData_Trials_2026-11-05T10-00-00.csv", "singleSpoutOffered\ntrue\n False \n")
    assert trial_log.read(tmp_path) == [{"singleSpoutOffered": True}, {"singleSpoutOffered": False}]


def test_a_blank_line_is_no_row(tmp_path):
    manifest(tmp_path, trial_columns={"columns": COLUMNS})
    write(tmp_path / "WorkflowData", "WorkflowData_Trials_2026-11-05T10-00-00.csv", "trialNumber\n1\n\n2\n\n")
    assert trial_log.read(tmp_path) == [{"trialNumber": 1}, {"trialNumber": 2}]


def test_a_last_row_cut_inside_a_character_is_left_out(tmp_path):
    # A string column holds any text the workflow logs; a kill can cut the last row inside a character's bytes.
    manifest(tmp_path, trial_columns={"columns": COLUMNS})
    (tmp_path / "WorkflowData").mkdir()
    (tmp_path / "WorkflowData" / "WorkflowData_Trials_2026-11-05T10-00-00.csv").write_bytes(
        "trialNumber,outcome\n1,correct\n2,caf\u00e9".encode()[:-1])  # decoded before the cut, it raised UnicodeDecodeError
    assert trial_log.read(tmp_path) == [{"trialNumber": 1, "outcome": "correct"}]


def test_a_copy_off_by_half_a_percent_disagrees(tmp_path):
    # Numbers agree to 1e-6 relative: a float's rounding, never a value 0.5% off.
    log = [dict(row) for row in TABLE_LOG]
    log[1]["visualInitialContrast"] = "1.005"
    with pytest.raises(ValueError, match="trial 2: visualInitialContrast 1.005"):
        trial_log.check(table_run(tmp_path, log=log))
    log[1]["visualInitialContrast"] = "1.0000001"
    trial_log.check(table_run(tmp_path / "close", log=log))


def test_an_empty_cell_where_nan_is_due_is_not_nan(tmp_path):
    log = [dict(row) for row in TABLE_LOG]
    log[0]["visualAzimuthDeg"] = ""  # no value written is not the NaN nanWhen asks for
    with pytest.raises(ValueError, match="trial 1: visualAzimuthDeg None, not NaN where visualInitialContrast is 0"):
        trial_log.check(table_run(tmp_path, log=log))


def test_a_copy_of_a_path_only_some_combinations_hold_is_named(tmp_path):
    table = {"rows": [{**TABLE["rows"][0], "values": {**TABLE["rows"][0]["values"], "extra": 1}}] + TABLE["rows"][1:]}
    log = [{**row, "extraCopy": "1"} for row in TABLE_LOG]
    run = table_run(tmp_path, log=log, table=table)
    manifest(run, trial_columns={"columns": {**TABLE_COLUMNS, "extraCopy": {"type": "double", "copyOf": "extra"}}})
    with pytest.raises(ValueError, match="extraCopy: copyOf extra, a path in neither Settings_Task nor every combination"):
        trial_log.check(run)


def test_a_copy_column_missing_from_the_log_is_named(tmp_path):
    run = table_run(tmp_path)
    manifest(run, trial_columns={"columns": {**TABLE_COLUMNS, "rewardCopy": {"type": "double", "copyOf": "reward.sizeUl"}}})
    with pytest.raises(ValueError, match="rewardCopy: not in the log, though it copies reward.sizeUl"):
        trial_log.check(run)


def test_a_path_some_combinations_lack_is_refused_when_read(tmp_path):
    table = {"rows": [TABLE["rows"][0], {**TABLE["rows"][1], "values": {"contrasts": 1, "target": "left"}}, TABLE["rows"][2]]}
    run = table_run(tmp_path, table=table)
    manifest(run, trial_columns={"columns": {k: {"type": v["type"]} for k, v in TABLE_COLUMNS.items()}})
    with pytest.raises(ValueError, match="Settings_Combinations row 1 has no reward.sizeUl, which other rows have"):
        trial_log.read(run)


@pytest.mark.parametrize("row, cells", [("2", 1), ("2,correct,9", 3)])
def test_a_row_that_does_not_fit_its_header_is_refused_naming_its_line(tmp_path, row, cells):
    # Paired cell by cell, a short row lost its last columns and a long one its last cells, both without a word.
    manifest(tmp_path, trial_columns={"columns": COLUMNS})
    write(tmp_path / "WorkflowData", "WorkflowData_Trials_2026-11-05T10-00-00.csv", f"trialNumber,outcome\n1,correct\n\n{row}\n")
    with pytest.raises(ValueError, match=rf"WorkflowData_Trials_2026-11-05T10-00-00\.csv line 4: {cells} cells, its header has 2$"):
        trial_log.read(tmp_path)


def test_a_cell_is_read_whatever_character_it_holds(tmp_path):
    # The log is UTF-8, where str.splitlines also breaks a line at U+0085 and U+2028.
    manifest(tmp_path, trial_columns={"columns": COLUMNS})
    write(tmp_path / "WorkflowData", "WorkflowData_Trials_2026-11-05T10-00-00.csv", "trialNumber,outcome\n1,Zoë 5 µl\u2028x\n")
    assert trial_log.read(tmp_path) == [{"trialNumber": 1, "outcome": "Zoë 5 µl\u2028x"}]
