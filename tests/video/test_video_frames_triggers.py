"""coen_rigs.video.video_frames' missed triggers: the edges a mutation run found untested."""

import pytest

from coen_rigs.video.video_frames import check_videos, trigger_timing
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


def test_a_lost_trigger_event_is_noted_as_a_period_late_not_a_camera_miss(tmp_path):
    # The board's log lacks trigger 100's event: every later frame is paired with the trigger after its own, so its
    # harpTime steps two periods where its camera clock steps one, and stays a period late.
    harp = [1000 + i * 0.02 + (0.02 if i >= 100 else 0.0) for i in range(200)]
    _clocked(tmp_path, "2026-11-14T10-00-00", list(range(200)), harp=harp)
    (check,) = check_videos(tmp_path)
    assert check.problems == [] and check.notes == [
        "Camera-Pupil/Camera-Pupil_2026-11-14T10-00-00.avi: 1 frame whose harpTime steps over half the trigger period "
        "(20.0 ms) further than their camera clock, first at Camera-Pupil_2026-11-14T10-00-00.csv line 102: a trigger "
        "event the board's log lacks, after which every frame's harpTime is a period late"]


def test_trigger_timing_tells_a_lost_trigger_event_from_a_camera_miss():
    # The same trigger 5000 of 10,000 at 50 Hz: missing from the board's log (harpTime late), then missed by the camera (early).
    triggers = [i * 0.02 for i in range(10001)]
    skipped = triggers[:5000] + triggers[5001:]
    lost = trigger_timing(skipped, triggers[:10000])
    missed = trigger_timing(triggers[:10000], skipped)
    assert (lost.lost, lost.missed) == ([5000], []) and (missed.missed, missed.lost) == ([5000], [])


@pytest.mark.parametrize("frame", [0, 1, 1000, 1998, 1999])
def test_a_one_frame_glitch_is_a_glitch_wherever_it_lands(frame):
    # The first and last frames have a neighbour on one side only: their step is no whole number of trigger periods.
    clock = [i * 0.02 for i in range(2000)]
    harp = [1000 + t for t in clock]
    harp[frame] += 1.0977
    timing = trigger_timing(harp, clock)
    assert timing.missed == timing.lost == []
    assert [k for k, _ in timing.glitches] == [frame] and timing.glitches[0][1] == pytest.approx(1000 + clock[frame], abs=1e-6)


@pytest.mark.parametrize("frame", [1, 1999])
def test_a_trigger_lost_or_missed_at_either_end_is_no_glitch(frame):
    triggers = [i * 0.02 for i in range(2001)]
    skipped = triggers[:frame] + triggers[frame + 1:]
    lost, missed = trigger_timing(skipped, triggers[:2000]), trigger_timing(triggers[:2000], skipped)
    assert (lost.lost, lost.missed, lost.glitches) == ([frame], [], [])
    assert (missed.missed, missed.lost, missed.glitches) == ([frame], [], [])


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


@pytest.mark.parametrize("frames", [21, 50, 100, 199])
def test_a_glitch_in_a_short_recording_is_still_found(frames):
    # Its two bad steps were over 1% of the steps, so the camera read as not triggered and nothing was checked.
    clock = [i * 0.01 for i in range(frames)]
    harp = [1000 + t for t in clock]
    harp[10] += 0.02
    assert [k for k, _ in trigger_timing(harp, clock).glitches] == [10]


def test_under_20_steps_two_bad_ones_are_too_many_to_call_it_triggered():
    clock = [i * 0.01 for i in range(20)]  # 19 steps
    harp = [1000 + t for t in clock]
    harp[10] += 0.02
    assert not trigger_timing(harp, clock).regular


def test_a_free_running_camera_s_short_recording_is_not_a_trigger_s():
    clock = [i * 0.01 for i in range(100)]
    assert not trigger_timing([1000 + t + 0.003 * (i % 3) for i, t in enumerate(clock)], clock).regular
    assert not trigger_timing([0, 0.01, 0.025, 0.031], clock[:4]).regular
