r"""The packages' layers. Each package sits on one layer and references only packages on lower ones; what it names
(an include path `Path="CoenRigs.X:Y.bonsai"`, an XML type `assembly=CoenRigs.X` in a workflow, template or C#
string, or in a C# string literal a type name `"CoenRigs.X.Type"`, a namespace `"clr-namespace:CoenRigs.X"` or an
assembly-qualified name `"Type, CoenRigs.X"`; any case) is itself or a package it references. A reference reached
through another package counts as declared, as NuGet installs it. A source file compiled into a project from
another folder (`<Compile Include="..\Other\File.cs">`) is checked against the project that compiles it. A test
project may reference any package, but names only what it references, not counting what it reaches through Tests (the
shared helpers), and references no other test project but Tests. No project takes one of ours as a NuGet package.

A subject or selector string is a dependency no reference shows: no workflow or template of a package that does not
depend on Trials names the trial loop's subjects (TRIAL_SUBJECTS). A package that lends its internals
(`InternalsVisibleTo`) lends them only to a project that depends on it. Only Zapit references a vendor driver's
wrapper (VENDOR), and only Zapit's dependants get it.

The Python package keeps its own order: a subpackage or top-level module imports only those on lower ranks, whatever
form the import takes (absolute, `from coen_rigs import x`, relative, inside a function).
"""

import ast
import re
from pathlib import Path

ROOT = Path(__file__).parents[1]
SRC = ROOT / "src"

# The one place the packages' name prefix is written.
PREFIX = "CoenRigs."

# Each package's layer and what belongs in it.
LAYERS: dict[str, tuple[int, str]] = {
    "Core": (0, "shared types, rig files, register maps, Harp clock and pulses, watchdogs"),
    "Rigs": (1, "the rig model generated from rig.yml's schema, and ReadLabRig, which reads rig.yml into it"),
    "Control": (2, "the controller: commands, state, teardown and exit"),
    "Video": (2, "camera recording"),
    "Audio": (2, "sound output, speakers and mixers"),
    "Vision": (2, "visual stimuli and displays"),
    "Streaming": (2, "data and video streaming"),
    "Records": (3, "experiment records: the manifest and Harp device records"),
    "Logging": (3, "log writers"),
    "Devices": (4, "one piece per device, balances, weighing and reward lines"),
    "Zapit": (5, "the Zapit scanner, its DAQ, and its camera with its rig.yml entry and frame rate"),
    "Trials": (5, "the trial loop, the lab task kit with the task-file block checks, and the opto task contract every opto system shares"),
    "LiveView": (5, "the live view"),
    "Opto": (6, "Zapit's adapter to the trial loop, and nothing device-neutral"),
    "Blocks": (6, "rig lists and experiment blocks built from several packages"),
}

NAME = re.escape(PREFIX) + r"([A-Za-z.]+)"
INCLUDE = re.compile(r'Path="' + NAME + r":", re.I)
ASSEMBLY = re.compile(r"assembly=" + NAME + r'(?=\\?"|;|\s|$)', re.I | re.M)
# A literal naming a package exactly: a namespace, or the assembly of an assembly-qualified type name.
EXACT_LITERAL = re.compile(r'"(?:clr-namespace:|[\w.+`\[\]]+,\s*)' + NAME + r"(?![A-Za-z.])", re.I)
LITERAL = re.compile(r'"' + re.escape(PREFIX) + r"([A-Za-z.]+)", re.I)
PROJECT_REFERENCE = re.compile(r'<ProjectReference Include="[^"]*?[\\/]' + re.escape(PREFIX) + r'([A-Za-z.]+)\.csproj"')
PACKAGE_REFERENCE = re.compile(r'<PackageReference Include="([^"]+)"')
COMPILE = re.compile(r'<Compile Include="([^"]+)"')


def projects() -> dict[str, str]:
    """Each project's csproj text, by its name without the prefix (packages, test projects and Tests)."""
    return {path.stem.removeprefix(PREFIX): path.read_text(encoding="utf-8-sig")
            for path in SRC.glob(PREFIX + "*/" + PREFIX + "*.csproj") if path.stem == path.parent.name}


def packages() -> dict[str, str]:
    """The packed projects: every project but the test projects and Tests."""
    return {name: text for name, text in projects().items() if not name.endswith(".Tests") and name != "Tests"}


def references(name: str, every: dict[str, str]) -> set[str]:
    return set(PROJECT_REFERENCE.findall(every[name]))


def closure(name: str, every: dict[str, str], through: bool = True) -> set[str]:
    """The projects `name` depends on, directly or through another (through Tests too, unless not `through`)."""
    found: set[str] = set()
    todo = [name]
    while todo:
        for reference in references(todo.pop(), every):
            if reference not in found:
                found.add(reference)
                if through or reference != "Tests":
                    todo.append(reference)
    return found


def named(text: str, names: set[str], literals: bool) -> set[str]:
    """The projects `text` names: the longest project name each use starts with (a namespace or type below it)."""
    found = set()
    exact = {use.lower() for use in INCLUDE.findall(text) + ASSEMBLY.findall(text)
             + (EXACT_LITERAL.findall(text) if literals else [])}
    # A literal names a type or namespace below a package; a bare package name (a source folder in a path) does not.
    for use in exact | ({use.lower() for use in LITERAL.findall(text)} if literals else set()):
        match = max((n for n in names if (use == n.lower() and use in exact) or use.startswith(n.lower() + ".")),
                    key=len, default=None)
        if match:
            found.add(match)
    return found


def compiled_in(name: str, every: dict[str, str]) -> list[Path]:
    """The source files project `name` compiles in from outside its own folder."""
    folder = SRC / (PREFIX + name)
    return [(folder / include.replace("\\", "/")).resolve() for include in COMPILE.findall(every[name])]


def undeclared(name: str, every: dict[str, str]) -> dict[str, list[str]]:
    """Each project `name`'s workflows, templates and C# name that it does not depend on, with the files that name it."""
    # What a test project names comes through its own references, not through the shared helpers' (Tests').
    allowed = closure(name, every, through=not name.endswith(".Tests")) | {name}
    found: dict[str, list[str]] = {}
    folder = SRC / (PREFIX + name)
    files = [(f, False) for f in sorted(folder.rglob("*.bonsai"))] + [(f, False) for f in sorted(folder.rglob("Templates/*.xml"))]
    files += [(f, True) for f in sorted(folder.rglob("*.cs"))] + [(f, True) for f in compiled_in(name, every)]
    for path, literals in files:
        if path.is_relative_to(folder) and {"bin", "obj"} & set(path.relative_to(folder).parts):
            continue
        for used in named(path.read_text(encoding="utf-8-sig"), set(every), literals) - allowed:
            found.setdefault(used, []).append(path.name)
    return found


def test_every_package_has_a_layer():
    names = set(packages())
    assert names == set(LAYERS), f"give each package a layer in LAYERS, and take gone ones off: missing {sorted(names - set(LAYERS))}, gone {sorted(set(LAYERS) - names)}"


def test_a_package_references_only_packages_on_lower_layers():
    every = packages()
    wrong = [f"  {PREFIX}{name} (layer {LAYERS[name][0]}) -> {PREFIX}{ref} (layer {LAYERS[ref][0]}): {PREFIX}{ref} is {LAYERS[ref][1]}; "
             f"move the piece that needs it up to layer {LAYERS[ref][0] + 1} or higher, or the code it needs down"
             for name in sorted(every) for ref in sorted(references(name, every)) if ref in LAYERS and LAYERS[ref][0] >= LAYERS[name][0]]
    assert not wrong, "a package references a package on its own layer or above:\n" + "\n".join(wrong)


def test_a_project_names_only_packages_it_depends_on():
    every = projects()
    wrong = []
    for name in sorted(every):
        for used, files in sorted(undeclared(name, every).items()):
            where = f"{PREFIX}{used} is layer {LAYERS[used][0]} ({LAYERS[used][1]})" if used in LAYERS else f"{PREFIX}{used} is a test project"
            wrong.append(f"  {PREFIX}{name} -> {PREFIX}{used} in {', '.join(sorted(set(files)))}: {where}; reference it if it is lower, else the piece belongs in a package above both")
    assert not wrong, "a project names a package it does not depend on:\n" + "\n".join(wrong)


def test_a_compiled_in_file_exists():
    every = projects()
    missing = [f"  {PREFIX}{name}: {path}" for name in sorted(every) for path in compiled_in(name, every) if not path.is_file()]
    assert not missing, "a <Compile Include> names no file:\n" + "\n".join(missing)


def test_a_test_project_references_no_other_test_project_but_tests():
    every = projects()
    wrong = [f"  {PREFIX}{name} -> {PREFIX}{ref}" for name in sorted(every) if name.endswith(".Tests")
             for ref in sorted(references(name, every)) if ref.endswith(".Tests")]
    assert not wrong, f"a test project references another test project; move what it shares into {PREFIX}Tests:\n" + "\n".join(wrong)


def test_no_project_takes_one_of_ours_as_a_package():
    wrong = [f"  {path.relative_to(ROOT).as_posix()}: {ref}" for path in sorted(SRC.rglob("*.csproj"))
             for ref in PACKAGE_REFERENCE.findall(path.read_text(encoding="utf-8-sig")) if ref.lower().startswith(PREFIX.lower())]
    assert not wrong, "reference our own packages as projects, not NuGet packages:\n" + "\n".join(wrong)


# The vendor drivers' wrappers (NI-DAQmx, Basler pylon), which a rig without those drivers cannot load, and the one
# package that may reference them. (Bonsai.Spinnaker is Video's, layer 2: every rig has it.)
VENDOR = {"Bonsai.DAQmx", "Bonsai.Pylon"}
VENDOR_PACKAGE = "Zapit"


def test_the_trial_loop_depends_on_no_opto_system():
    trials = closure("Trials", packages())
    assert not trials & {"Zapit", "Opto"}, f"{PREFIX}Trials depends on an opto system: {sorted(trials)}"


def test_only_zapit_and_its_dependants_get_a_vendor_driver():
    every = packages()
    direct = {name for name, text in every.items() if VENDOR & set(PACKAGE_REFERENCE.findall(text))}
    assert direct == {VENDOR_PACKAGE}, f"only {PREFIX}{VENDOR_PACKAGE} references {sorted(VENDOR)}: {sorted(direct)} do"
    reached = {name for name in every if VENDOR_PACKAGE in closure(name, every)}
    assert reached == {"Opto"}, (f"{PREFIX}{VENDOR_PACKAGE} brings the vendor drivers' wrappers to every package that depends on it; "
                                 f"only its trial-loop adapter may: {sorted(reached)} do")


# The subjects the trial loop's tasks publish (CoenRigs.Trials' rules, row and events), by the names every task gives them.
TRIAL_SUBJECTS = ("TrialRules", "TrialRow", "TrialEvents")
SUBJECT_OR_SELECTOR = re.compile(r"<(?:\w+:)?(?:Name|Selector)>([^<]*)</|\bSelector=\"([^\"]*)\"")


def trial_subjects_named(text: str) -> set[str]:
    """The trial subjects a workflow's or template's subject names and selector strings name."""
    strings = [a or b for a, b in SUBJECT_OR_SELECTOR.findall(text)]
    return {subject for subject in TRIAL_SUBJECTS if any(re.search(rf"\b{subject}\b", s) for s in strings)}


def test_no_workflow_below_the_trial_loop_names_its_subjects():
    assert trial_subjects_named("<Name>TrialRules</Name><Selector>TrialRow.Outcome</Selector>"
                                '<Property Name="X" Selector="TrialEvents" /><Name>TrialRows</Name>') == set(TRIAL_SUBJECTS)
    assert trial_subjects_named("<Description>TrialRules</Description><Name>ZapitTrialRow</Name>") == set()
    every = packages()
    wrong = []
    for name in sorted(every):
        if name == "Trials" or "Trials" in closure(name, every):
            continue
        folder = SRC / (PREFIX + name)
        for path in sorted([*folder.rglob("*.bonsai"), *folder.rglob("Templates/*.xml")]):
            if {"bin", "obj"} & set(path.relative_to(folder).parts):
                continue
            for subject in sorted(trial_subjects_named(path.read_text(encoding="utf-8-sig"))):
                wrong.append(f"  {PREFIX}{name} (layer {LAYERS[name][0]}): {path.name} names {subject}")
    assert not wrong, (f"a workflow names a trial subject in a package that does not depend on {PREFIX}Trials; it belongs in "
                       f"{PREFIX}Blocks or another package above {PREFIX}Trials:\n" + "\n".join(wrong))


INTERNALS_VISIBLE_TO = re.compile(r'InternalsVisibleTo(?:Attribute)?\s*(?:Include=|\()\s*"' + re.escape(PREFIX) + r'([A-Za-z.]+)"')


def test_internals_are_lent_only_to_a_project_that_depends_on_the_lender():
    assert INTERNALS_VISIBLE_TO.findall('<InternalsVisibleTo Include="' + PREFIX + 'A.Tests" />[assembly: InternalsVisibleTo("' + PREFIX + 'B")]') == ["A.Tests", "B"]
    every = projects()
    wrong = []
    for name in sorted(packages()):
        folder = SRC / (PREFIX + name)
        texts = [every[name], *(p.read_text(encoding="utf-8-sig") for p in sorted(folder.glob("Properties/*.cs")))]
        for friend in sorted({f for text in texts for f in INTERNALS_VISIBLE_TO.findall(text)}):
            if friend not in every:
                wrong.append(f"  {PREFIX}{name} lends its internals to {PREFIX}{friend}, which is no project")
            elif name not in closure(friend, every):
                wrong.append(f"  {PREFIX}{name} (layer {LAYERS[name][0]}) lends its internals to {PREFIX}{friend}, which does not depend on it")
    assert not wrong, "InternalsVisibleTo names a project that cannot use it:\n" + "\n".join(wrong)


# The Python units' ranks, a unit being a subpackage or a top-level module of coen_rigs: each imports only units on lower
# ranks. opto (a task file's optogenetics block and its Go rules) is below trials, whose conditioned task takes the block:
# the Python holds the opto task contract where the C# has it in Trials. The unranked subpackages (the code generators)
# may import any.
PYTHON_RANKS = {"core": 0, "chunks": 0, "devices": 1, "video": 1, "trial_log": 1, "components": 2, "rigs": 3, "zapit": 3, "vision": 3,
                "opto": 3, "trials": 4}
PYTHON_UNRANKED = {"_generators"}
PYTHON_PACKAGE = "coen_rigs"


def python_units() -> dict[str, list[Path]]:
    """Each unit's source files: a subpackage's, or a top-level module's one file (the package's own __init__ is none)."""
    package = SRC / PYTHON_PACKAGE
    units = {path.name: sorted(path.rglob("*.py")) for path in package.iterdir() if path.is_dir() and any(path.glob("*.py"))}
    units |= {path.stem: [path] for path in package.glob("*.py") if path.stem != "__init__"}
    return units


def python_imports(source: str, module: list[str]) -> set[str]:
    """The units of the package that `source` imports, anywhere in it; `module` is its own dotted name in parts (a
    package's __init__ as its last part), which a relative import is resolved against."""
    used = set()
    for node in ast.walk(ast.parse(source)):
        if isinstance(node, ast.Import):
            targets = [alias.name.split(".") for alias in node.names]
        elif isinstance(node, ast.ImportFrom):
            base = module[:len(module) - node.level] if node.level else []
            parts = base + (node.module.split(".") if node.module else [])
            # `from package import x` names its units as the imported names.
            targets = [parts + [alias.name] for alias in node.names] if parts == [PYTHON_PACKAGE] else [parts]
        else:
            continue
        used |= {target[1] for target in targets if len(target) > 1 and target[0] == PYTHON_PACKAGE}
    return used


def test_every_python_unit_has_a_rank():
    units = set(python_units())
    assert units == set(PYTHON_RANKS) | PYTHON_UNRANKED, (
        f"give each subpackage and top-level module a rank in PYTHON_RANKS (or list it in PYTHON_UNRANKED): missing "
        f"{sorted(units - set(PYTHON_RANKS) - PYTHON_UNRANKED)}, gone {sorted((set(PYTHON_RANKS) | PYTHON_UNRANKED) - units)}")


def test_the_python_import_check_sees_every_form():
    at = [PYTHON_PACKAGE, "trials", "trials"]
    assert python_imports("import coen_rigs.core.task\nfrom coen_rigs.video import video\n", at) == {"core", "video"}
    assert python_imports("from coen_rigs import chunks, trial_log\n", at) == {"chunks", "trial_log"}
    assert python_imports("from . import check_task\nfrom .conditioned_task import x\n", at) == {"trials"}
    assert python_imports("from .. import chunks\nfrom ..core.task import MUTE\n", at) == {"chunks", "core"}
    assert python_imports("def f():\n    from coen_rigs.zapit import bank\n", at) == {"zapit"}
    assert python_imports("import json\nfrom pathlib import Path\nimport coen_rigs\n", at) == set()


def test_a_python_unit_imports_only_lower_ranks():
    package = SRC / PYTHON_PACKAGE
    wrong = []
    for unit, files in sorted(python_units().items()):
        if unit in PYTHON_UNRANKED:
            continue
        rank = PYTHON_RANKS[unit]
        for path in files:
            module = [PYTHON_PACKAGE, *path.relative_to(package).with_suffix("").parts]
            for used in sorted(python_imports(path.read_text(encoding="utf-8"), module)):
                if used != unit and used in PYTHON_RANKS and PYTHON_RANKS[used] >= rank:
                    wrong.append(f"  coen_rigs.{unit} (rank {rank}) imports coen_rigs.{used} (rank {PYTHON_RANKS[used]}) in {path.relative_to(ROOT).as_posix()}")
    assert not wrong, "a unit imports one on its own rank or above:\n" + "\n".join(wrong)


def test_the_docs_layer_table_is_layers():
    text = (ROOT / "docs" / "articles" / "building-blocks.md").read_text(encoding="utf-8")
    rows = re.findall(r"^\| (\d) \| `" + re.escape(PREFIX) + r"(\w+)` \| (.+) \|$", text, re.M)
    assert {name: (int(layer), purpose) for layer, name, purpose in rows} == LAYERS, "copy LAYERS into building-blocks.md's table"
