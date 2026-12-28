"""coen_rigs.video.video_frames: the edges of the video checks that a mutation run found untested."""

import json

import pytest

from coen_rigs.video.video_frames import avi_frames, check_videos, main
from test_video_frames import _avi, _camera, _chunk, _frames, _list  # pyright: ignore[reportPrivateUsage]


@pytest.mark.parametrize("run", [{"outcome": "running"}, {"outcome": "running", "final": True}, {"outcome": "killed"}])
def test_a_run_the_manifest_says_was_killed_by_its_outcome_alone(tmp_path, run):
    # outcome running (killed before any stop was written) or killed (the overnight copy's word), final not false.
    (tmp_path / "manifest.json").write_text(json.dumps({"run": run}))
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(101), rows=100)
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and check.notes == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: killed run: 1 frame at the end has no CSV row"]


def test_an_empty_frame_chunk_at_the_very_end_is_a_frame(tmp_path):
    # A writer marks a repeated frame with an empty 00dc chunk; one ending the file exactly is still counted.
    path = tmp_path / "v.avi"
    path.write_bytes(_list(b"RIFF", b"AVI ", _list(b"LIST", b"movi", _frames(2) + _chunk(b"00dc", b""))))
    assert avi_frames(path) == 3


def test_a_list_is_read_only_to_its_first_bytes_that_are_no_chunk(tmp_path):
    # Bytes that are not a chunk's tag leave the rest unreadable: no frame is counted from it, however it looks.
    garbage = b"\x01\x02\x03\x04" + (0).to_bytes(4, "little")
    path = tmp_path / "v.avi"
    path.write_bytes(_list(b"RIFF", b"AVI ", _list(b"LIST", b"movi", _frames(2) + garbage + _frames(1))))
    assert avi_frames(path) == 2


def test_a_list_whose_size_runs_past_the_end_is_read_to_the_end(tmp_path):
    # A writer killed after writing a list's planned size: its frames are counted to the end of the file, the last cut short not.
    movi = _list(b"LIST", b"movi", _frames(4), size=10**6)
    path = tmp_path / "v.avi"
    path.write_bytes(_avi(3) + _list(b"RIFF", b"AVIX", movi, size=10**6) + _chunk(b"00dc", bytes(10))[:12])
    assert avi_frames(path) == 7


def test_frame_tags_outside_a_movi_list_are_not_frames(tmp_path):
    # A rec list counts inside movi only; elsewhere (an index or a header list) its chunks are no frames.
    outside = _list(b"LIST", b"rec ", _frames(2))
    path = tmp_path / "v.avi"
    path.write_bytes(_list(b"RIFF", b"AVI ", outside + _frames(1) + _list(b"LIST", b"movi", _frames(3))))
    assert avi_frames(path) == 3


def test_uncompressed_frames_count_and_other_streams_do_not(tmp_path):
    chunks = _chunk(b"00db", bytes(6)) + _chunk(b"01db", bytes(6)) + _chunk(b"xxdc", bytes(6)) + _chunk(b"ix00", bytes(6))
    path = tmp_path / "v.avi"
    path.write_bytes(_list(b"RIFF", b"AVI ", _list(b"LIST", b"movi", chunks)))
    assert avi_frames(path) == 2


def test_a_killed_run_said_by_the_caller_needs_no_manifest(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(101), rows=100)
    (check,) = check_videos(tmp_path, killed=True)
    assert check.problems == [] and len(check.notes) == 1


def test_a_camera_s_videos_are_checked_in_time_order_across_a_clock_change(tmp_path):
    # 25 Oct 2026: 01:50 BST (00:50 UTC) comes before 01:10 GMT (01:10 UTC), though its name sorts after.
    _camera(tmp_path, "2026-10-25T01-50-00+01-00", _avi(3), rows=3)
    _camera(tmp_path, "2026-10-25T01-10-00+00-00", _avi(2), rows=2, first_id=3)
    checks = check_videos(tmp_path)
    assert [c.video.name for c in checks] == ["Camera-Pupil_2026-10-25T01-50-00+01-00.avi", "Camera-Pupil_2026-10-25T01-10-00+00-00.avi"]
    assert [p for c in checks for p in c.problems] == []


def test_a_frame_id_that_repeats_or_goes_back_is_a_problem(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(3), rows=3, first_id=5)
    _camera(tmp_path, "2026-11-14T11-00-00", _avi(2), rows=2, first_id=7)
    _camera(tmp_path, "2026-11-14T12-00-00", _avi(2), rows=2, first_id=0)
    assert [p for c in check_videos(tmp_path) for p in c.problems] == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T11-00-00.avi: frameId goes from 7 to 7",
        "Camera-Pupil/Camera-Pupil_2026-11-14T12-00-00.avi: frameId goes from 8 to 0"]


def test_the_first_three_frame_id_steps_are_named_and_the_rest_counted(tmp_path):
    video = _camera(tmp_path, "2026-11-14T10-00-00", _avi(6))
    video.with_suffix(".csv").write_text("frameId\n" + "".join(f"{2 * i}\n" for i in range(6)))
    (check,) = check_videos(tmp_path)
    name = "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi"
    assert check.problems == [f"{name}: frameId goes from 0 to 2 (1 frames lost)", f"{name}: frameId goes from 2 to 4 (1 frames lost)",
                              f"{name}: frameId goes from 4 to 6 (1 frames lost)", f"{name}: 2 more frameId steps other than 1"]


def test_each_camera_s_frame_ids_are_its_own(tmp_path):
    _camera(tmp_path, "2026-11-14T10-00-00", _avi(3), rows=3, first_id=100)
    eye = tmp_path / "Camera-Eye"
    eye.mkdir()
    (eye / "Camera-Eye_2026-11-14T10-00-00.avi").write_bytes(_avi(3))
    (eye / "Camera-Eye_2026-11-14T10-00-00.csv").write_text("frameId\n0\n1\n2\n")
    assert [p for c in check_videos(tmp_path) for p in c.problems] == []


def test_a_mistyped_folder_is_a_problem_and_the_next_is_still_checked(tmp_path, monkeypatch, capsys):
    (tmp_path / "ses").mkdir()
    monkeypatch.setattr("sys.argv", ["check-videos", str(tmp_path / "no"), str(tmp_path / "ses")])
    with pytest.raises(SystemExit) as stopped:
        main()
    assert stopped.value.code == 1
    assert capsys.readouterr().out == f"  PROBLEM {tmp_path / 'no'} is not a folder\nses: 0 videos\n"
