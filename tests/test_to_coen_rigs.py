"""scripts/to-coen-rigs.json, the moved pieces the workflow update's -ToCoenRigs restructure reads: each entry is a real move to
something that exists, and, while fromCommit is in the clone's history, every include, public type, Python module and
package of lib-open-rigs at that commit lands somewhere through the table or the token rewrite, or is listed as gone."""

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
        namespace = NAMESPACE.search(text)
        found |= {f"{namespace[1] if namespace else ''}.{name}, {parts[1]}" for name in TYPE.findall(text)}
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
