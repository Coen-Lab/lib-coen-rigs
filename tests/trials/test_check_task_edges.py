"""coen_rigs.trials.check_task: the edges of finding the task model that a mutation run found untested."""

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
