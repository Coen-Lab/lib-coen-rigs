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
for frameId steps other than 1 (frames the camera or the writer lost); a CSV without a frame id column is a note. A
camera whose CSVs carry harpTime and cameraClockNs is checked frame by frame across its CSVs (trigger_timing) for three
things the frameId cannot show, each a note, not a problem, until it is decided whether they stop filing: a trigger the
camera missed (every later frame's harpTime a period early; the camera clock steps two periods where harpTime steps
one), a trigger event the board's log lacks (every later frame's harpTime a period late; harpTime steps two periods
where the camera clock steps one), and a Harp time stamp glitch (one frame's harpTime off the trigger grid, its neighbour(s) on it, the camera
clock regular throughout), which names the triggered cameras that have it at the same trigger time and the trigger time
its neighbours put it at. Only
videos named <Device>_<time><suffix> are read (coen_rigs.chunks); any other video file is a note, not checked. `check-videos <experiment folder> ...` prints
each video, each note and each problem, exiting 1 when there is a problem.

A killed run is the one exception to "as many frames as CSV rows". FfmpegVideoWriter flushes each CSV row just after
its frame goes into ffmpeg's stdin, and ffmpeg finishes the video after Bonsai has gone, so a Bonsai killed (a crash, or
the rig agent's kill after a Stop it did not answer) can leave a camera's last video one frame ahead of its CSV: the
frame in hand at the kill. Frames still queued at the kill reach neither the video nor the CSV. When the experiment's
manifest.json says the run was killed (run.final false: its end-of-run write never came; or outcome running, or
killed, which a migration converter writes into an old-format run's manifest, as CoenRigs.Records' FORMAT.md says), a camera's last video holding at most KILL_TOLERANCE_FRAMES more frames than its CSV is a note, not
a problem; so is the video before it, which a kill during an hour split's handover (up to 20 s) leaves the same way.
Any other mismatch is a problem: a video short of its CSV, more frames than that, extra frames in an older video, or
extra frames in a run that was not killed. A folder without a readable manifest is taken as not killed.
"""

from __future__ import annotations

import argparse
import csv
import json
import shutil
import subprocess
import sys
from array import array
from dataclasses import dataclass, field
from pathlib import Path
from typing import List, Optional, Sequence, Tuple

import numpy as np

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
# One glitch makes two bad steps, over 1% of a short recording: this many are allowed in one of at least ten times as many.
TRIGGER_GLITCH_STEPS = 2


@dataclass
class TriggerTiming:
    """What a camera's harpTime and camera clock say about its triggers (trigger_timing), by frame (0-based, over the
    camera's frames in order). period: the median harpTime step, NaN with under two frames."""
    period: float
    regular: bool  # TRIGGER_REGULAR_SHARE of the harpTime steps (or, over ten steps to each, all but TRIGGER_GLITCH_STEPS) within TRIGGER_JITTER_S of the period: a trigger's
    missed: List[int] = field(default_factory=list)  # frames after a trigger the camera missed
    lost: List[int] = field(default_factory=list)  # frames after a trigger event the board's log lacks (harpTime a period late)
    glitches: List[Tuple[int, float]] = field(default_factory=list)  # (frame, the trigger time its neighbours put it at)


def trigger_timing(harp: Sequence[float], clock: Sequence[float]) -> TriggerTiming:
    """A camera's frames' harpTime and camera clock (seconds), in order, checked step by step against the trigger
    period (the median harpTime step). A step whose camera clock and harpTime differ by over half a period is one of three
    things:
    - a Harp time stamp glitch: the camera clock steps one period into and out of the frame, and the next frame's
      harpTime is back on the trigger grid (two periods after the frame before), so only this frame's harpTime is wrong.
      Its trigger time is the midpoint of its neighbours'. The first or last frame has one neighbour: its glitch is a
      harpTime step no whole number of periods long, and its trigger time is a period from that neighbour's.
      Every one found in the filed runs to 23 Dec 2026 is the
      Behavior board's own Camera0Frame event for a trigger 608 us before a whole second, sent with its 32 us tick
      count as 0xFFFF in place of 0x79FF, so 1.0977 s late; the board's once a second clock sync writes 0x79FF into
      that counter at that instant, which can tear the event's two-byte read of it.
    - a missed trigger: the camera did not expose a trigger, so TriggeredSpinnaker pairs every later frame with the
      trigger before its own and its harpTime stays a period early (the camera clock steps two periods, harpTime one).
    - a lost trigger event: the camera exposed a trigger whose event the board's log lacks, so TriggeredSpinnaker pairs
      every later frame with the trigger after its own and its harpTime stays a period late (harpTime steps two periods,
      the camera clock one).
    Only a camera whose steps are a trigger's (regular) is checked."""
    if len(harp) < 2:
        return TriggerTiming(float("nan"), True)
    dh, dc = np.diff(np.asarray(harp, dtype=float)), np.diff(np.asarray(clock, dtype=float))  # step k - 1 is into frame k
    period = float(np.median(dh))
    off = int(np.count_nonzero(np.abs(dh - period) > TRIGGER_JITTER_S))
    timing = TriggerTiming(period, off <= max((1 - TRIGGER_REGULAR_SHARE) * len(dh), min(TRIGGER_GLITCH_STEPS, len(dh) // 10)))
    if not timing.regular:
        return timing

    def one_period(k: int) -> bool:  # the camera clock steps one period into frame k
        return k <= len(dc) and abs(dc[k - 1] - period) <= period / 4

    def off_grid(k: int) -> bool:  # harpTime steps no whole number of periods into frame k
        return abs(dh[k - 1] - round(dh[k - 1] / period) * period) > TRIGGER_JITTER_S

    after = 0  # the frame after the last glitch, whose step in is the glitch's own
    for k in (np.flatnonzero(np.abs(dc - dh) > period / 2) + 1).tolist():
        if k == after:
            continue
        if one_period(k) and one_period(k + 1) and abs(dh[k - 1] + dh[k] - 2 * period) <= TRIGGER_JITTER_S:
            timing.glitches.append((k, float(harp[k - 1] + harp[k + 1]) / 2))
            after = k + 1
        elif k in (1, len(dc)) and one_period(k) and off_grid(k):  # the first or last frame's own stamp
            timing.glitches.append((0, float(harp[1]) - period) if k == 1 else (k, float(harp[k - 1]) + period))
        elif dh[k - 1] > dc[k - 1]:  # harpTime stepped further than the camera: a trigger event lost, later frames late
            timing.lost.append(k)
        else:
            timing.missed.append(k)
    return timing


@dataclass
class VideoCheck:
    video: Path
    frames: Optional[int]  # counted from the file; None when it could not be
    rows: Optional[int]  # the CSV's rows; None without a CSV
    problems: List[str] = field(default_factory=list)
    notes: List[str] = field(default_factory=list)  # accepted, not problems: a killed run's unlisted last frames


def run_killed(folder: Path) -> bool:
    """Whether the experiment's manifest.json says its run was killed: the end-of-run write never came (run.final
    false), or the outcome is running (killed before any stop was written) or killed (never written by the workflow: a migration
    converter writes it into an old-format run's manifest, as CoenRigs.Records' FORMAT.md says). False without a readable manifest."""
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


@dataclass
class _Glitch:
    check: VideoCheck
    where: str  # "<device>/<video>: <csv> line <n>"
    device: str
    harp: float
    trigger: float


class _Clocks:
    """One camera's harpTime and camera clock, frame by frame across its CSVs in order (8 bytes a value, not a row
    table), checked by trigger_timing when the run of CSVs that carry both ends."""

    def __init__(self) -> None:
        self.harp, self.clock = array("d"), array("d")
        self.spans: List[Tuple[int, VideoCheck, str, str]] = []  # (first frame, check, its name, its CSV's name)

    def start(self, check: VideoCheck, name: str, table: str) -> None:
        self.spans.append((len(self.harp), check, name, table))

    def drop_last(self) -> None:
        """Forget the CSV started last (a cell that is not a number)."""
        del self.harp[self.spans[-1][0]:], self.clock[self.spans[-1][0]:]
        self.spans.pop()

    def finish(self, device: str, glitches: List[_Glitch], triggered: set) -> None:
        """Notes the missed triggers and lost trigger events on each CSV's check, and adds the glitches (noted once every camera is read)."""
        if self.spans:
            timing = trigger_timing(self.harp, self.clock)
            if timing.regular:
                triggered.add(device)
            bounds = [s[0] for s in self.spans[1:]] + [len(self.harp)]
            for (first, check, name, table), end in zip(self.spans, bounds):
                if not timing.regular:
                    check.notes.append(f"{name}: harpTime steps are not a trigger's (not {TRIGGER_REGULAR_SHARE:.0%} within"
                                       f" {TRIGGER_JITTER_S * 1000:g} ms of their median), so missed triggers are not checked")
                    continue
                missed = [k for k in timing.missed if first <= k < end]
                if missed:
                    check.notes.append(f"{name}: {len(missed)} frame{'' if len(missed) == 1 else 's'} whose camera clock step differs from their harpTime step by over"
                                       f" half the trigger period ({timing.period * 1000:.1f} ms), first at {table} line {missed[0] - first + 2}:"
                                       " a trigger the camera missed, after which every frame's harpTime is a period early")
                lost = [k for k in timing.lost if first <= k < end]
                if lost:
                    check.notes.append(f"{name}: {len(lost)} frame{'' if len(lost) == 1 else 's'} whose harpTime steps over half the trigger"
                                       f" period ({timing.period * 1000:.1f} ms) further than their camera clock, first at {table} line {lost[0] - first + 2}:"
                                       " a trigger event the board's log lacks, after which every frame's harpTime is a period late")
                glitches += [_Glitch(check, f"{name}: {table} line {k - first + 2}", device, self.harp[k], trigger)
                             for k, trigger in timing.glitches if first <= k < end]
        self.__init__()


def _note_glitches(glitches: List[_Glitch], triggered: set) -> None:
    """A note for each glitch, naming the triggered cameras that have it at the same trigger time."""
    at = {}
    for g in glitches:
        at.setdefault(round(g.trigger, 3), set()).add(g.device)
    for g in glitches:
        cameras = sorted(at[round(g.trigger, 3)])
        whom = (f"on every triggered camera at once ({', '.join(cameras)})" if set(cameras) >= triggered and len(cameras) > 1
                else f"on {', '.join(cameras)} only of {len(triggered)} triggered camera{'' if len(triggered) == 1 else 's'}")
        g.check.notes.append(f"{g.where}: harpTime {g.harp:.6f} is {g.harp - g.trigger:+.4f} s off the trigger grid on this one frame,"
                             f" its neighbour(s) on it, {whom}: a Harp time stamp glitch on one frame, not a missed trigger;"
                             f" its trigger time is {g.trigger:.6f}")


def check_videos(folder: Path, ffprobe: Optional[str] = None, killed: Optional[bool] = None) -> List[VideoCheck]:
    """Every camera video in an experiment folder (<Device>/<Device>_<time>.mkv, .avi or .mp4), each with its problems
    and notes. Any other video file is skipped (skipped names them). Each CSV is read a row at a time.
    killed: whether the run was killed; None reads it from the folder's manifest.json."""
    folder = Path(folder)
    ffprobe = ffprobe or shutil.which("ffprobe")
    killed = run_killed(folder) if killed is None else killed
    checks: List[VideoCheck] = []
    glitches: List[_Glitch] = []
    triggered: set = set()  # the cameras whose harpTime steps are a trigger's
    for device in sorted(p for p in folder.iterdir() if p.is_dir()):
        videos = sorted((p for suffix in VIDEO_SUFFIXES for p in chunks.files(device, device.name, suffix)[0]), key=chunks.time_of)
        last_id: Optional[int] = None
        clocks = _Clocks()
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
            steps = 0
            with open(table, newline="", encoding="utf-8-sig") as f:
                reader = csv.reader(f)
                header = next(reader, [])
                column = next((c for c in FRAME_ID_COLUMNS if c in header), None)
                at_id = header.index(column) if column else None
                at_clock = [header.index(c) for c in CLOCK_COLUMNS] if all(c in header for c in CLOCK_COLUMNS) else None
                if at_clock:
                    clocks.start(check, name, table.name)
                else:
                    clocks.finish(device.name, glitches, triggered)
                check.rows = 0
                for row in reader:
                    check.rows += 1
                    if at_clock:
                        try:
                            harp, clock = float(row[at_clock[0]]), int(row[at_clock[1]]) / 1e9
                        except (IndexError, ValueError):
                            check.notes.append(f"{name}: {table.name} has a {' or '.join(CLOCK_COLUMNS)} that is not a number, so missed triggers are not checked")
                            clocks.drop_last()
                            clocks.finish(device.name, glitches, triggered)
                            at_clock = None
                        else:
                            clocks.harp.append(harp)
                            clocks.clock.append(clock)
                    if at_id is None:
                        continue
                    try:
                        frame_id = int(float(row[at_id]))
                    except (IndexError, ValueError):
                        check.problems.append(f"{name}: {table.name} has a {column} that is not a number: {row[at_id] if at_id < len(row) else None!r}")
                        at_id = None
                        continue
                    if last_id is not None and frame_id != last_id + 1:
                        steps += 1
                        if steps <= 3:
                            check.problems.append(f"{name}: {column} goes from {last_id} to {frame_id}"
                                                  + (f" ({frame_id - last_id - 1} frames lost)" if frame_id > last_id else ""))
                    last_id = frame_id
            if steps > 3:
                check.problems.append(f"{name}: {steps - 3} more {column} steps other than 1")
            unlisted = 0  # a killed run's frames in the video beyond its CSV, accepted as a note
            if check.frames is not None and check.frames != check.rows:
                extra = check.frames - check.rows
                # A killed run leaves the last video, and the one before it when the kill came during an hour split's
                # handover, ahead of its CSV.
                if killed and video in videos[-2:] and 0 < extra <= KILL_TOLERANCE_FRAMES:
                    check.notes.append(f"{name}: killed run: {extra} frame at the end has no CSV row")
                    unlisted = extra
                else:
                    check.problems.append(f"{name}: holds {check.frames} frames, but {table.name} lists {check.rows}"
                                          + (f" ({-extra} missing from the video)" if extra < 0 else ""))
            if column is None and check.rows:
                check.notes.append(f"{name}: {table.name} has no frame id column ({', '.join(FRAME_ID_COLUMNS)}),"
                                   " so frames lost by the camera are not checked")
            if column is not None and last_id is not None:
                last_id += unlisted  # the next video's first frame follows the ones this CSV never listed
        clocks.finish(device.name, glitches, triggered)
    # Notes, not problems: whether a missed trigger stops filing is not decided yet, and a glitch's frame is otherwise sound.
    _note_glitches(glitches, triggered)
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
        if not folder.is_dir():
            print(f"  PROBLEM {folder} is not a folder")
            failed = True
            continue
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
