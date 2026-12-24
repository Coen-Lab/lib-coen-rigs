"""coen_rigs.chunks: the edges of reading a time token that a mutation run found untested."""

from datetime import datetime
from pathlib import Path

import pytest

from coen_rigs import chunks


def test_an_offset_s_minutes_count():
    # A rig in a half-hour zone (India, +05-30) names its chunks with the minutes of its offset.
    assert chunks.parse_time("2026-11-20T20-02-56+05-30") == datetime.fromisoformat("2026-11-20T14:32:56+00:00")
    assert chunks.parse_time("2026-11-20T11-02-56-03-30") == datetime.fromisoformat("2026-11-20T14:32:56+00:00")


def test_a_token_with_text_after_its_time_is_refused():
    with pytest.raises(ValueError, match="is not a time token"):
        chunks.parse_time("2026-11-14T10-00-00+01-00_crf35")


def test_a_chunk_s_time_is_its_last_token():
    # A name may hold an earlier time (a device or a copy named by one); the chunk's own is the last before the suffix.
    assert chunks.time_of(Path("Copy_2026-11-14T10-00-00_2026-11-14T11-00-00+00-00.avi")) == datetime.fromisoformat("2026-11-14T11:00:00+00:00")


def test_a_name_without_a_time_has_no_chunk_time():
    with pytest.raises(ValueError, match="has no time token"):
        chunks.time_of(Path("Camera-Pupil_x.avi"))
