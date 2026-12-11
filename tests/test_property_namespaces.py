"""Every property element of a workflow element is in the XML namespace of the class that declares the property.

Bonsai's XmlSerializer writes a property in its declaring class's namespace (`clr-namespace:N;assembly=A`) and
silently skips one in any other, so `<core:Manual>` under `dev:PlanReward` leaves Manual at its default. A class
with no namespace of its own ([XmlType], or Bonsai's for an element type) takes the namespace of the class deriving
from it: Bonsai.IO.FileSink has none, so JsonWriter's Buffered is `<p1:Buffered>`, as Bonsai writes it, and
`<io:Buffered>` is skipped. Our classes are read from the C# sources (their namespace, base class and read/write
properties); a property inherited from a class outside this repo must be in one of the two tables below.
"""

import re
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import cast

ROOT = Path(__file__).resolve().parents[1]
XSI_TYPE = "{http://www.w3.org/2001/XMLSchema-instance}type"
WORKFLOW_NS = "https://bonsai-rx.org/2018/workflow"
HARP = "clr-namespace:Bonsai.Harp;assembly=Bonsai.Harp"

# Our classes that derive from a class outside this repo: the base, its [XmlType] namespace (None: it has none, so
# the deriving class's) and the properties it declares.
EXTERNAL_BASES: dict[str, tuple[str | None, set[str]]] = {
    "Bonsai.IO.CsvWriter": ("clr-namespace:Bonsai.IO;assembly=Bonsai.System",
                            {"Append", "FileName", "IncludeHeader", "Overwrite", "Selector", "Suffix"}),
    "FileSink": (None, {"Buffered", "FileName", "Overwrite", "Suffix"}),
    "Bonsai.Spinnaker.SpinnakerCapture": ("clr-namespace:Bonsai.Spinnaker;assembly=Bonsai.Spinnaker",
                                          {"ColorProcessing", "Index", "SerialNumber"}),
}

# Classes outside this repo whose base is in another namespace: each Harp device package's generated Device,
# CreateMessage and Parse derive from Bonsai.Harp's, which declares these properties. Only in a Harp device package's
# namespace (Harp.*, and Allen's Lickety Split): a Device elsewhere is not Harp's.
HARP_DEVICES = re.compile(r"Harp\.[\w.]+|AllenNeuralDynamics\.LicketySplit")
EXTERNAL_INHERITED = {
    "Device": (HARP, {"PortName", "OperationMode", "OperationLed", "DumpRegisters", "VisualIndicators",
                      "Heartbeat", "IgnoreErrors"}),
    "CreateMessage": (HARP, {"MessageType", "Payload"}),
    "Parse": (HARP, {"Register"}),
}

STRIP = re.compile(r'//[^\n]*|/\*.*?\*/|@"(?:[^"]|"")*"|\$?"(?:[^"\\\n]|\\.)*"|\'(?:[^\'\\\n]|\\.)+\'', re.S)
NAMESPACE = re.compile(r"\bnamespace\s+([\w.]+)")
CLASS = re.compile(r"\bclass\s+(\w+)(?:<[^>{]*>)?\s*(?::\s*([\w.]+))?[^{;]*\{")
PROPERTY = re.compile(r"\bpublic\s+(?:(?:new|override|virtual)\s+)*[\w.<>\[\],? ]+?\s+(\w+)\s*\{(?=[^{}]*\bget\b)(?![^{}]*\b(?:private|protected|internal)\s+set\b)[^{}]*\bset\b")


def class_body(text: str, start: int) -> str:
    """The class body opening at `start`, two levels deep: members and their accessor lists, no method bodies."""
    depth, out = 0, []
    for ch in text[start:]:
        if ch == "{":
            depth += 1
        if depth <= 2:
            out.append(ch)
        if ch == "}":
            depth -= 1
            if depth == 0:
                break
    return "".join(out)


Classes = dict[tuple[str, str], tuple[str, str | None, set[str]]]


def our_classes() -> Classes:
    """(CLR namespace, class name) -> (its XML namespace, base as written, read/write properties), every class in src."""
    classes: Classes = {}
    for path in (ROOT / "src").glob("CoenRigs.*/**/*.cs"):
        package = path.relative_to(ROOT / "src").parts[0]
        if {"obj", "bin"} & set(path.parts):
            continue
        text = STRIP.sub('""', path.read_text(encoding="utf-8-sig"))
        spaces = NAMESPACE.findall(text)
        if not spaces:
            continue
        for match in CLASS.finditer(text):
            body = class_body(text, match.end() - 1)
            properties = set(PROPERTY.findall(body))
            key = (spaces[0], match.group(1))
            _, base, known = classes.get(key, ("", None, set()))
            classes[key] = (f"clr-namespace:{spaces[0]};assembly={package}", base or match.group(2), known | properties)
    return classes


def declaring_namespace(namespace: str, name: str, prop: str, classes: Classes) -> str | None:
    """The XML namespace of the class declaring `prop` on our class `name` (or deriving from it, for a base with no
    namespace), walking its bases; None if none declares it."""
    while True:
        uri, base, properties = classes[(namespace, name)]
        if prop in properties:
            return uri
        if base is None:
            return None
        if base in EXTERNAL_BASES:
            base_uri, inherited = EXTERNAL_BASES[base]
            return (base_uri or uri) if prop in inherited else None
        candidates = [key for key in classes if key[1] == base.rsplit(".", 1)[-1]
                      and (("." not in base and key[0] == namespace) or f"{key[0]}.{key[1]}" == base)]
        if not candidates:
            return None
        namespace, name = candidates[0]


def workflow_files() -> list[Path]:
    files = []
    for top in ("src", "template", "tests", "examples"):
        for path in (ROOT / top).rglob("*"):
            if path.suffix in (".bonsai", ".xml") and not {"obj", "bin"} & set(path.parts):
                if path.suffix == ".bonsai" or ET.parse(path).getroot().tag.endswith("WorkflowBuilder"):
                    files.append(path)
    return files


def problems(path: Path, classes: Classes) -> list[str]:
    """Each property element of `path` outside its declaring class's namespace."""
    found: list[str] = []
    scopes: list[dict[str, str]] = [{}]
    pending: dict[str, str] = {}
    typed: dict[ET.Element, tuple[str, str]] = {}
    for event, item in ET.iterparse(path, events=("start-ns", "start", "end")):
        if event == "start-ns":
            prefix, uri = cast(tuple[str, str], item)
            pending[prefix] = uri
            continue
        if event == "start":
            scopes.append({**scopes[-1], **pending})
            pending = {}
            kind = item.get(XSI_TYPE)
            if kind and ":" in kind:
                prefix, name = kind.split(":", 1)
                typed[item] = (scopes[-1][prefix], name)
            continue
        scopes.pop()
        if item not in typed:
            continue
        uri, name = typed[item]
        clr = re.match(r"clr-namespace:([\w.]+);", uri)
        namespace = clr.group(1) if clr else ""
        ours = (namespace, name) in classes
        if namespace.startswith("CoenRigs.") and not ours:
            found.append(f"{path.relative_to(ROOT)}: no class {namespace}.{name} in src")
            continue
        for child in item:
            if not child.tag.startswith("{"):
                continue
            ns, prop = child.tag[1:].split("}")
            if ns == WORKFLOW_NS:
                continue
            if ours:
                want = declaring_namespace(namespace, name, prop, classes)
                if want is None:
                    found.append(f"{path.relative_to(ROOT)}: {name} has no property {prop}")
                elif ns != want:
                    found.append(f"{path.relative_to(ROOT)}: {name}.{prop} is in {ns}, not {want}")
            elif ns != uri:
                harp = HARP_DEVICES.fullmatch(namespace)
                base_uri, inherited = EXTERNAL_INHERITED.get(name, (None, set())) if harp else (None, set())
                if ns != base_uri or prop not in inherited:
                    found.append(f"{path.relative_to(ROOT)}: {name}.{prop} is in {ns}, not {uri}")
    return found


def test_property_elements_are_in_their_declaring_namespace():
    classes = our_classes()
    files = workflow_files()
    assert len(files) > 100
    found = [problem for path in files for problem in problems(path, classes)]
    assert not found, "\n".join(found)
