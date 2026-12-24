"""coen_rigs.video.video_frames' missed triggers: the edges a mutation run found untested."""

from coen_rigs.video.video_frames import check_videos
from test_video_frames import _clocked  # pyright: ignore[reportPrivateUsage]


def test_a_csv_of_one_frame_has_no_step_and_no_note(tmp_path):
    _clocked(tmp_path, "2026-11-14T10-00-00", [0])
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and check.notes == []


def test_a_pause_in_the_triggers_is_no_missed_trigger(tmp_path):
    # The trigger paused for a second: one long step on both clocks, the period still the median step.
    harp = [1000 + i * 0.02 + (1.0 if i >= 100 else 0.0) for i in range(200)]
    _clocked(tmp_path, "2026-11-14T10-00-00", [t + (50 if t >= 100 else 0) for t in range(200)], harp=harp)
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and check.notes == []


def test_a_harp_step_longer_than_the_camera_s_is_noted_too(tmp_path):
    # A frame paired with a trigger a period late: its harpTime steps two periods where its camera clock steps one.
    harp = [1000 + i * 0.02 + (0.02 if i >= 100 else 0.0) for i in range(200)]
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(200)), harp=harp)
    (check,) = check_videos(tmp_path)
    assert len(check.notes) == 1 and "first at Camera-Pupil_2026-11-14T10-00-00.csv line 102:" in check.notes[0]


def test_a_csv_whose_clock_cannot_be_read_breaks_the_chain_of_steps(tmp_path):
    # The next CSV is not stepped from a frame before the unreadable one: the camera may have restarted its clock there.
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(50)))
    _clocked(tmp_path, "2026-11-14T11-00-00", list(range(50, 100)), first=50)
    bad = tmp_path / "Camera-Pupil" / "Camera-Pupil_2026-11-14T11-00-00.csv"
    lines = bad.read_text().splitlines()
    bad.write_text("\n".join(lines[:5] + [lines[5].rsplit(",", 1)[0] + ",x"] + lines[6:]) + "\n")
    _clocked(tmp_path, "2026-11-14T12-00-00", list(range(5000, 5050)), first=100)  # the camera's clock restarted
    _, second, third = check_videos(tmp_path)
    assert third.notes == [] and len(second.notes) == 1 and "not a number" in second.notes[0]
