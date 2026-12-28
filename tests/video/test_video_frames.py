"""coen_rigs.video.video_frames: each camera video's frames, counted from the file, against its CSV."""

import json
import os
import shutil
import subprocess
import sys
import tracemalloc

import pytest

from coen_rigs.video import video_frames
from coen_rigs.video.video_frames import avi_frames, check_videos

FFMPEG = shutil.which("ffmpeg")
REQUIRE_HARDWARE = "COENRIGS_REQUIRE_HARDWARE"  # scripts\release.ps1 sets it to 1, as for CoenRigs.Tests' RequiredHardware


def ffmpeg_missing() -> None:
    """Without ffmpeg and ffprobe on PATH, ends the test: skipped, as in CI, but failed when COENRIGS_REQUIRE_HARDWARE is
    1, so a release never passes on video tests that did not run."""
    if shutil.which("ffmpeg") is not None and shutil.which("ffprobe") is not None:
        return
    why = "ffmpeg and ffprobe are not on PATH"
    if os.environ.get(REQUIRE_HARDWARE) == "1":
        pytest.fail(f"{why} ({REQUIRE_HARDWARE} is 1: a release runs every test, so run it on a PC that has them)")
    pytest.skip(why)


@pytest.fixture
def ffmpeg_on_path():
    ffmpeg_missing()


needs_ffmpeg = pytest.mark.usefixtures("ffmpeg_on_path")


@pytest.mark.parametrize("release", [False, True])
def test_without_ffmpeg_a_video_test_is_skipped_but_fails_at_a_release(monkeypatch, release):
    # The release's COENRIGS_REQUIRE_HARDWARE=1 once reached only the C# tests: these were skipped at a release too.
    monkeypatch.setattr(shutil, "which", lambda name: None if name == "ffprobe" else name)
    monkeypatch.setenv(REQUIRE_HARDWARE, "1" if release else "0")
    with pytest.raises(pytest.fail.Exception if release else pytest.skip.Exception, match="ffmpeg and ffprobe are not on PATH"):
        ffmpeg_missing()


def video_problems(folder):
    return [p for check in check_videos(folder) for p in check.problems]


def _chunk(tag: bytes, data: bytes, size=None) -> bytes:
    length = len(data) if size is None else size
    return tag + length.to_bytes(4, "little") + data + (b"\0" if len(data) % 2 else b"")


def _list(tag: bytes, kind: bytes, children: bytes, size=None) -> bytes:
    return _chunk(tag, kind + children, size)


def _frames(n: int, size=5) -> bytes:
    return b"".join(_chunk(b"00dc", bytes(size)) for _ in range(n))


def _avi(first: int, more: int = 0, finished: bool = True) -> bytes:
    """An OpenDML AVI: a RIFF AVI with header and index, then a RIFF AVIX; unfinished, the AVIX and its movi list
    declare size 0, as a writer killed before closing them leaves them."""
    hdrl = _list(b"LIST", b"hdrl", _chunk(b"avih", bytes(56)))
    movi = _list(b"LIST", b"movi", _frames(first) + _chunk(b"ix00", bytes(24)))
    data = _list(b"RIFF", b"AVI ", hdrl + movi + _chunk(b"idx1", bytes(16 * first)))
    if more:
        movi = _frames(more)
        data += _list(b"RIFF", b"AVIX", _list(b"LIST", b"movi", movi, None if finished else 0), None if finished else 0)
    return data


def test_avi_frames_counts_every_frame_chunk(tmp_path):
    path = tmp_path / "v.avi"
    path.write_bytes(_avi(7, 4))
    assert avi_frames(path) == 11


def test_avi_frames_reads_an_unfinished_avi_to_its_end(tmp_path):
    # The index says 7, the unfinished segment holds 4 more and a fifth cut short by the end of the file.
    path = tmp_path / "v.avi"
    path.write_bytes(_avi(7, 4, finished=False) + _chunk(b"00dc", bytes(10))[:12])
    assert avi_frames(path) == 11


def test_avi_frames_counts_frames_in_rec_lists_and_not_audio(tmp_path):
    movi = _list(b"LIST", b"movi", _list(b"LIST", b"rec ", _frames(2) + _chunk(b"01wb", bytes(8))) + _frames(1))
    path = tmp_path / "v.avi"
    path.write_bytes(_list(b"RIFF", b"AVI ", movi))
    assert avi_frames(path) == 3


def _camera(folder, name, video_bytes=None, rows=None, column="frameId", first_id=0, suffix=".avi", device="Camera-Pupil"):
    video = folder / device / f"{device}_{name}{suffix}"
    video.parent.mkdir(parents=True, exist_ok=True)
    if video_bytes is not None:
        video.write_bytes(video_bytes)
    if rows is not None:
        lines = [f"harpTime,{column}"] + [f"{1000 + i * 0.02},{first_id + i}" for i in range(rows)]
        video.with_suffix(".csv").write_text("\n".join(lines) + "\n")
    return video


def test_a_video_holding_every_frame_its_csv_lists_has_no_problems(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(5, 3), rows=8)
    _camera(tmp_path, "2026-11-14T11-00-00", _avi(4), rows=4, first_id=8)
    checks = check_videos(tmp_path)
    assert [(c.frames, c.rows, c.problems) for c in checks] == [(8, 8, []), (4, 4, [])]


def test_a_video_short_of_its_csv_is_a_problem(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(5, 3, finished=False), rows=10, column="ChunkData.FrameID")
    assert video_problems(tmp_path) == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: holds 8 frames, but Camera-Pupil_2026-11-14T10-00-00.csv lists 10 "
        "(2 missing from the video)"
    ]


def test_frame_id_steps_across_a_camera_s_files_are_problems(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(3), rows=3)
    _camera(tmp_path, "2026-11-14T11-00-00", _avi(2), rows=2, first_id=5)
    assert video_problems(tmp_path) == ["Camera-Pupil/Camera-Pupil_2026-11-14T11-00-00.avi: frameId goes from 2 to 5 (2 frames lost)"]


def test_a_missing_csv_and_the_writer_s_error_file_are_problems(tmp_path):
    video = _camera(tmp_path, "2026-11-14T10-00-00", _avi(3))
    video.with_suffix(".error.txt").write_text("Video x: 4 of 10 frames were dropped.\n")
    assert video_problems(tmp_path) == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: the writer reported: Video x: 4 of 10 frames were dropped.",
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: no Camera-Pupil_2026-11-14T10-00-00.csv beside it",
    ]


def test_an_mkv_without_ffprobe_is_not_counted(tmp_path, monkeypatch):
    monkeypatch.setattr(shutil, "which", lambda name: None)
    _camera(tmp_path, "2026-11-14T10-00-00", b"not a video", rows=3, suffix=".mkv")
    assert video_problems(tmp_path) == ["Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.mkv: frames not counted, ffprobe is not on PATH"]


def _mkv(path, frames):
    assert FFMPEG is not None
    subprocess.run([FFMPEG, "-v", "error", "-f", "lavfi", "-i", "testsrc=size=160x120:rate=50", "-frames:v", str(frames),
                    "-c:v", "libx264", "-pix_fmt", "yuv420p", "-f", "matroska", str(path)], check=True)


@needs_ffmpeg
def test_an_mkv_s_frames_are_decoded_and_counted(tmp_path):
    video = _camera(tmp_path, "2026-11-14T10-00-00", rows=30, suffix=".mkv")
    _mkv(video, 30)
    assert [(c.frames, c.rows, c.problems) for c in check_videos(tmp_path)] == [(30, 30, [])]


@needs_ffmpeg
def test_a_truncated_mkv_is_counted_to_its_last_whole_frame(tmp_path):
    # A killed ffmpeg leaves a file cut anywhere: what is left still decodes, short of the CSV.
    video = _camera(tmp_path, "2026-11-14T10-00-00", rows=100, suffix=".mkv")
    _mkv(video, 100)
    data = video.read_bytes()
    video.write_bytes(data[: len(data) * 2 // 3])
    (check,) = check_videos(tmp_path)
    assert check.frames is not None and 30 < check.frames < 100
    assert check.problems == [f"Camera-Pupil/{video.name}: holds {check.frames} frames, but {video.stem}.csv lists 100 "
                              f"({100 - check.frames} missing from the video)"]


@needs_ffmpeg
def test_an_unreadable_mkv_is_a_problem(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", b"not a video", rows=3, suffix=".mkv")
    (problem,) = video_problems(tmp_path)
    assert problem.startswith("Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.mkv: frames could not be counted: ffprobe read no frames")


def _manifest(folder, outcome="stopped", final=False):
    # final false: the end-of-run write never came, as when Bonsai is killed after the stop's own write.
    (folder / "manifest.json").write_text(json.dumps({"run": {"outcome": outcome, "final": final}}))


def _exit_code(folder, monkeypatch):
    monkeypatch.setattr(sys, "argv", ["check-videos", str(folder)])
    with pytest.raises(SystemExit) as stop:
        video_frames.main()
    return stop.value.code


def test_a_killed_run_s_last_unlisted_frame_is_a_note(tmp_path, monkeypatch, capsys):
    # The frame in hand at the kill: in ffmpeg's stdin, its CSV row not yet flushed.
    _manifest(tmp_path)
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(101), rows=100)
    (check,) = check_videos(tmp_path)
    assert check.problems == []
    assert check.notes == ["Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: killed run: 1 frame at the end has no CSV row"]
    assert _exit_code(tmp_path, monkeypatch) == 0
    assert "NOTE Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: killed run: 1 frame at the end" in capsys.readouterr().out


def test_a_killed_run_with_two_unlisted_frames_is_a_problem(tmp_path, monkeypatch):
    # Each row is flushed with its frame, so a second frame without one is rows lost, not the kill.
    _manifest(tmp_path, outcome="running")
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(102), rows=100)
    (check,) = check_videos(tmp_path)
    assert check.notes == []
    assert check.problems == ["Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: holds 102 frames, but "
                              "Camera-Pupil_2026-11-14T10-00-00.csv lists 100"]
    assert _exit_code(tmp_path, monkeypatch) == 1


def test_unlisted_frames_in_a_run_that_was_not_killed_are_a_problem(tmp_path, monkeypatch):
    _manifest(tmp_path, outcome="stopped", final=True)
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(101), rows=100)
    (check,) = check_videos(tmp_path)
    assert check.notes == [] and len(check.problems) == 1
    assert _exit_code(tmp_path, monkeypatch) == 1


def test_unlisted_frames_without_a_manifest_are_a_problem(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(101), rows=100)
    (check,) = check_videos(tmp_path)
    assert check.notes == [] and len(check.problems) == 1


def test_a_killed_run_s_video_short_of_its_csv_is_a_problem(tmp_path, monkeypatch):
    _manifest(tmp_path, outcome="killed", final=True)
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(90), rows=100)
    (check,) = check_videos(tmp_path)
    assert check.notes == []
    assert check.problems == ["Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: holds 90 frames, but "
                              "Camera-Pupil_2026-11-14T10-00-00.csv lists 100 (10 missing from the video)"]
    assert _exit_code(tmp_path, monkeypatch) == 1


def test_a_killed_run_s_video_before_the_last_with_unlisted_frames_is_a_note(tmp_path):
    # A kill during an hour split's handover leaves the earlier file ahead of its CSV too; the next file's frameId
    # follows the unlisted frames, so that step is no loss.
    _manifest(tmp_path)
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(101), rows=100)
    _camera(tmp_path, "2026-11-14T11-00-00", _avi(10), rows=10, first_id=101)
    first, last = check_videos(tmp_path)
    assert first.problems == [] and first.notes == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: killed run: 1 frame at the end has no CSV row"]
    assert last.notes == [] and last.problems == []


def test_a_killed_run_s_older_video_with_unlisted_frames_is_a_problem(tmp_path):
    # Only the last two videos can be open at a kill; an older one was closed with its CSV.
    _manifest(tmp_path)
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(101), rows=100)
    _camera(tmp_path, "2026-11-14T11-00-00", _avi(10), rows=10, first_id=100)
    _camera(tmp_path, "2026-11-14T12-00-00", _avi(10), rows=10, first_id=110)
    first, second, third = check_videos(tmp_path)
    assert first.notes == [] and first.problems == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: holds 101 frames, but Camera-Pupil_2026-11-14T10-00-00.csv lists 100"]
    assert second.problems == third.problems == []


def test_old_behaviour_box_frame_id_steps_are_problems(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(3), rows=3, column="FrameID")
    _camera(tmp_path, "2026-11-14T11-00-00", _avi(2), rows=2, column="FrameID", first_id=4)
    assert video_problems(tmp_path) == ["Camera-Pupil/Camera-Pupil_2026-11-14T11-00-00.avi: FrameID goes from 2 to 4 (1 frames lost)"]


def test_a_csv_without_a_frame_id_column_is_a_note(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(3), rows=3, column="Counter")
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and check.notes == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: Camera-Pupil_2026-11-14T10-00-00.csv has no frame id column "
        "(frameId, ChunkData.FrameID, Value.ChunkData.FrameID, FrameID), so frames lost by the camera are not checked"]


def _clocked(folder, name, exposed, first=0, harp=None, device="Camera-Pupil"):
    """A triggered camera's CSV as FfmpegVideoWriter writes it: frame i paired with trigger first + i at 50 Hz, its
    camera clock the trigger it was really exposed at (exposed, in trigger numbers)."""
    video = _camera(folder, name, _avi(len(exposed)), device=device)
    harp = harp or [1000 + (first + i) * 0.02 for i in range(len(exposed))]
    lines = ["harpTime,frameId,cameraClockNs"] + [f"{h!r},{first + i},{5_000_000_000 + t * 20_000_000 + i % 3 * 1000}"
                                                  for i, (h, t) in enumerate(zip(harp, exposed))]
    video.with_suffix(".csv").write_text("\n".join(lines) + "\n")


def test_a_missed_trigger_is_a_note_not_a_problem(tmp_path, monkeypatch):
    # Trigger 120 came while the camera was still reading out: no frame and no frameId step, so frame 120 got its time.
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(120)) + list(range(121, 201)))
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and check.notes == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: 1 frame whose camera clock step differs from their harpTime step "
        "by over half the trigger period (20.0 ms), first at Camera-Pupil_2026-11-14T10-00-00.csv line 122: a trigger the "
        "camera missed, after which every frame's harpTime is a period early"]
    assert _exit_code(tmp_path, monkeypatch) == 0


def test_a_trigger_missed_at_an_hour_split_is_found_from_the_last_file(tmp_path):
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(100)))
    _clocked(tmp_path, "2026-11-14T11-00-00", list(range(101, 151)), first=100)
    first, second = check_videos(tmp_path)
    assert first.notes == [] and len(second.notes) == 1 and "first at Camera-Pupil_2026-11-14T11-00-00.csv line 2:" in second.notes[0]


def test_every_trigger_exposed_has_no_note(tmp_path):
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(200)))
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and check.notes == []


def test_a_free_running_camera_is_not_checked_for_missed_triggers(tmp_path):
    # The Zapit camera: harpTime is when each frame arrived, its steps 30 to 35 ms, not a trigger's period.
    harp = [1000 + i * 0.0333 + (i % 5) * 0.002 for i in range(200)]
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(200)), harp=harp)
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and check.notes == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: harpTime steps are not a trigger's (not 99% within 1 ms of "
        "their median), so missed triggers are not checked"]


SECOND = 3880181364  # GN014 ses-089B1's whole Harp second before its glitch
TICK = 32e-6  # a Harp timestamp's microsecond field counts 32 us ticks
CAMERAS = ("Camera-Body", "Camera-Face", "Camera-Pupil")


def _grid(frames, glitch=None):
    """harpTime of 50 Hz triggers on the six real runs' grid (606 + 625 k ticks into each second); frame glitch, if given,
    sent with its tick count 0xFFFF as the Behavior board did (1.0977 s late)."""
    harp = [SECOND + (606 + 625 * j) * TICK for j in range(frames)]
    if glitch is not None:
        harp[glitch] = SECOND + (606 + 625 * glitch) // 31250 + 0xFFFF * TICK
    return harp


def _glitch_note(device, name, line, cameras):
    return (f"{device}/{device}_{name}.avi: {device}_{name}.csv line {line}: harpTime 3880181366.097120 is +1.0977 s off the "
            f"trigger grid on this one frame, its neighbour(s) on it, {cameras}: a Harp time stamp glitch on one frame, not a "
            "missed trigger; its trigger time is 3880181364.999392")


def test_a_one_frame_harp_time_glitch_on_every_camera_is_a_glitch_note_not_a_missed_trigger(tmp_path, monkeypatch):
    # The six real runs: the trigger due 608 us before a whole second came stamped 1.0977 s late on all three cameras,
    # and the next frame was back on time; the camera clocks stepped evenly throughout. The free-running Zapit camera
    # is not a triggered camera, so it does not stop the glitch being every triggered camera's.
    for device in CAMERAS:
        _clocked(tmp_path, "2026-11-25T09-33-16", list(range(400)), harp=_grid(400, glitch=49), device=device)
    _clocked(tmp_path, "2026-11-25T09-33-16", list(range(400)), harp=[1000 + i * 0.0333 + (i % 5) * 0.002 for i in range(400)],
             device="Camera-Zapit")
    checks = check_videos(tmp_path)
    assert [c.problems for c in checks] == [[]] * 4
    every = "on every triggered camera at once (Camera-Body, Camera-Face, Camera-Pupil)"
    assert [c.notes for c in checks if c.video.parent.name in CAMERAS] == [
        [_glitch_note(device, "2026-11-25T09-33-16", 51, every)] for device in CAMERAS]
    assert not any("a trigger the camera missed" in n for c in checks for n in c.notes)
    assert _exit_code(tmp_path, monkeypatch) == 0


def test_a_glitch_on_the_last_frame_of_an_hour_s_csv_is_found_from_the_next(tmp_path):
    harp = _grid(400, glitch=49)
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(50)), harp=harp[:50])
    _clocked(tmp_path, "2026-11-14T11-00-00", list(range(50, 400)), first=50, harp=harp[50:])
    first, second = check_videos(tmp_path)
    assert first.notes == [_glitch_note("Camera-Pupil", "2026-11-14T10-00-00", 51, "on Camera-Pupil only of 1 triggered camera")]
    assert second.notes == [] and first.problems == second.problems == []


def test_a_glitch_on_a_camera_s_last_frame_is_a_glitch_note_not_a_lost_trigger_event(tmp_path):
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(200)), harp=[t - 3 for t in _grid(200)[:199]] + [_grid(200)[199] - 3 + 1.0977])
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and len(check.notes) == 1
    assert "csv line 201: " in check.notes[0] and "is +1.0977 s off the trigger grid on this one frame, its neighbour(s) on it" in check.notes[0]


def test_a_glitch_on_one_camera_of_three_says_so(tmp_path):
    for device in CAMERAS:
        _clocked(tmp_path, "2026-11-14T10-00-00", list(range(400)), harp=_grid(400, glitch=49 if device == "Camera-Face" else None), device=device)
    body, face, pupil = check_videos(tmp_path)
    assert body.notes == pupil.notes == []
    assert face.notes == [_glitch_note("Camera-Face", "2026-11-14T10-00-00", 51, "on Camera-Face only of 3 triggered cameras")]


def test_a_missed_trigger_on_one_camera_of_three_keeps_its_own_note(tmp_path):
    # Face missed trigger 120: its harpTime stays a period early from there, the camera clock never comes back.
    for device in CAMERAS:
        exposed = list(range(120)) + list(range(121, 201)) if device == "Camera-Face" else list(range(200))
        _clocked(tmp_path, "2026-11-14T10-00-00", exposed, harp=_grid(200), device=device)
    body, face, pupil = check_videos(tmp_path)
    assert body.notes == pupil.notes == []
    assert face.notes == [
        "Camera-Face/Camera-Face_2026-11-14T10-00-00.avi: 1 frame whose camera clock step differs from their harpTime step "
        "by over half the trigger period (20.0 ms), first at Camera-Face_2026-11-14T10-00-00.csv line 122: a trigger the "
        "camera missed, after which every frame's harpTime is a period early"]


def test_a_glitch_and_a_missed_trigger_in_one_run_are_told_apart(tmp_path):
    exposed = list(range(120)) + list(range(121, 401))
    _clocked(tmp_path, "2026-11-14T10-00-00", exposed, harp=_grid(400, glitch=49))
    (check,) = check_videos(tmp_path)
    assert check.notes == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: 1 frame whose camera clock step differs from their harpTime step "
        "by over half the trigger period (20.0 ms), first at Camera-Pupil_2026-11-14T10-00-00.csv line 122: a trigger the "
        "camera missed, after which every frame's harpTime is a period early",
        _glitch_note("Camera-Pupil", "2026-11-14T10-00-00", 51, "on Camera-Pupil only of 1 triggered camera")]


def test_a_long_run_s_csvs_are_read_a_row_at_a_time(tmp_path):
    # GN019 ses-030B2: three 210,195-row CSVs ran a worker out of memory when each was loaded as a table of rows. Read a
    # row at a time, a camera costs two numbers a frame.
    rows = 210_195
    for device in CAMERAS:
        video = _camera(tmp_path, "2026-12-16T10-03-41", _avi(rows), device=device)
        with open(video.with_suffix(".csv"), "w") as f:
            f.write("harpTime,frameId,cameraClockNs\n")
            f.writelines(f"{SECOND + j * 0.02!r},{j},{5_000_000_000 + j * 20_000_000}\n" for j in range(rows))
    tracemalloc.start()
    try:
        checks = check_videos(tmp_path)
        peak = tracemalloc.get_traced_memory()[1]
    finally:
        tracemalloc.stop()
    assert [(c.rows, c.problems, c.notes) for c in checks] == [(rows, [], [])] * 3
    assert peak < 64 * rows, f"{peak / 1e6:.0f} MB for {rows} rows"  # a table of rows took over 400 bytes a row


def test_only_chunk_names_are_checked_and_the_rest_noted(tmp_path, capsys, monkeypatch):
    # A converted experiment keeps its video's crf copies beside it: not checked, each a note.
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(3), rows=3)
    _camera(tmp_path, "2026-11-14T10-00-00_crf35", _avi(1))
    _camera(tmp_path, "x", _avi(1))
    assert [c.video.name for c in check_videos(tmp_path)] == ["Camera-Pupil_2026-11-14T10-00-00.avi"]
    notes = ["Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00_crf35.avi: not checked, not named Camera-Pupil_<time>.avi",
             "Camera-Pupil/Camera-Pupil_x.avi: not checked, not named Camera-Pupil_<time>.avi"]
    assert video_frames.skipped(tmp_path) == notes
    monkeypatch.setattr(sys, "argv", ["check-videos", str(tmp_path)])
    with pytest.raises(SystemExit) as exit:
        video_frames.main()
    out = capsys.readouterr().out
    assert exit.value.code == 0 and all(f"NOTE {n}" in out for n in notes)
