"""lib-coen-rigs holds nothing lab-only beyond its own name: no lab app, path, person, rig or task in its files.

The repository and its packages are named for the lab (CoenRigs, coen_rigs), so the name itself is allowed. The files
listed below are real records that name a lab app, person or rig, each with the number of its lines that do: the
rig.yml, lab settings and version 3 manifest fixtures, kept byte for byte, and the release script, which ends by running
the lab's workflow update. A listed file may not gain a line. Every other tracked text file names none.
"""

import re
import subprocess
from pathlib import Path

import pytest

ROOT = Path(__file__).parents[1]
THIS_FILE = "tests/test_lab_free.py"

LAB_ONLY = re.compile(
    r"(?i:jacuzzi|app-rig-control|app-rig-setup|rig[- ]control\b|rig[- ]setup\b|K:\\|C:\\Github)"
    r"|\b(?:Pip|Tom|Gerion|Nabbefeld|Childs|Ainiah|Masood|T[uü]rker|Jenkin|jkin2)\b"
    r"|\b[A-Z]+-(?:OPTO|DOME|BBOX)\b|\bBBOX-?\d|(?i:\bdomes?\b)"
    # The lab's rigs (G1, B2, A1, S1 ...) named in prose, and its tasks.
    r"|\b[GBAS][12]'s\b|\b(?:rigs?|on|every|real) [GBAS][12]\b|\b[GBAS][12],? \d{1,2} [A-Z][a-z]{2} 20\d\d|\b[GBAS][12]: "
    r"|(?i:decision[- ]making|\bnavigation(?:'s|:)|-navigation\b)"
)

NAMES_THE_LAB = {
    "fixtures/manifest/v3/completed.json": 2,
    "fixtures/manifest/v3/ended-early.json": 2,
    "fixtures/manifest/v3/refuse/no-version.json": 2,
    "fixtures/manifest/v3/refuse/unknown-version.json": 2,
    "fixtures/manifest/v3/refuse/version-2.json": 2,
    "fixtures/manifest/v3/running.json": 1,
    "fixtures/manifest/v3/stopped-not-final.json": 2,
    "fixtures/rig-yml/B1.yml": 5,  # four rigs' rig.yml, byte copies of the share's taken 12 Dec 2026: real records
    "fixtures/rig-yml/B2-both.yml": 4,  # B2 with ZapitDaq's fields
    "fixtures/rig-yml/B2.yml": 6,  # its zapit block's dated decisions
    "fixtures/rig-yml/G1.yml": 8,
    "fixtures/rig-yml/G2.yml": 6,
    "fixtures/lab-settings/v1/as-on-k.yml": 1,  # the share's lab.yml as it is, copied byte for byte from its other reader
    "fixtures/lab-settings/v1/extra-key.yml": 1,  # the same set's refused extra key, owner: <a lab member>
    "firmware/LedArena/README.md": 1,  # credits the sketch's author by name
    "scripts/release.ps1": 1,  # a release ends by running the lab's workflow update, from the setup tool's sibling clone by default
}


def lab_text(text: str) -> list[str]:
    return [f"{number}: {match.group(0)}" for number, line in enumerate(text.splitlines(), 1) if (match := LAB_ONLY.search(line))]


def test_no_file_names_the_lab_on_more_lines_than_listed():
    names = subprocess.run(["git", "ls-files"], cwd=ROOT, capture_output=True, text=True, check=True).stdout.splitlines()
    found = []
    for name in names:
        if name == THIS_FILE or not (ROOT / name).is_file():
            continue
        data = (ROOT / name).read_bytes()
        if b"\0" in data:
            continue  # binary
        text = data.decode("utf-8", errors="replace")
        hits = lab_text(text)
        allowed = NAMES_THE_LAB.get(name, 0)
        if len(hits) != allowed:
            found.append(f"{name}: {len(hits)} lab line(s), {allowed} listed:\n  " + "\n  ".join(hits))
    assert not found, "lab-only text in lib-coen-rigs (a lower count is cleaning: lower the listed number):\n" + "\n".join(found)


def test_listed_files_are_still_there():
    missing = [name for name in NAMES_THE_LAB if not (ROOT / name).is_file()]
    assert not missing, f"take these off the list: {missing}"


@pytest.mark.parametrize(
    "line",
    [
        r"K:\config\machines", r"C:\Github\lib", "see app-rig-control", "as Rig Control shows", "in Rig Setup",
        "asked Gerion", "Tom's rig", "on BLUE-OPTO-2", "GREEN-DOME-1's camera", "GEEK-BBOX1", "BBOX-1's board", "every dome",
        "the Dome task", "both domes", "av-dome's", "the overnight copy (jacuzzi-ingest)", "rig B2 4.4 s", "on B2's USB-6453",
        "as it ran on B2", "B2, 26 Nov 2026: a trial", "(B1: 6292 over)", "every G1 camera", "decision-making's timing",
        "Decision making", "navigation's shipped window", "Navigation: the left spout", "a-navigation@b",
    ],
)
def test_the_pattern_catches_lab_text(line):
    assert lab_text(line)


@pytest.mark.parametrize(
    "line", ["pip install", "Tomorrow", "atom", "a rig's config", "the value the rig controls", "OPTO = {", "domestic", "0.1.0-bbox.5",
             'load("B2-both")', "rigId: B1", "Stage S2", "b2/c1/31559e", "top-level navigation (tabs)", "S1-V1"]
)
def test_the_pattern_passes_ordinary_text(line):
    assert not lab_text(line)
