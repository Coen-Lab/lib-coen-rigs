"""Whether each camera video holds every frame its CSV lists: one experiment's videos checked from their files.

A camera logs <Device>/<Device>_<time>.mkv (CoenRigs.Logging's LogVideoFfmpeg); a run from before 1.1.0 may hold .avi (LogVideo, since deleted), each with a .csv
beside it holding one row per frame. A video can hold fewer frames than its CSV lists when the writer did not finish
(LogVideo's last AVI at a Stop that came with frames still queued), and a reader that trusts the file's index sees fewer
still, so the frames are counted from the file itself:

- an .mkv (or any other container) by decoding every frame, `ffprobe -count_frames` with every core
  (about 1,000 frames a second for a noisy 1440 x 1080 camera on a 20-thread machine);
- an .avi by walking its chunks (every 00dc or 00db chunk in every movi list, the unfinished RIFF and movi lists of a
  killed writer included), without decoding, since its index is what an unfinished AVI gets wrong.

Each video is checked for: a CSV beside it; as many frames as CSV rows; no .error.txt beside it (FfmpegVideoWriter
leaves one saying what went wrong: frames dropped, ffmpeg failed or killed). Each camera's CSVs, in order, are checked
for frameId steps other than 1 (frames the camera or the writer lost); a CSV without a frame id column is a note. A CSV
with harpTime and cameraClockNs is checked for triggers the camera missed (missed_triggers): a missed trigger leaves no
frameId step, but every later frame's harpTime is a period early, and the camera clock steps two periods where harpTime
steps one. Frames found so are a note, not a problem, until it is decided whether they stop filing. Only
videos named <Device>_<time><suffix> are read (coen_rigs.chunks); any other video file is a note, not checked. `check-videos <experiment folder> ...` prints
each video, each note and each problem, exiting 1 when there is a problem.

A killed run is the one exception to "as many frames as CSV rows". FfmpegVideoWriter flushes each CSV row just after
its frame goes into ffmpeg's stdin, and ffmpeg finishes the video after Bonsai has gone, so a Bonsai killed (a crash, or
the rig agent's kill after a Stop it did not answer) can leave a camera's last video one frame ahead of its CSV: the
frame in hand at the kill. Frames still queued at the kill reach neither the video nor the CSV. When the experiment's
manifest.json says the run was killed (run.final false: its end-of-run write never came; or outcome running, or
killed, which the overnight copy once wrote into version 2 manifests), a camera's last video holding at most KILL_TOLERANCE_FRAMES more frames than its CSV is a note, not
a problem; so is the video before it, which a kill during an hour split's handover (up to 20 s) leaves the same way.
Any other mismatch is a problem: a video short of its CSV, more frames than that, extra frames in an older video, or
extra frames in a run that was not killed. A folder without a readable manifest is taken as not killed.
"""

from __future__ import annotations

import argparse
import csv
import json
import shutil
import statistics
import subprocess
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import List, Optional, Tuple

from coen_rigs import chunks

VIDEO_SUFFIXES = (".mkv", ".avi", ".mp4")
# The frame counter's column: FfmpegVideoWriter's, LogVideo's (runs before 1.1.0; Bonsai member paths), then old behaviour-box CSVs'.
FRAME_ID_COLUMNS = ("frameId", "ChunkData.FrameID", "Value.ChunkData.FrameID", "FrameID")
# FfmpegVideoWriter's trigger time and the camera's own clock for each frame; a CSV without both is not checked for missed triggers.
CLOCK_COLUMNS = ("harpTime", "cameraClockNs")
# Each CSV row is flushed just after its frame reaches ffmpeg, so a kill can leave one frame in the video without a row.
KILL_TOLERANCE_FRAMES = 1
# A triggered camera's harpTime steps are its trigger's period, Harp-timed: all but a pause or two within this of their
# median. A camera whose steps are not (a free-running one timed on arrival, such as the Zapit camera) has no trigger to miss.
TRIGGER_JITTER_S = 0.001
TRIGGER_REGULAR_SHARE = 0.99


def missed_triggers(rows: List[dict], last: Optional[Tuple[float, float]]) -> Tuple[Optional[List[int]], Optional[Tuple[float, float]], float]:
    """The rows (0-based) whose cameraClockNs step from the frame before differs from their harpTime step by more than
    half the trigger period (the median harpTime step): a trigger the camera did not expose, after which TriggeredSpinnaker
    pairs every later frame with the trigger before its own, so its harpTime is one period early. None when the steps are
    not a trigger's (TRIGGER_REGULAR_SHARE of them within TRIGGER_JITTER_S of the median). last: the camera's last frame
    (harpTime, camera clock in seconds) in its CSV before, which this CSV's first row steps from. Also returns this CSV's
    last frame and the period. Raises ValueError for a cell that is not a number."""
    times = ([last] if last else []) + [(float(r["harpTime"]), int(r["cameraClockNs"]) / 1e9) for r in rows]
    steps = [(b[0] - a[0], b[1] - a[1]) for a, b in zip(times, times[1:])]
    if not steps:
        return [], times[-1] if times else None, float("nan")
    period = statistics.median(h for h, _ in steps)
    if sum(abs(h - period) <= TRIGGER_JITTER_S for h, _ in steps) < TRIGGER_REGULAR_SHARE * len(steps):
        return None, times[-1], period
    first = 0 if last else 1  # the row each step ends at
    return [i + first for i, (h, c) in enumerate(steps) if abs(c - h) > period / 2], times[-1], period


@dataclass
class VideoCheck:
    video: Path
    frames: Optional[int]  # counted from the file; None when it could not be
    rows: Optional[int]  # the CSV's rows; None without a CSV
    problems: List[str] = field(default_factory=list)
    notes: List[str] = field(default_factory=list)  # accepted, not problems: a killed run's unlisted last frames


def run_killed(folder: Path) -> bool:
    """Whether the experiment's manifest.json says its run was killed: the end-of-run write never came (run.final
    false), or the outcome is running (killed before any stop was written) or killed (the word the overnight copy once
    wrote into a version 2 manifest for a run that never closed). False without a readable manifest."""
    try:
        run = json.loads((Path(folder) / "manifest.json").read_text(encoding="utf-8-sig"))["run"]
        return run.get("final") is False or run.get("outcome") in ("running", "killed")
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return False


def avi_frames(path: Path) -> int:
    """The video frames an AVI holds: its ##dc and ##db chunks, found by walking every RIFF and movi list. A list
    whose size is 0 or runs past the end (a writer that never closed it) is read to the end of the file, and a chunk
    cut short by the end is not counted."""
    size = path.stat().st_size
    with open(path, "rb") as f:

        def walk(start: int, end: int, in_movi: bool) -> int:
            count, pos = 0, start
            while pos + 8 <= end:
                f.seek(pos)
                header = f.read(8)
                tag, length = header[:4], int.from_bytes(header[4:], "little")
                if not all(32 <= b < 127 for b in tag):
                    break  # not a chunk: the rest is unreadable
                if tag in (b"RIFF", b"LIST"):
                    kind = f.read(4)
                    stop = end if length == 0 or pos + 8 + length > end else pos + 8 + length
                    count += walk(pos + 12, stop, kind == b"movi" or (in_movi and kind == b"rec "))
                    pos = stop + (length % 2 if stop == pos + 8 + length else 0)
                    continue
                if pos + 8 + length > end:
                    break  # cut short by the end of the file
                if in_movi and tag[2:] in (b"dc", b"db") and tag[:2].isdigit():
                    count += 1
                pos += 8 + length + length % 2
            return count

        return walk(0, size, False)


def decoded_frames(path: Path, ffprobe: str) -> int:
    """The frames ffprobe decodes from a video, every one in the file rather than what an index says."""
    result = subprocess.run(
        [ffprobe, "-v", "error", "-threads", "0", "-count_frames", "-select_streams", "v:0",
         "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", str(path)],
        capture_output=True, text=True,
    )
    text = result.stdout.strip().split(",")[0]
    if not text.isdigit():
        raise ValueError(f"ffprobe read no frames ({result.stderr.strip() or 'no output'})")
    return int(text)


def _rows(path: Path) -> List[dict]:
    with open(path, newline="", encoding="utf-8-sig") as f:
        return list(csv.DictReader(f))


def check_videos(folder: Path, ffprobe: Optional[str] = None, killed: Optional[bool] = None) -> List[VideoCheck]:
    """Every camera video in an experiment folder (<Device>/<Device>_<time>.mkv, .avi or .mp4), each with its problems
    and notes. Any other video file is skipped (skipped names them).
    killed: whether the run was killed; None reads it from the folder's manifest.json."""
    folder = Path(folder)
    ffprobe = ffprobe or shutil.which("ffprobe")
    killed = run_killed(folder) if killed is None else killed
    checks: List[VideoCheck] = []
    for device in sorted(p for p in folder.iterdir() if p.is_dir()):
        videos = sorted((p for suffix in VIDEO_SUFFIXES for p in chunks.files(device, device.name, suffix)[0]), key=chunks.time_of)
        last_id: Optional[int] = None
        last_clock: Optional[Tuple[float, float]] = None  # the camera's last frame's (harpTime, camera clock s)
        for video in videos:
            name = f"{device.name}/{video.name}"
            check = VideoCheck(video, None, None)
            checks.append(check)
            try:
                if video.suffix.lower() == ".avi":
                    check.frames = avi_frames(video)
                elif ffprobe is None:
                    check.problems.append(f"{name}: frames not counted, ffprobe is not on PATH")
                else:
                    check.frames = decoded_frames(video, ffprobe)
            except (OSError, ValueError) as e:
                check.problems.append(f"{name}: frames could not be counted: {e}")
            error = video.with_suffix(".error.txt")
            if error.is_file():
                check.problems.append(f"{name}: the writer reported: {error.read_text(encoding='utf-8', errors='replace').strip()}")
            table = video.with_suffix(".csv")
            if not table.is_file():
                check.problems.append(f"{name}: no {table.name} beside it")
                continue
            rows = _rows(table)
            check.rows = len(rows)
            unlisted = 0  # a killed run's frames in the video beyond its CSV, accepted as a note
            if check.frames is not None and check.frames != check.rows:
                extra = check.frames - check.rows
                # A killed run leaves the last video, and the one before it when the kill came during an hour split's
                # handover, ahead of its CSV.
                if killed and video in videos[-2:] and 0 < extra <= KILL_TOLERANCE_FRAMES:
                    check.notes.append(f"{name}: killed run: {extra} frames at the end have no CSV row")
                    unlisted = extra
                else:
                    check.problems.append(f"{name}: holds {check.frames} frames, but {table.name} lists {check.rows}"
                                          + (f" ({-extra} missing from the video)" if extra < 0 else ""))
            if rows and all(c in rows[0] for c in CLOCK_COLUMNS):
                # A note, not a problem: whether a missed trigger stops filing is not decided yet.
                try:
                    missed, last_clock, period = missed_triggers(rows, last_clock)
                except (TypeError, ValueError):
                    check.notes.append(f"{name}: {table.name} has a {' or '.join(CLOCK_COLUMNS)} that is not a number, so missed triggers are not checked")
                    last_clock = None
                else:
                    if missed is None:
                        check.notes.append(f"{name}: harpTime steps are not a trigger's (not {TRIGGER_REGULAR_SHARE:.0%} within"
                                           f" {TRIGGER_JITTER_S * 1000:g} ms of their median), so missed triggers are not checked")
                    elif missed:
                        check.notes.append(f"{name}: {len(missed)} frame{'' if len(missed) == 1 else 's'} whose camera clock step differs from their harpTime step by over"
                                           f" half the trigger period ({period * 1000:.1f} ms), first at {table.name} line {missed[0] + 2}:"
                                           " a trigger the camera missed, after which every frame's harpTime is a period early")
            column = next((c for c in FRAME_ID_COLUMNS if rows and c in rows[0]), None)
            if column is None:
                if rows:
                    check.notes.append(f"{name}: {table.name} has no frame id column ({', '.join(FRAME_ID_COLUMNS)}),"
                                       " so frames lost by the camera are not checked")
                continue
            steps = 0
            for row in rows:
                try:
                    frame_id = int(float(row[column]))
                except (TypeError, ValueError):
                    check.problems.append(f"{name}: {table.name} has a {column} that is not a number: {row[column]!r}")
                    break
                if last_id is not None and frame_id != last_id + 1:
                    steps += 1
                    if steps <= 3:
                        check.problems.append(f"{name}: {column} goes from {last_id} to {frame_id}"
                                              + (f" ({frame_id - last_id - 1} frames lost)" if frame_id > last_id else ""))
                last_id = frame_id
            if last_id is not None:
                last_id += unlisted  # the next video's first frame follows the ones this CSV never listed
            if steps > 3:
                check.problems.append(f"{name}: {steps - 3} more {column} steps other than 1")
    return checks


def skipped(folder: Path) -> List[str]:
    """A note for each video file in a device folder that check_videos does not read: not <Device>_<time><suffix>,
    such as a converted experiment's _crf35 copy."""
    notes = []
    for device in sorted(p for p in Path(folder).iterdir() if p.is_dir()):
        read = {p for suffix in VIDEO_SUFFIXES for p in chunks.files(device, device.name, suffix)[0]}
        notes += [f"{device.name}/{p.name}: not checked, not named {device.name}_<time>{p.suffix}"
                  for p in sorted(device.iterdir()) if p.is_file() and p.suffix in VIDEO_SUFFIXES and p not in read]
    return notes


def describe(check: VideoCheck) -> str:
    frames = "not counted" if check.frames is None else f"{check.frames} frames"
    rows = "no CSV" if check.rows is None else f"CSV {check.rows} rows"
    return f"  {check.video.parent.name}/{check.video.name}: {frames}, {rows}"


def main() -> None:
    parser = argparse.ArgumentParser(description="Whether each camera video in an experiment holds every frame its CSV lists.")
    parser.add_argument("folders", nargs="+", type=Path, help="experiment folders (ses-...)")
    args = parser.parse_args()
    failed = False
    for folder in args.folders:
        checks = check_videos(folder)
        print(f"{folder.name}: {len(checks)} videos")
        for note in skipped(folder):
            print(f"  NOTE {note}")
        for check in checks:
            print(describe(check))
            for note in check.notes:
                print(f"  NOTE {note}")
            for problem in check.problems:
                print(f"  PROBLEM {problem}")
            failed |= bool(check.problems)
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
