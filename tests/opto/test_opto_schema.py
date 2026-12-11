"""The optogenetics block's JSON schema as its two readers take it: Bonsai.Sgen, whose C# must compile, and the launching
app, which closes every object that lists properties (additionalProperties false) before it validates a task file."""

import json
import os
import re
import shutil
import subprocess
from pathlib import Path
from typing import Any, Literal

import jsonschema
import pydantic
import pytest
from pydantic import Field

from coen_rigs.core.task import Iti, Task, TaskParameters
from coen_rigs.opto import Optogenetics

ROOT = Path(__file__).parents[2]


class OptoParameters(TaskParameters):
    trial_structure: Iti = Field(description="Timing")
    optogenetics: Optogenetics = Field(description="Optogenetics")


class OptoLogic(Task):
    name: Literal["OptoSchemaTask"] = Field(default="OptoSchemaTask", frozen=True)
    task_parameters: OptoParameters  # pyright: ignore[reportIncompatibleVariableOverride]


def schema() -> dict:
    # As coen_rigs.trials.conditioned_task.regenerate exports a task's schema for Bonsai.Sgen.
    return pydantic.RootModel[OptoLogic].model_json_schema(by_alias=True, mode="serialization", union_format="primitive_type_array")


def closed(node: Any) -> Any:
    """The schema as the launching app closes it: every object that lists properties takes no other key, unless it says so."""
    if isinstance(node, dict):
        out = {key: closed(value) for key, value in node.items()}
        if "properties" in out and "additionalProperties" not in out:
            out["additionalProperties"] = False
        return out
    if isinstance(node, list):
        return [closed(item) for item in node]
    return node


BLOCK = {"device": "none", "zapitConditionsPath": "", "laserPowerMw": [None], "laserOnProbability": [0.5], "laserToStimulusSeconds": [0.1],
         "trialsBeforeLaser": [20], "laserEnd": "duration", "laserDurationSeconds": [2.5]}


def task_file(**block) -> dict:
    return {"name": "OptoSchemaTask", "taskParameters": {"rngSeed": None, "trialStructure": {"itiMinSeconds": [2.5], "itiMaxSeconds": [3.0]},
                                                         "optogenetics": {**BLOCK, **block}}}


@pytest.mark.parametrize("block", [{}, {"device": "zapitBonsai", "zapitConditionsPath": "c.yml", "laserPowerMw": [3.0, 5.0]},
                                   {"device": "zapitBonsai", "zapitConditionsPath": "c.yml", "laserPowerMw": [3.0], "laserEnd": "outcome", "laserDurationSeconds": [None]}])
def test_a_shipped_block_passes_the_launcher_s_closed_schema(block):
    validator = jsonschema.Draft202012Validator(closed(schema()))
    assert [e.message for e in validator.iter_errors(task_file(**block))] == []
    OptoLogic.model_validate(task_file(**block))


def test_the_closed_schema_refuses_a_device_without_a_power_and_an_old_key():
    validator = jsonschema.Draft202012Validator(closed(schema()))
    assert list(validator.iter_errors(task_file(device="zapitBonsai", zapitConditionsPath="c.yml")))
    assert list(validator.iter_errors(task_file(device="zapitBonsai", zapitConditionsPath="", laserPowerMw=[3.0])))
    assert list(validator.iter_errors(task_file(device="zapitBonsai", zapitConditionsPath="c.yml", laserPowerMw=3.0)))  # a list
    assert list(validator.iter_errors(task_file(laserOnProbability=[])))  # at least one entry
    assert list(validator.iter_errors(task_file(zapitBonsai=False)))


@pytest.mark.skipif(shutil.which("dotnet") is None, reason="needs dotnet and the repository's bonsai.sgen tool")
def test_bonsai_sgen_s_csharp_of_the_block_compiles(tmp_path):
    file = tmp_path / "opto_schema_task.json"
    file.write_text(json.dumps(schema(), indent=2), encoding="utf-8")
    out = tmp_path / "Extensions"
    out.mkdir()
    sgen = subprocess.run(["dotnet", "bonsai.sgen", str(file), "--output", str(out), "--serializer", "json", "--serializer", "yaml"], cwd=ROOT,
                          capture_output=True, text=True)
    # CI restores the tool before the tests (CoenRigs.yml), so there a missing tool fails rather than skips.
    if sgen.returncode != 0 and "dotnet tool restore" in sgen.stdout + sgen.stderr and not os.environ.get("CI"):
        pytest.skip("bonsai.sgen is not restored: run dotnet tool restore")
    assert sgen.returncode == 0, (sgen.stdout + sgen.stderr)[-3000:]
    generated = "".join(f.read_text(encoding="utf-8") for f in out.glob("*.cs"))
    assert re.search(r"class Optogenetics\b", generated) and ": @object" not in generated
    props = (ROOT / "src" / "Directory.Packages.props").read_text(encoding="utf-8-sig")

    def version(package: str) -> str:
        found = re.search(rf'<PackageVersion Include="{re.escape(package)}" Version="([^"]+)"', props)
        assert found, package
        return found.group(1)

    references = "".join(f'<PackageReference Include="{p}" Version="{version(p)}" />' for p in ("Bonsai.Core", "Newtonsoft.Json", "YamlDotNet"))
    (out / "Check.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net472</TargetFramework><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>'
        f'<ImportDirectoryBuildProps>false</ImportDirectoryBuildProps></PropertyGroup><ItemGroup>{references}</ItemGroup></Project>', encoding="utf-8")
    built = subprocess.run(["dotnet", "build", str(out / "Check.csproj"), "-nologo", "-v", "q"], cwd=tmp_path, capture_output=True, text=True)
    assert built.returncode == 0, built.stdout[-3000:]
