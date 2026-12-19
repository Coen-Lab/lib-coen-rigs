"""coen_rigs.devices.led_arena_fit on tile centres: the floors the rig app's LED map tests sweep (5 by 5 tiles 10 cm
apart, seen by a slightly tilted camera), swapped, shifted, too few or on one line. Ported from the rig app's
test_led_map (decided 19 Dec 2026: one shared fit)."""

from __future__ import annotations

import numpy as np
import pytest

from coen_rigs.devices import led_arena_fit as fitting
from coen_rigs.devices.led_arena_fit import (
    AFFINE_LEAST,
    HOMOGRAPHY_LEAST,
    apply,
    consensus,
    fit_places,
    on_a_line,
    on_a_line_words,
)

LIMIT = 5.0  # half the lab's 10 cm tile pitch, the LED map's and the preflight's place limit
CENTRES = np.array([(5 + 10 * (t % 5), 5 + 10 * (t // 5)) for t in range(25)], float)  # rig.yml's tile01 to tile25, cm


def straight(cm: np.ndarray) -> np.ndarray:
    """A camera over the floor, 9 px a cm, tilted a little (a 5% perspective across the floor)."""
    w = 1 + 0.001 * cm[:, 0]
    return np.c_[(95 + 9 * cm[:, 0]) / w, (15 + 9 * cm[:, 1]) / w]


def steep(cm: np.ndarray) -> np.ndarray:
    """A camera tilted far more: a 25% perspective across the floor."""
    w = 1 + 0.005 * cm[:, 0] + 0.002 * cm[:, 1]
    return np.c_[(95 + 9 * cm[:, 0]) / w, (15 + 9 * cm[:, 1]) / w]


def seen(wired: dict[int, int] | None = None, camera=straight) -> np.ndarray:
    """Each tile's pixel centre, tile i lit at tile wired[i]'s place (a strip wired other than rig.yml says)."""
    wired = wired or {}
    return camera(CENTRES[[wired.get(t, t) for t in range(len(CENTRES))]])


def over(error: np.ndarray) -> set[int]:
    return {int(i) for i in np.flatnonzero(error > LIMIT)}


@pytest.mark.parametrize("model", ["homography", "affine"])
def test_a_whole_floor_fits_every_tile_in_its_place(model):
    h, keep, error, still_over = fit_places(seen(), CENTRES, LIMIT, model)
    assert keep == list(range(25)) and not still_over
    # The homography is exact for a tilted camera; the affine map is off by the perspective, well under the limit.
    assert error.max() < (1e-6 if model == "homography" else 1.0)
    assert np.allclose(apply(h, seen()), CENTRES, atol=1e-6 if model == "homography" else 1.0)


@pytest.mark.parametrize("a, b", [(6, 7), (6, 12), (0, 24)], ids=["neighbours", "diagonal", "corners"])
@pytest.mark.parametrize("camera", [straight, steep], ids=["straight", "steep"])
def test_two_tiles_swapped_are_the_two_named_however_far_apart(a, b, camera):
    """Each tile is judged by the fit of the others (leave-one-out) from a consensus start, so a swapped pair, even the
    far corners with all the leverage, cannot pull the fit onto themselves."""
    _, keep, error, still_over = fit_places(seen({a: b, b: a}, camera), CENTRES, LIMIT, "homography")
    assert over(error) == {a, b} and a not in keep and b not in keep and len(keep) == 23 and not still_over
    assert all(error[t] < 0.1 for t in keep)


@pytest.mark.parametrize("dark", [None, 5], ids=["row-shifted", "row-shifted-one-dark"])
def test_a_shifted_row_is_named_not_the_row_below_it(dark):
    """Row 1 each one tile to the right (a firstLed off by a tile), tile06 dark or not: CONSENSUS_SHARE keeps one affine
    map stretched across the floor from taking in the shifted row, so tile07 to tile10 are not named."""
    wired = {t: t + 1 for t in range(5)}
    lit = [t for t in range(25) if t != dark]
    _, keep, error, _ = fit_places(seen(wired)[lit], CENTRES[lit], LIMIT, "homography")
    named = {lit[i] for i in over(error)}
    assert {0, 1, 2, 3} <= named and not named & {6, 7, 8, 9}
    assert all(lit[k] not in {0, 1, 2, 3} for k in keep)
    assert [round(float(error[lit.index(t)]), 1) for t in range(4)] == [10.0] * 4


def test_three_tiles_wired_round_in_a_ring_are_the_three_named():
    _, _, error, still_over = fit_places(seen({8: 12, 12: 18, 18: 8}), CENTRES, LIMIT, "affine")
    assert over(error) == {8, 12, 18} and not still_over


def test_a_tile_rig_yml_puts_in_the_wrong_place_is_named():
    centres = CENTRES.copy()
    centres[12] = (65, 25)  # tile13 40 cm right of where the camera sees it
    _, keep, error, _ = fit_places(seen(), centres, LIMIT, "homography")
    assert over(error) == {12} and 12 not in keep and round(float(error[12]), 1) == 40.0


@pytest.mark.parametrize("model, least", [("affine", AFFINE_LEAST), ("homography", HOMOGRAPHY_LEAST)])
def test_fewer_tiles_than_the_model_needs_are_refused(model, least):
    tiles = [0, 1, 5, 6, 12][:least]
    fit_places(seen()[tiles], CENTRES[tiles], LIMIT, model)
    with pytest.raises(ValueError, match=f"only {least - 1} complete tiles, and a fit needs {least}"):
        fit_places(seen()[tiles[:-1]], CENTRES[tiles[:-1]], LIMIT, model)


def test_tiles_on_or_near_one_line_are_refused_saying_what_to_check():
    row = list(range(5))
    with pytest.raises(ValueError) as refused:
        fit_places(seen()[row], CENTRES[row], LIMIT, "homography")
    assert str(refused.value) == on_a_line_words(5)
    assert str(refused.value).endswith("check rig.yml's xCm and yCm, and that the camera sees the whole floor")
    bent = np.array([(5 + 10 * t, 5 + 0.2 * (t % 2)) for t in range(5)], float)  # five centres 0.2 cm off one line
    with pytest.raises(ValueError, match="lie on one line, in rig.yml or as the camera saw them"):
        fit_places(straight(bent), bent, LIMIT, "homography")
    corners = [0, 1, 2, 3, 4, 5, 9]  # rows 1 and 2's ends: a plane
    assert not fit_places(seen()[corners], CENTRES[corners], LIMIT, "homography")[3]


def test_on_a_line_takes_the_spread_across_against_the_spread_along():
    assert on_a_line([(0, 0), (1, 1)])  # two points fix no plane
    assert on_a_line([(0, 0), (10, 0), (20, 0.5)])
    assert not on_a_line([(0, 0), (10, 0), (20, 2)])


def test_the_consensus_is_the_most_tiles_one_map_through_three_places_within_the_limit():
    pixels = seen({0: 24, 24: 0})
    agreed = consensus(pixels, CENTRES, LIMIT / 2)
    assert 0 not in agreed and 24 not in agreed and len(agreed) == 23
    line = np.array([(t, 0) for t in range(5)], float)
    assert consensus(line, line, 1.0) == list(range(5))  # no triple fixes a map: every tile


def test_a_two_row_floor_with_four_tiles_wrong_names_them_not_a_line():
    """The independent review of 19 Dec 2026: a 2 x 5 floor, four of row 1's tiles wrong in rig.yml, where the consensus
    agrees on row 2 and one tile off it, which fix no homography: the fit starts from every tile, as before the fit
    moved, and names the wrong tiles, not "the 6 tiles fitted lie on one line"."""
    cm = np.array([(5 + 10 * (t % 5), 5 + 10 * (t // 5)) for t in range(10)], float)
    pixels = 12 * cm + 40
    typed = cm.copy()
    typed[[0, 1, 2, 3]] = [(25, 45), (5, 35), (45, 35), (15, 55)]
    _, _, error, still_over = fitting.fit_places(pixels, typed, 5.0, "homography")
    named = {int(i) for i in np.flatnonzero(error > 5.0)}
    assert not still_over and {2, 3} <= named and not named & {5, 6, 7, 8, 9}


def test_five_perfect_tiles_fit_with_none_over_and_four_with_three_on_a_line_fix_no_homography():
    """The independent review of 19 Dec 2026: with four points the DLT matrix is 8 x 9, so the SVD gives 8 singular
    values and a rank deficit shows in the 8th, not the second last; four corners and the centre, each corner judged by
    three on a diagonal, gave 6 to 11 cm and no fit placing over half the tiles."""
    cm = np.array([(5, 5), (45, 5), (5, 45), (45, 45), (25, 25)], float)
    pixels = 12 * cm + 40
    _, keep, error, still_over = fitting.fit_places(pixels, cm, 5.0, "homography")
    assert keep == [0, 1, 2, 3, 4] and not still_over and np.nanmax(error) < 1e-6
    assert np.isnan(error[:4]).all()  # three of the other four on a diagonal: a corner cannot be judged by them
    with pytest.raises(ValueError):
        fitting.homography(pixels[1:], cm[1:])


def test_a_centre_or_place_that_is_not_a_number_is_refused_as_a_value_error():
    cm = np.array([(5 + 10 * (t % 3), 5 + 10 * (t // 3)) for t in range(9)], float)
    for bad in ("pixels", "places"):
        pixels, places = 12 * cm + 40, cm.copy()
        (pixels if bad == "pixels" else places)[4, 0] = np.nan
        with pytest.raises(ValueError, match="is not a number"):
            fitting.fit_places(pixels, places, 5.0, "affine")
