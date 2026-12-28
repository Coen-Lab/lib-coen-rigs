"""coen_rigs.trials.check_task: the edges of finding the task model that a mutation run found untested."""

import json
from types import SimpleNamespace

import pytest

from coen_rigs.trials import check_task


def test_several_task_models_in_one_environment_are_refused(monkeypatch):
    found = [SimpleNamespace(value=f"task_{n}:Parameters", load=lambda: dict) for n in (1, 2)]
    monkeypatch.setattr(check_task, "entry_points", lambda group: found)
    with pytest.raises(LookupError, match="2 coen_rigs.task entry points .*task_1:Parameters, task_2:Parameters"):
        check_task.model()
    monkeypatch.setattr(check_task, "entry_points", lambda group: found[:1])
    assert check_task.model() is dict


def test_any_failure_to_load_the_model_is_answered_not_a_traceback(monkeypatch, capsys):
    # A renamed class raises AttributeError from the entry point; the app reads stdout alone.
    def load():
        raise AttributeError("module 'my_task.task' has no attribute 'Old'")
    monkeypatch.setattr(check_task, "entry_points", lambda group: [SimpleNamespace(value="my_task.task:Old", load=load)])
    with pytest.raises(SystemExit) as stopped:
        check_task.main()
    assert stopped.value.code == 2
    assert json.loads(capsys.readouterr().out) == {"error": "AttributeError: module 'my_task.task' has no attribute 'Old'"}
