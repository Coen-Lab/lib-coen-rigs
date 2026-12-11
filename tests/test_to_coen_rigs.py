"""scripts/to-coen-rigs.json, the moved pieces the workflow update's -ToCoenRigs restructure reads: each entry is a real move to
something that exists, and, while fromCommit is in the clone's history, every include, public type, Python module and
package of lib-open-rigs at that commit lands somewhere through the table or the token rewrite, or is listed as gone. A
small consumer of the table (rewrite) shows it carries the protected text, the split namespace, per-type moves, both
Python import forms, workflow_lint's prefixes and the prose rule."""

import json
import re
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).parents[1]
SRC = ROOT / "src"
TABLE = json.loads((ROOT / "scripts" / "to-coen-rigs.json").read_text(encoding="utf-8"))
TYPE = re.compile(r"^\s*(?:\[[^\]]*\]\s*)*public\s+(?:(?:static|sealed|abstract|partial|readonly|unsafe|new)\s+)*"
                  r"(?:class|struct|enum|interface|record|delegate\s+\S+)\s+(\w+)", re.M)
NAMESPACE = re.compile(r"^\s*namespace\s+([\w.]+)", re.M)


def tokens(text: str) -> str:
    for old, new in TABLE["tokens"]:
        text = text.replace(old, new)
    return text


def include_file(path: str) -> Path:
    package, resource = path.split(":")
    return SRC / package / resource.replace(".", "/", resource.count(".") - 1)


def public_types(files: dict[str, str]) -> set[str]:
    """'Namespace.Type, Assembly' for each public type in the C# sources given (path to text), outside test projects."""
    found = set()
    for path, text in files.items():
        parts = path.split("/")
        if not path.endswith(".cs") or len(parts) < 3 or "Tests" in parts[1] or {"bin", "obj"} & set(parts):
            continue
        namespaces = [(m.start(), m[1]) for m in NAMESPACE.finditer(text)]
        for declared in TYPE.finditer(text):
            # A file may hold more than one namespace: a type is in the last one opened before it.
            namespace = next((name for at, name in reversed(namespaces) if at < declared.start()), "")
            found.add(f"{namespace}.{declared[1]}, {parts[1]}")
    return found


def current_types() -> set[str]:
    return public_types({p.relative_to(ROOT).as_posix(): p.read_text(encoding="utf-8-sig") for p in SRC.glob("CoenRigs.*/**/*.cs")})


def test_each_include_entry_is_a_move_to_a_piece_that_exists():
    for old, new in TABLE["includes"].items():
        assert include_file(new).is_file(), f"{new} does not exist"
        assert not include_file(tokens(old)).is_file(), f"{old} is still at {tokens(old)}: not a move"


def test_each_type_and_namespace_entry_is_a_move_to_one_that_exists():
    now = current_types()
    for old, new in TABLE["types"].items():
        assert new in now, f"{new} does not exist"
        assert tokens(old) not in now, f"{old} is still {tokens(old)}: not a move"
    namespaces = {f"{name.rsplit('.', 1)[0]}, {assembly}" for name, assembly in (t.split(", ") for t in now)}
    for old, new in TABLE["namespaces"].items():
        assert new in namespaces and tokens(old) not in namespaces, (old, new)


def test_each_package_python_and_gone_entry_names_what_is_and_is_not_there():
    packed = {p.parent.name for p in SRC.glob("CoenRigs.*/CoenRigs.*.csproj") if not p.parent.name.endswith("Tests")}
    for old, new in TABLE["packages"].items():
        assert set(new) <= packed and tokens(old) not in packed, (old, new)
    for old, new in TABLE["python"].items():
        assert (SRC / (new.replace(".", "/") + ".py")).is_file() and not (SRC / (tokens(old).replace(".", "/") + ".py")).is_file()
    now = current_types()
    for old in TABLE["gone"]:
        assert tokens(old) not in now and not (SRC / (tokens(old).replace(".", "/") + ".py")).exists(), old


def at_from_commit() -> dict[str, str]:
    """Every file under src at fromCommit, path to text; skips when the commit is not in this clone (a shallow CI checkout)."""
    commit = TABLE["fromCommit"]
    if subprocess.run(["git", "-C", str(ROOT), "cat-file", "-e", commit + "^{commit}"], capture_output=True).returncode:
        pytest.skip(f"{commit} is not in this clone")
    names = subprocess.run(["git", "-C", str(ROOT), "ls-tree", "-r", "--name-only", commit, "src"], capture_output=True, text=True,
                           check=True).stdout.split()
    names = [n for n in names if n.endswith((".cs", ".bonsai", ".py", ".csproj"))]
    batch = subprocess.run(["git", "-C", str(ROOT), "cat-file", "--batch"], input="".join(f"{commit}:{n}\n" for n in names).encode(),
                           capture_output=True, check=True).stdout
    files, at = {}, 0
    for name in names:
        header_end = batch.index(b"\n", at)
        size = int(batch[at:header_end].split()[2])
        files[name] = batch[header_end + 1:header_end + 1 + size].decode("utf-8-sig", errors="replace")
        at = header_end + 1 + size + 1
    return files


def test_every_include_type_module_and_package_at_the_from_commit_lands_somewhere():
    old = at_from_commit()
    lost = []
    for path in old:
        parts = path.split("/")
        if path.endswith(".bonsai") and parts[1].startswith("OpenRigs.") and "Tests" not in parts[1]:
            include = f"{parts[1]}:{'.'.join(parts[2:])}"
            if not include_file(TABLE["includes"].get(include, tokens(include))).is_file():
                lost.append(include)
    now = current_types()
    namespaces = {o: n.split(", ") for o, n in TABLE["namespaces"].items()}  # 'Namespace, Assembly' to [namespace, assembly]
    for t in public_types({p: text for p, text in old.items() if p.split("/")[1].startswith("OpenRigs.")}):
        name, assembly = t.split(", ")
        namespace, type_name = name.rsplit(".", 1)
        to = namespaces.get(f"{namespace}, {assembly}")
        moved = TABLE["types"].get(t) or (f"{to[0]}.{type_name}, {to[1]}" if to else tokens(t))
        if moved not in now and t not in TABLE["gone"]:
            lost.append(t)
    for path in old:
        if path.startswith("src/open_rigs/") and path.endswith(".py"):
            module = path.removeprefix("src/").removesuffix(".py").replace("/", ".")
            new = TABLE["python"].get(module, tokens(module))
            if not (SRC / (new.replace(".", "/") + ".py")).is_file() and module not in TABLE["gone"]:
                lost.append(module)
    packed = {p.parent.name for p in SRC.glob("CoenRigs.*/CoenRigs.*.csproj")}
    for path in old:
        parts = path.split("/")
        if path.endswith(".csproj") and parts[1].startswith("OpenRigs.") and not parts[1].endswith("Tests"):
            if not set(TABLE["packages"].get(parts[1], [tokens(parts[1])])) <= packed:
                lost.append(parts[1])
    assert not lost, f"at {TABLE['fromCommit'][:7]} but nowhere now, nor in scripts/to-coen-rigs.json: {lost}"


# A consumer of the table, as small as it can be: the remaps, then the tokens, from the table alone. The tests below run
# text through it to show the table carries what workflows/to-coen-rigs.ps1 needs.
OLD = re.compile(r"(?i)openrigs|open_rigs|open-rigs")
DECLARATION = re.compile(r'xmlns:(\w+)="clr-namespace:([^;"]+);assembly=([^"]+)"')


def split_type(name: str) -> tuple[str, str, str]:
    full, assembly = name.split(", ")
    namespace, type_name = full.rsplit(".", 1)
    return namespace, type_name, assembly


def current_namespaces() -> set[str]:
    return {name.rsplit(".", 1)[0] for name, _ in (t.split(", ") for t in current_types())}


def is_prose(path: str) -> bool:
    return re.search(TABLE["prose"]["files"], path) is not None


def token_rewrite(text: str, prose: bool) -> str:
    def cased(new: str):
        return lambda m: (new if m[0] in (new, old) else new.upper() if m[0].isupper() else new.lower() if m[0].islower()
                          else new[0].upper() + new[1:].lower())
    for old, new in TABLE["tokens"]:
        if prose and old not in TABLE["prose"]["always"]:
            if old not in TABLE["prose"]["dottedOnly"]:
                continue
            text = re.sub(re.escape(old) + r"(?=\.\w)", cased(new), text, flags=re.I)
        else:
            text = re.sub(re.escape(old), cased(new), text, flags=re.I)
    return text


def move_bonsai_types(text: str) -> str:
    """Each xsi:type of a moved type takes a prefix bound to its new namespace (declared when missing); others stay."""
    for old, new in TABLE["types"].items():
        old_ns, old_type, old_asm = split_type(old)
        new_ns, new_type, new_asm = split_type(new)
        for prefix in [p for p, ns, asm in DECLARATION.findall(text) if (ns, asm) == (old_ns, old_asm)]:
            if f'xsi:type="{prefix}:{old_type}"' not in text:
                continue
            bound = [p for p, ns, asm in DECLARATION.findall(text) if (ns, asm) == (new_ns, new_asm)]
            to = bound[0] if bound else new_ns.split(".")[-1].lower() + "2"
            if not bound:
                text = text.replace("<WorkflowBuilder ", f'<WorkflowBuilder xmlns:{to}="clr-namespace:{new_ns};assembly={new_asm}" ', 1)
            text = text.replace(f'xsi:type="{prefix}:{old_type}"', f'xsi:type="{to}:{new_type}"')
    return text


def move_csharp_usings(text: str) -> str:
    """A using of a namespace whose types moved gains each new namespace of the moved types the file names; it stays
    only when its namespace still exists. A using of a namespace that moved whole is left for the namespaces' rewrite."""
    whole = {old.split(", ")[0] for old in TABLE["namespaces"]}
    moved: dict[str, list[tuple[str, str]]] = {}
    for old, new in TABLE["types"].items():
        moved.setdefault(split_type(old)[0], []).append((split_type(old)[1], split_type(new)[0]))
    for namespace, types in moved.items():
        using = re.search(rf"(?m)^using {re.escape(namespace)};\n", text)
        if not using or namespace in whole:
            continue
        keep = [namespace] if tokens(namespace) in current_namespaces() else []
        lines = keep + sorted({new for name, new in types if re.search(rf"\b{name}\b", text)})
        text = text.replace(using[0], "".join(f"using {n};\n" for n in lines))
    return text


def move_python(text: str) -> str:
    for old, new in TABLE["python"].items():
        old_parent, leaf = old.rsplit(".", 1)
        new_parent, new_leaf = new.rsplit(".", 1)

        def split_from(m: re.Match) -> str:
            names = [n.strip() for n in m[2].split(",")]
            mine = [n for n in names if n.split(" as ")[0] == leaf]
            rest = [n for n in names if n not in mine]
            return ((f"{m[1]}from {old_parent} import {', '.join(rest)}\n" if rest else "")
                    + "".join(f"{m[1]}from {new_parent} import {n.replace(leaf, new_leaf, 1)}\n" for n in mine))
        text = re.sub(rf"(?m)^(\s*)from {re.escape(old_parent)} import ([\w, ]*\b{leaf}\b[\w, ]*)\n", split_from, text)
        text = re.sub(rf"(?<![\w.]){re.escape(old)}(?!\w)", new, text)
    return text


def rewrite(path: str, text: str) -> str:
    kept: list[str] = []

    def keep(m: re.Match) -> str:
        kept.append(m[0])
        return f"\x1f{len(kept) - 1}\x1f"
    for pattern in TABLE["protected"]:
        text = re.sub(pattern, keep, text)
    for old, new in TABLE["includes"].items():
        text = text.replace(old, new)
        old_package, piece = old.removesuffix(".bonsai").split(":")
        before, after = TABLE["lintPrefixes"].get(old_package + ":"), TABLE["lintPrefixes"].get(new.split(":")[0] + ":")
        if before and after and before != after:
            text = re.sub(rf"\blint\.{before}(\}}| \+ \"){piece}\.bonsai", rf"lint.{after}\g<1>{piece}.bonsai", text)
    if path.endswith(".bonsai"):
        text = move_bonsai_types(text)
    if path.endswith(".cs"):
        text = move_csharp_usings(text)
    for old, new in TABLE["types"].items():
        text = re.sub(rf"(?<![\w.]){re.escape(old.split(', ')[0])}(?!\w)", new.split(", ")[0], text.replace(old, new))
    for old, new in TABLE["namespaces"].items():
        (old_ns, old_asm), (new_ns, new_asm) = old.split(", "), new.split(", ")
        text = text.replace(f"clr-namespace:{old_ns};assembly={old_asm}", f"clr-namespace:{new_ns};assembly={new_asm}")
        text = re.sub(rf"(?<![\w.]){re.escape(old_ns)}(?!\w)", new_ns, text)
    text = move_python(text)
    text = token_rewrite(text, is_prose(path))
    return re.sub("\x1f(\\d+)\x1f", lambda m: kept[int(m[1])], text)


def old_names_left(path: str, text: str) -> list[str]:
    """The gate's old-name check: what is left once the protected text, and in prose the bare names, are taken out."""
    for pattern in TABLE["protected"] + ([TABLE["prose"]["bare"]] if is_prose(path) else []):
        text = re.sub(pattern, "", text)
    return OLD.findall(text)


def tracked(*pathspecs: str) -> dict[str, str]:
    """The tracked text files under the pathspecs, path to text."""
    names = subprocess.run(["git", "-C", str(ROOT), "ls-files", "--", *pathspecs], capture_output=True, text=True, check=True).stdout.split("\n")
    files = {n: (ROOT / n).read_bytes() for n in names if n and (ROOT / n).is_file()}
    return {n: data.decode("utf-8-sig", errors="replace") for n, data in files.items() if b"\0" not in data}


def test_protected_text_is_never_rewritten_and_covers_every_upstream_reference_lib_keeps():
    code = "// open-rigs/open-rigs#9, https://github.com/open-rigs/open-rigs.git and github.com/Coen-Lab/lib-open-rigs; OpenRigs.Core\n"
    assert rewrite("src/A.cs", code) == ("// open-rigs/open-rigs#9, https://github.com/open-rigs/open-rigs.git and "
                                         "github.com/Coen-Lab/lib-coen-rigs; CoenRigs.Core\n")
    assert rewrite("pyproject.toml", "the open-rigs BSD 3-Clause License, open-rigs") == "the open-rigs BSD 3-Clause License, coen-rigs"
    # lib's own upstream references, already migrated, are exactly the protected text.
    upstream = re.compile(r"(?i)(?<![\w.-])open-rigs/open-rigs|github\.com/open-rigs/")
    files = tracked(".", ":!tests", ":!scripts/to-coen-rigs.json", ":!uv.lock")
    found = [(path, m[0]) for path, text in files.items() for m in upstream.finditer(text)]
    assert len(found) > 5
    for path, text in files.items():
        for pattern in TABLE["protected"]:
            text = re.sub(pattern, "", text)
        left = upstream.search(text)
        assert not left, f"{path}: {left and left[0]} is not protected"
    assert re.search(TABLE["protected"][2], files["THIRD-PARTY-NOTICES.md"]), "the licence name as THIRD-PARTY-NOTICES.md words it"


def test_a_using_of_the_split_zapit_namespace_becomes_the_usings_its_types_went_to():
    now = current_namespaces()
    for old, news in TABLE["splitNamespaces"].items():
        old_ns, old_asm = old.split(", ")
        went = {", ".join([split_type(n)[0], n.split(", ")[1]]) for o, n in TABLE["types"].items() if split_type(o)[0] == old_ns}
        assert went == set(news) and {n.split(", ")[0] for n in news} <= now and tokens(old_ns) not in now, old
        assert old_asm in TABLE["packages"] and set(TABLE["packages"][old_asm]) == {n.split(", ")[1] for n in news}
    both = "using System;\nusing OpenRigs.Opto.ZapitBonsai;\nclass A { ZapitDaqTrial t; ZapitTwinTrigger z; }\n"
    assert rewrite("src/A.cs", both) == "using System;\nusing CoenRigs.Opto;\nusing CoenRigs.Zapit;\nclass A { ZapitDaqTrial t; ZapitTwinTrigger z; }\n"
    one = "using OpenRigs.Opto.ZapitBonsai;\nclass A { ZapitEarlyStop e; }\n"
    assert rewrite("src/A.cs", one) == "using CoenRigs.Opto;\nclass A { ZapitEarlyStop e; }\n"


def test_the_rig_model_leaves_devices_for_its_own_package_by_namespace_include_and_type():
    old_ns, old_asm = "OpenRigs.Devices.Rigs", "OpenRigs.Devices"
    assert TABLE["namespaces"][f"{old_ns}, {old_asm}"] == "CoenRigs.Rigs, CoenRigs.Rigs"
    # The old assembly stays (as CoenRigs.Devices), so no packages entry can say a project now needs CoenRigs.Rigs too.
    assert tokens(old_asm) in {t.split(", ")[1] for t in current_types()} and old_asm not in TABLE["packages"]
    code = "using OpenRigs.Devices;\nusing OpenRigs.Devices.Rigs;\nclass A { LabRig rig; OpenRigs.Devices.Rigs.Zapit z; RewardLine line; }\n"
    assert rewrite("src/A.cs", code) == ("using CoenRigs.Devices;\nusing CoenRigs.Rigs;\n"
                                         "class A { LabRig rig; CoenRigs.Rigs.ZapitRig z; RewardLine line; }\n")
    workflow = ('<WorkflowBuilder xmlns:rigs="clr-namespace:OpenRigs.Devices.Rigs;assembly=OpenRigs.Devices" '
                'xmlns:dev="clr-namespace:OpenRigs.Devices;assembly=OpenRigs.Devices">\n'
                '<Expression xsi:type="IncludeWorkflow" Path="OpenRigs.Devices:ReadLabRig.bonsai" />\n'
                '<Expression xsi:type="IncludeWorkflow" Path="OpenRigs.Devices:ReadyGate.bonsai" />\n'
                '<Expression xsi:type="rigs:DeserializeFromYaml"><rigs:Type xsi:type="TypeMapping" TypeArguments="rigs:LabRig" /></Expression>\n'
                '<Expression xsi:type="dev:SpinnakerCameraEntry" /></WorkflowBuilder>\n')
    assert rewrite("src/main.bonsai", workflow) == (
        '<WorkflowBuilder xmlns:rigs="clr-namespace:CoenRigs.Rigs;assembly=CoenRigs.Rigs" '
        'xmlns:dev="clr-namespace:CoenRigs.Devices;assembly=CoenRigs.Devices">\n'
        '<Expression xsi:type="IncludeWorkflow" Path="CoenRigs.Rigs:ReadLabRig.bonsai" />\n'
        '<Expression xsi:type="IncludeWorkflow" Path="CoenRigs.Devices:ReadyGate.bonsai" />\n'
        '<Expression xsi:type="rigs:DeserializeFromYaml"><rigs:Type xsi:type="TypeMapping" TypeArguments="rigs:LabRig" /></Expression>\n'
        '<Expression xsi:type="dev:SpinnakerCameraEntry" /></WorkflowBuilder>\n')
    assert rewrite("tests/t.py", 'lint.DEVICES + "ReadLabRig.bonsai"; f"{lint.DEVICES}ReadyGate.bonsai"\n') == \
        'lint.RIGS + "ReadLabRig.bonsai"; f"{lint.DEVICES}ReadyGate.bonsai"\n'


def test_a_bonsai_type_takes_its_new_prefix_per_type_even_where_its_old_namespace_stays():
    now, namespaces = current_types(), current_namespaces()
    staying = {split_type(o)[0] for o in TABLE["types"] if tokens(split_type(o)[0]) in namespaces}
    assert {"OpenRigs.Core.Calibration", "OpenRigs.Core"} <= staying, "types leave namespaces that still exist"
    # Every moved type under a prefix for its old namespace, beside a type of each staying namespace that did not move.
    declared = {(ns, asm) for ns, _, asm in map(split_type, TABLE["types"])}
    prefixes = {key: f"p{i}" for i, key in enumerate(sorted(declared))}
    elements = [f'<Expression xsi:type="{prefixes[(ns, asm)]}:{name}" />' for ns, name, asm in map(split_type, TABLE["types"])]
    for ns, asm in (k for k in sorted(declared) if k[0] in staying):
        stayed = next(t for t in sorted(now) if split_type(t)[0] == tokens(ns) and split_type(t)[2] == tokens(asm))
        elements.append(f'<Expression xsi:type="{prefixes[(ns, asm)]}:{split_type(stayed)[1]}" />')
    doc = ('<WorkflowBuilder ' + " ".join(f'xmlns:{p}="clr-namespace:{ns};assembly={asm}"' for (ns, asm), p in prefixes.items())
           + ' xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">\n' + "\n".join(elements) + "\n</WorkflowBuilder>\n")
    out = rewrite("src/main.bonsai", doc)
    bound = {p: (ns, asm) for p, ns, asm in DECLARATION.findall(out)}
    named = {f"{bound[p][0]}.{t}, {bound[p][1]}" for p, t in re.findall(r'xsi:type="(\w+):(\w+)"', out)}
    assert named <= now and len(named) == len(elements), sorted(named - now)
    assert {"CoenRigs.Devices.BalancePort, CoenRigs.Devices", "CoenRigs.Core.Calibration.CalibrationCurve, CoenRigs.Core"} <= named
    assert not old_names_left("src/main.bonsai", out)


def test_a_python_module_moves_in_its_dotted_and_its_from_forms():
    source = ("import open_rigs.core.dispense\nfrom open_rigs.core import dispense\nfrom open_rigs.core import task, dispense\n"
              "x = open_rigs.core.dispense.f\n")
    assert rewrite("tests/t.py", source) == ("import coen_rigs.devices.dispense\nfrom coen_rigs.devices import dispense\n"
                                             "from coen_rigs.core import task\nfrom coen_rigs.devices import dispense\n"
                                             "x = coen_rigs.devices.dispense.f\n")
    for old, new in TABLE["python"].items():
        parent, leaf = new.rsplit(".", 1)
        out = rewrite("t.py", f"from {old.rsplit('.', 1)[0]} import {old.rsplit('.', 1)[1]}\n")
        assert out == f"from {parent} import {leaf}\n" and (SRC / (new.replace(".", "/") + ".py")).is_file()


def test_the_trial_and_opto_modules_leave_rigs_in_every_form_a_workflow_holds():
    source = ("from open_rigs.rigs import conditioned_task as ct, workflow_lint as lint, opto\n"
              "from open_rigs.rigs.trials import CORE_COLUMNS\n    from open_rigs.rigs import video_frames\n"
              'summarise-experiment = "open_rigs.rigs.trials:main"\npython -m open_rigs.rigs.check_task task.yml\n')
    assert rewrite("pyproject.toml", source) == (
        "from coen_rigs.rigs import workflow_lint as lint\nfrom coen_rigs import opto\n"
        "from coen_rigs.trials import conditioned_task as ct\n"
        "from coen_rigs.trials.trials import CORE_COLUMNS\n    from coen_rigs.video import video_frames\n"
        'summarise-experiment = "coen_rigs.trials.trials:main"\npython -m coen_rigs.trials.check_task task.yml\n')
    # What stays in rigs is the rig model and the workflow lint, and no moved module is left behind under its old name.
    left = {p.stem for p in (SRC / "coen_rigs" / "rigs").glob("*.py")} - {"__init__"}
    assert left == {"lab_rig", "pfs", "workflow_lint", "workflow_checks"}, left


def test_workflow_lint_s_package_prefixes_are_the_table_s():
    from coen_rigs.rigs import workflow_lint as lint
    lint_source = (SRC / "coen_rigs" / "rigs" / "workflow_lint.py").read_text(encoding="utf-8")
    prefix = re.compile(r'(?m)^([A-Z][A-Z0-9_]*) = "((?:Open|Coen)Rigs\.[\w.]+:)"$')
    new = {value: name for name, value in prefix.findall(lint_source)}
    assert new == {k: v for k, v in TABLE["lintPrefixes"].items() if k.startswith("CoenRigs.")}
    assert all(getattr(lint, name) == value for value, name in new.items())
    assert rewrite("tests/t.py", "f'Path=\"{lint.DEVICES}BBoxHardware.bonsai\"'; lint.ZAPIT_DAQ + \"ZapitCamera.bonsai\"\n") == \
        "f'Path=\"{lint.BLOCKS}BBoxHardware.bonsai\"'; lint.ZAPIT + \"ZapitCamera.bonsai\"\n"
    gone = [g.rsplit(".", 1)[1] for g in TABLE["gone"] if g.startswith("open_rigs.rigs.workflow_lint.")]
    assert gone and not any(hasattr(lint, name) for name in gone)
    if subprocess.run(["git", "-C", str(ROOT), "cat-file", "-e", TABLE["fromCommit"] + "^{commit}"], capture_output=True).returncode:
        pytest.skip(f"{TABLE['fromCommit']} is not in this clone")
    old_source = subprocess.run(["git", "-C", str(ROOT), "show", f"{TABLE['fromCommit']}:src/open_rigs/rigs/workflow_lint.py"],
                                capture_output=True, text=True, encoding="utf-8", check=True).stdout
    assert {value: name for name, value in prefix.findall(old_source)} == {k: v for k, v in TABLE["lintPrefixes"].items() if k.startswith("OpenRigs.")}
    assert all(re.search(rf"(?m)^{name}\b", old_source) for name in gone)


def test_prose_keeps_the_bare_names_and_rewrites_the_lib_s_name_and_dotted_ones():
    text = ("lib-open-rigs pins OpenRigs.Devices:Rewards.bonsai and open_rigs.core; upstream is open-rigs, OpenRigs, "
            "Open Rigs (github.com/open-rigs/open-rigs, open-rigs/open-rigs#44, the open-rigs BSD 3-Clause License).\n")
    want = ("lib-coen-rigs pins CoenRigs.Devices:Rewards.bonsai and coen_rigs.core; upstream is open-rigs, OpenRigs, "
            "Open Rigs (github.com/open-rigs/open-rigs, open-rigs/open-rigs#44, the open-rigs BSD 3-Clause License).\n")
    for path in ("README.md", "THIRD-PARTY-NOTICES.md", "LICENSE", "src/coen_rigs/zapit/LICENSE", "docs/NOTICE.txt"):
        assert is_prose(path) and rewrite(path, text) == want and not old_names_left(path, want), path
    assert not is_prose("src/main.bonsai") and not is_prose("src/coen_rigs/rigs/workflow_lint.py")
    assert rewrite("src/a.py", "open-rigs OpenRigs") == "coen-rigs CoenRigs"
    olds = [old for old, _ in TABLE["tokens"]]
    assert set(TABLE["prose"]["always"] + TABLE["prose"]["dottedOnly"]) < set(olds)
    # lib's own prose, run through the rule, leaves only bare or protected names.
    prose = {p: t for p, t in tracked(".").items() if is_prose(p)}
    assert {"README.md", "THIRD-PARTY-NOTICES.md", "LICENSE"} <= set(prose)
    left = {p: old_names_left(p, rewrite(p, t)) for p, t in prose.items()}
    assert not {p: n for p, n in left.items() if n}, left
