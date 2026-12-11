r"""The packages' layers. Each package sits on one layer and references only packages on lower ones; what it names
(an include path `Path="CoenRigs.X:Y.bonsai"`, an XML type `assembly=CoenRigs.X` in a workflow, template or C#
string, or in a C# string literal a type name `"CoenRigs.X.Type"`, a namespace `"clr-namespace:CoenRigs.X"` or an
assembly-qualified name `"Type, CoenRigs.X"`; any case) is itself or a package it references. A reference reached
through another package counts as declared, as NuGet installs it. A source file compiled into a project from
another folder (`<Compile Include="..\Other\File.cs">`) is checked against the project that compiles it. A test
project may reference any package, but names only what it references, not counting what it reaches through Tests (the
shared helpers), and references no other test project but Tests. No project takes one of ours as a NuGet package.

The Python package keeps its own order: a subpackage imports only subpackages on lower ranks.
"""

import re
from pathlib import Path

ROOT = Path(__file__).parents[1]
SRC = ROOT / "src"

# The one place the packages' name prefix is written.
PREFIX = "CoenRigs."

# Each package's layer and what belongs in it.
LAYERS: dict[str, tuple[int, str]] = {
    "Core": (0, "shared types, rig files, register maps, Harp clock and pulses, watchdogs"),
    "Control": (1, "the controller: commands, state, teardown and exit"),
    "Video": (1, "camera recording"),
    "Audio": (1, "sound output, speakers and mixers"),
    "Vision": (1, "visual stimuli and displays"),
    "Streaming": (1, "data and video streaming"),
    "Records": (2, "experiment records: the manifest and Harp device records"),
    "Logging": (2, "log writers"),
    "Devices": (3, "one piece per device, the generated rig model, balances, weighing and reward lines"),
    "Zapit": (4, "the Zapit scanner, its DAQ, and its camera with its rig.yml entry and frame rate"),
    "Trials": (4, "the trial loop, the lab task kit with the task-file block checks, and the opto task contract every opto system shares"),
    "LiveView": (4, "the live view"),
    "Opto": (5, "Zapit's adapter to the trial loop, and nothing device-neutral"),
    "Blocks": (5, "rig lists and experiment blocks built from several packages"),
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


def test_the_trial_loop_depends_on_no_opto_system_and_no_driver_on_the_loop():
    every = packages()
    trials = closure("Trials", every)
    assert not trials & {"Zapit", "Opto"}, f"{PREFIX}Trials depends on an opto system: {sorted(trials)}"
    vendor = {"Bonsai.DAQmx", "Bonsai.Pylon"}
    for name in trials | {"Trials"}:
        assert not vendor & set(PACKAGE_REFERENCE.findall(every[name])), f"{PREFIX}Trials gets a vendor wrapper through {name}"


# The Python subpackages' ranks: each imports only subpackages on lower ranks. Top-level modules and the unranked
# subpackages (the code generators) may import any.
PYTHON_RANKS = {"core": 0, "devices": 1, "video": 1, "components": 2, "rigs": 3, "zapit": 3, "vision": 3}
PYTHON_UNRANKED = {"_generators"}
PYTHON_IMPORT = re.compile(r"^\s*(?:from|import)\s+coen_rigs\.([a-z_]+)", re.M)


def test_every_python_subpackage_has_a_rank():
    package = SRC / "coen_rigs"
    subs = {path.parent.name for path in package.glob("*/*.py")}
    assert subs == set(PYTHON_RANKS) | PYTHON_UNRANKED, (
        f"give each subpackage a rank in PYTHON_RANKS (or list it in PYTHON_UNRANKED): missing "
        f"{sorted(subs - set(PYTHON_RANKS) - PYTHON_UNRANKED)}, gone {sorted(set(PYTHON_RANKS) | PYTHON_UNRANKED - subs)}")


def test_a_python_subpackage_imports_only_lower_ranks():
    package = SRC / "coen_rigs"
    wrong = []
    for sub, rank in sorted(PYTHON_RANKS.items()):
        for path in sorted((package / sub).rglob("*.py")):
            for used in sorted(set(PYTHON_IMPORT.findall(path.read_text(encoding="utf-8")))):
                if used != sub and used in PYTHON_RANKS and PYTHON_RANKS[used] >= rank:
                    wrong.append(f"  coen_rigs.{sub} (rank {rank}) imports coen_rigs.{used} (rank {PYTHON_RANKS[used]}) in {path.relative_to(ROOT).as_posix()}")
    assert not wrong, "a subpackage imports one on its own rank or above:\n" + "\n".join(wrong)


def test_the_docs_layer_table_is_layers():
    text = (ROOT / "docs" / "articles" / "building-blocks.md").read_text(encoding="utf-8")
    rows = re.findall(r"^\| (\d) \| `" + re.escape(PREFIX) + r"(\w+)` \| (.+) \|$", text, re.M)
    assert {name: (int(layer), purpose) for layer, name, purpose in rows} == LAYERS, "copy LAYERS into building-blocks.md's table"
