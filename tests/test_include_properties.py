"""Every property a lib workflow (an include, a test's workflow, the template's) sets on a CoenRigs include is one the
include exposes. Bonsai drops an IncludeWorkflow's unknown child, and a PropertyMapping onto a name the include does not
externalise, without a word: `<Extension>json</Extension>` on LogDataSchema and `<LogName>` on LogVideoFfmpeg each did
nothing until the audit of 23 Dec 2026 found them."""

import xml.etree.ElementTree as ET
from pathlib import Path

from coen_rigs.rigs import workflow_lint as lint

ROOT = Path(__file__).resolve().parents[1]
W = "{https://bonsai-rx.org/2018/workflow}"
XSI_TYPE = "{http://www.w3.org/2001/XMLSchema-instance}type"
# An IncludeWorkflow's own children that are not the include's properties.
OWN = {"Description"}


def exposed(path: Path) -> set[str]:
    """The names `path` externalises at its top level: each ExternalizedMapping property's DisplayName, else its Name."""
    nodes = ET.parse(path).getroot().find(f"{W}Workflow/{W}Nodes")
    assert nodes is not None, path
    return {p.get("DisplayName") or p.get("Name", "") for n in nodes if n.get(XSI_TYPE) == "ExternalizedMapping"
            for p in n.findall(f"{W}Property")}


def includes() -> dict[str, set[str]]:
    """Each shipped include by its IncludeWorkflow path (`CoenRigs.Logging:LogDataSchema.bonsai`), with what it exposes."""
    found: dict[str, set[str]] = {}
    for package in (ROOT / "src").glob("CoenRigs.*"):
        if package.name.endswith(".Tests") or package.name == "CoenRigs.Tests":
            continue
        for path in package.rglob("*.bonsai"):
            if {"obj", "bin"} & set(path.parts):
                continue
            found[f"{package.name}:{'.'.join(path.relative_to(package).parts)}"] = exposed(path)
    return found


def workflows() -> list[Path]:
    return [p for top in ("src", "template", "tests") for p in (ROOT / top).rglob("*.bonsai") if p.is_file() and not {"obj", "bin"} & set(p.parts)]


def problems(path: Path, known: dict[str, set[str]]) -> list[str]:
    """Each CoenRigs include `path` names that does not exist, and each property it sets on one (a child element, or a
    PropertyMapping or ExternalizedMapping wired into it) that the include does not expose."""
    found: list[str] = []
    where = path.relative_to(ROOT) if path.is_relative_to(ROOT) else path.name
    for workflow in ET.parse(path).getroot().iter(f"{W}Workflow"):
        holder = workflow.find(f"{W}Nodes")
        nodes = list(holder) if holder is not None else []
        targets: dict[int, str] = {}
        for index, node in enumerate(nodes):
            include = node.get("Path", "")
            if node.get(XSI_TYPE) != "IncludeWorkflow" or not include.startswith("CoenRigs."):
                continue
            if include not in known:
                found.append(f"{where}: includes {include}, which no package ships")
                continue
            targets[index] = include
            for prop in node:
                name = prop.tag.removeprefix(W)
                if name not in OWN and name not in known[include]:
                    found.append(f"{where}: sets <{name}> on {include}, which exposes {sorted(known[include])}")
        for edge in workflow.findall(f"{W}Edges/{W}Edge"):
            source, target = nodes[int(edge.get("From", ""))], int(edge.get("To", ""))
            if target not in targets:
                continue
            include = targets[target]
            if source.get(XSI_TYPE) == "PropertyMapping":
                names = [p.get("Name", "") for p in source.findall(f"{W}PropertyMappings/{W}Property")]
            elif source.get(XSI_TYPE) == "ExternalizedMapping":
                names = [p.get("Name", "") for p in source.findall(f"{W}Property")]
            else:
                continue
            for name in names:
                if name not in known[include]:
                    found.append(f"{where}: maps {name} onto {include}, which exposes {sorted(known[include])}")
    return found


def test_every_property_set_on_an_include_is_one_it_exposes():
    known = includes()
    files = workflows()
    assert len(known) > 80 and len(files) > len(known)
    found = [problem for path in files for problem in problems(path, known)]
    assert not found, "\n".join(found)


def test_a_property_the_include_does_not_expose_is_named(tmp_path: Path):
    known = {"CoenRigs.Logging:LogDataSchema.bonsai": {"Name"}}
    path = tmp_path / "stale.bonsai"
    path.write_text(
        '<WorkflowBuilder xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xmlns="https://bonsai-rx.org/2018/workflow">'
        '<Workflow><Nodes>'
        '<Expression xsi:type="PropertyMapping"><PropertyMappings><Property Name="Name" /><Property Name="Suffix" /></PropertyMappings></Expression>'
        '<Expression xsi:type="IncludeWorkflow" Path="CoenRigs.Logging:LogDataSchema.bonsai"><Name>Settings_Rig</Name><Extension>json</Extension></Expression>'
        '<Expression xsi:type="IncludeWorkflow" Path="CoenRigs.Logging:Gone.bonsai" />'
        '</Nodes><Edges><Edge From="0" To="1" Label="Source1" /></Edges></Workflow></WorkflowBuilder>', encoding="utf-8")
    assert problems(path, known) == [
        "stale.bonsai: sets <Extension> on CoenRigs.Logging:LogDataSchema.bonsai, which exposes ['Name']",
        "stale.bonsai: includes CoenRigs.Logging:Gone.bonsai, which no package ships",
        "stale.bonsai: maps Suffix onto CoenRigs.Logging:LogDataSchema.bonsai, which exposes ['Name']",
    ]


def test_every_harp_device_s_error_names_it():
    # The serial port's own error names no board, so each piece's Device feeds HarpDeviceErrors and nothing else.
    checked = []
    for path in sorted((ROOT / "src" / "CoenRigs.Devices").glob("*.bonsai")):
        if path.stem == "Hobgoblin":  # the reaction-time tutorial's one board
            continue
        workflow = ET.parse(path).getroot().find(f"{W}Workflow")
        assert workflow is not None
        nodes, edges = lint.nodes_and_edges(workflow)
        inner = [node.find(f"{W}Combinator") for node in nodes]
        kinds = [(node if held is None else held).get(XSI_TYPE, "") for node, held in zip(nodes, inner, strict=True)]
        for i, kind in enumerate(kinds):
            if kind.endswith(":Device"):
                checked.append(path.stem)
                assert [kinds[b] for a, b, _ in edges if a == i] == ["dev:HarpDeviceErrors"], f"{path.name} node {i}"
    assert sorted(checked) == ["BehaviorBoard", "ClockFromTimestampGenerator", "LickSpoutStage", "LickSpoutStage", "LicketySplit"]
