"""A task's own Python model run on its task values, for the experiment launcher to refuse a value as it
is typed rather than at Go: every rule the model holds (the timing between fields, each combination, between trials)
said once, in the task's Python, never copied into its schema.

A task names its parameters model in its pyproject.toml:

    [project.entry-points."coen_rigs.task"]
    parameters = "my_task.task:MyTaskParameters"

`python -m coen_rigs.trials.check_task <task file>` prints the file's problems (exit 1 on any). With no file it serves:
its first line says {"model": ...} (or {"error": ...} and it exits), then each stdin line {"taskParameters": {...}} gets
one stdout line {"problems": [...]}, [] when the values fit (a line may add "zapitBank", a ZapitDaq experiment's
Settings_ZapitBank_<DateTime>.json once built, for its longest ramp-down), so one process answers every check (importing a model
takes seconds, a check milliseconds)."""

import json
import re
import sys
from importlib.metadata import entry_points
from pathlib import Path

import yaml
from pydantic import BaseModel, ValidationError

from coen_rigs.components.zapit import RAMP_DOWN_CONTEXT, bank_ramp_down_seconds, max_ramp_down_seconds
from coen_rigs.opto import ZAPIT_MATLAB_RECORD, ZAPIT_MATLAB_RETIRED, OptoDevice

GROUP = "coen_rigs.task"


def model() -> type[BaseModel]:
    """The environment's task parameters model, by its GROUP entry point; LookupError for none or several."""
    found = list(entry_points(group=GROUP))
    if len(found) != 1:
        raise LookupError(f"{len(found)} {GROUP} entry points in this environment ({', '.join(e.value for e in found)}); a task names one")
    return found[0].load()


def optogenetics(parameters: dict) -> dict:
    """taskParameters.optogenetics, {} when absent or null; a TypeError naming the key and what it must be for any other
    value that is not a mapping, empty or not."""
    opto = parameters.get("optogenetics")
    if opto is None:
        return {}
    if not isinstance(opto, dict):
        raise TypeError(f"optogenetics: expected a mapping (device, zapitConditionsPath), got {type(opto).__name__} {opto!r}")
    return opto


def context(parameters: dict, bank: str | None = None) -> dict:
    """The validation context from files the task names, where they are (the rig): with optogenetics on, the largest
    ramp-down (RAMP_DOWN_CONTEXT) of the ZapitDaq experiment's bank when given, else of its Zapit conditions file. None
    readable: {}, and the workflow checks at Go. Optogenetics is on with optogenetics.device zapitBonsai."""
    opto = optogenetics(parameters)
    if opto.get("device") != OptoDevice.ZAPIT_BONSAI:
        return {}
    if bank:
        try:
            return {RAMP_DOWN_CONTEXT: bank_ramp_down_seconds(bank)} if Path(bank).is_file() else {}
        except (OSError, ValueError, KeyError, json.JSONDecodeError):
            return {}
    path = str(opto.get("zapitConditionsPath") or "")
    if not path or not Path(path).is_file():
        return {}
    try:
        return {RAMP_DOWN_CONTEXT: max_ramp_down_seconds(path)}
    except (OSError, ValueError, yaml.YAMLError):
        return {}


def problems(parameters_model: type[BaseModel], parameters: dict, bank: str | None = None) -> list[str]:
    """What the model refuses in a task's taskParameters, each in its words, its field's path before it when it has one.
    optogenetics.device zapitMatlab, MATLAB Zapit's record label, is refused alone, in so many words (ZAPIT_MATLAB_RETIRED),
    as is an optogenetics that is not a mapping."""
    try:
        opto = optogenetics(parameters)
    except TypeError as error:
        return [str(error)]
    if opto.get("device") == ZAPIT_MATLAB_RECORD:
        return [ZAPIT_MATLAB_RETIRED]
    try:
        parameters_model.model_validate(parameters, context=context(parameters, bank))
    except ValidationError as error:
        said = []
        for e in error.errors():
            where = ".".join(str(part) for part in e["loc"])
            message = _inner(e["msg"].removeprefix("Value error, "))
            said.append(f"{where}: {message}" if where else message)
        return said
    return []


INNER = re.compile(r"\n  (?:Value error, )?(.*?) \[type=")


def _inner(message: str) -> str:
    """A combination's refusal (conditioned_task: its condition, its values, then pydantic's whole error) as its condition
    and the model's own words."""
    inner = INNER.findall(message)
    return f"{message.split(' with {', 1)[0]}: {'; '.join(inner)}" if inner else message


def main() -> None:
    try:
        found = model()
    except Exception as error:  # the task's own module runs as it is imported, so anything: said, as the app discards stderr
        print(json.dumps({"error": f"{type(error).__name__}: {error}"}), flush=True)
        sys.exit(2)
    if len(sys.argv) > 1:
        said = problems(found, yaml.safe_load(Path(sys.argv[1]).read_text(encoding="utf-8"))["taskParameters"])
        print("\n".join(f"{sys.argv[1]}: {p}" for p in said) or "fits")
        sys.exit(1 if said else 0)
    print(json.dumps({"model": f"{found.__module__}:{found.__qualname__}"}), flush=True)
    for line in sys.stdin:
        request = json.loads(line)
        print(json.dumps({"problems": problems(found, request["taskParameters"], request.get("zapitBank"))}), flush=True)


if __name__ == "__main__":
    main()
