"""One fit of an LED arena's tiles, the overhead camera's pixels to rig.yml's cm, each tile judged by where the others put
it (decided 19 Dec 2026: one shared fit). numpy alone: the one fit the rig app's LED map and the rig preflight's tile
check are to use, each moving to it with the release that carries it, so they judge a floor by one function.

`fit_places` fits an affine map (the preflight's, from tile centres alone) or a homography (the LED map's, from 5 complete
tiles: a lens tilted off the vertical sees a flat floor as a projective map). Tiles on or near one line, in rig.yml or as
the camera saw them (MIN_SPREAD), fix no fit and are refused, saying what to check."""

from __future__ import annotations

import math

import numpy as np

MIN_SPREAD = 0.05  # tiles fit in two dimensions only if their spread across their main line is this share of their spread along it
AFFINE_LEAST, HOMOGRAPHY_LEAST = 4, 5  # tiles a fit needs: an affine map has 3 unknowns an axis, a homography 8 in all
# The consensus counts tiles within this share of the place limit, not the whole of it: with the whole limit one affine
# map stretched across the floor takes in a row shifted one tile (row 1 one tile to the right, tile06 dark) and wins on
# count over the true map. The tiles it misses are taken back at the whole limit, so a tile a lens bends at the floor's
# edge is still judged at the whole limit (18 Dec 2026, 3000 simulated wrong layouts: misnamed 167 at the whole limit, 6
# at half).
CONSENSUS_SHARE = 0.5
CONSENSUS_TRIPLES = 5000  # at most this many triples of tiles are tried for the consensus (all 2300 of a 5 x 5 floor)


def on_a_line(points) -> bool:
    """Whether the points lie on or near one line, so a fit to them is undetermined or ill-conditioned."""
    points = np.asarray(points, float)
    if len(points) < 3:
        return True
    spread = np.linalg.svd(points - points.mean(axis=0), compute_uv=False)
    return len(spread) < 2 or spread[1] <= MIN_SPREAD * spread[0]


def on_a_line_words(count: int) -> str:
    """Why `count` tiles on one line fix no fit, and what to check."""
    return (f"the {count} tiles fitted lie on one line, in rig.yml or as the camera saw them, so the camera's view cannot "
            "be fitted: check rig.yml's xCm and yCm, and that the camera sees the whole floor")


def _normaliser(points: np.ndarray) -> np.ndarray:
    """Hartley's: the points' centroid to 0 and their mean distance from it to sqrt(2)."""
    centre = points.mean(axis=0)
    spread = np.sqrt(((points - centre) ** 2).sum(axis=1)).mean() or 1.0
    s = math.sqrt(2) / spread
    return np.array([[s, 0, -s * centre[0]], [0, s, -s * centre[1]], [0, 0, 1]])


def homography(source: np.ndarray, target: np.ndarray) -> np.ndarray:
    """The 3 x 3 homography taking each source point (n x 2) to its target, by the normalised DLT, H[2, 2] = 1. Raises
    ValueError for points that fix none."""
    a, b = _normaliser(source), _normaliser(target)
    s = np.c_[source, np.ones(len(source))] @ a.T
    t = np.c_[target, np.ones(len(target))] @ b.T
    rows = []
    for (x, y, _), (u, v, _) in zip(s, t):
        rows.append([-x, -y, -1, 0, 0, 0, u * x, u * y, u])
        rows.append([0, 0, 0, -x, -y, -1, v * x, v * y, v])
    _, singular, vt = np.linalg.svd(np.array(rows))
    # The DLT matrix is 2n x 9, of rank 8 where the points fix one homography (its null vector): the 8th singular value
    # is the one near 0 when they fix none (three of four on a line). With 4 points there are only 8 values, so the
    # second last is the 7th, which missed it.
    if singular[7] < 1e-9 * singular[0]:
        raise ValueError(on_a_line_words(len(source)))
    h = np.linalg.inv(b) @ vt[-1].reshape(3, 3) @ a
    return h / h[2, 2]


def affine(source: np.ndarray, target: np.ndarray) -> np.ndarray:
    """The least-squares affine map from source to target as a 3 x 3 matrix. Raises ValueError for points that fix none."""
    design = np.c_[source, np.ones(len(source))]
    if np.linalg.matrix_rank(design) < 3:
        raise ValueError(on_a_line_words(len(source)))
    solution, *_ = np.linalg.lstsq(design, target, rcond=None)
    return np.vstack([solution.T, [0, 0, 1]])


def apply(h: np.ndarray, points: np.ndarray) -> np.ndarray:
    mapped = np.c_[points, np.ones(len(points))] @ h.T
    return mapped[:, :2] / mapped[:, 2:3]


def consensus(source: np.ndarray, target: np.ndarray, limit: float) -> list[int]:
    """The most tiles one affine map places within `limit` of their rig.yml places, of the maps fixed exactly by each
    triple of tiles (ties to the smaller summed error): where the fit starts, so a wrong tile with the leverage to pull a
    least-squares fit (a corner swapped with the far corner, a row shifted with tiles dark) cannot. An affine map, not a
    homography: a camera's perspective over one floor moves a tile far less than `limit`, and 3 tiles fix one. Every
    tile when no triple fixes a map."""
    n = len(source)
    triples = np.array([(a, b, c) for a in range(n) for b in range(a + 1, n) for c in range(b + 1, n)], dtype=int)
    if len(triples) > CONSENSUS_TRIPLES:
        triples = triples[np.random.default_rng(0).choice(len(triples), CONSENSUS_TRIPLES, replace=False)]
    design = np.c_[source, np.ones(n)]
    systems = design[triples]  # (m, 3, 3): each triple's pixel centres
    fixed = np.abs(np.linalg.det(systems)) > 1e-9 * np.abs(design).max() ** 2
    if not fixed.any():
        return list(range(n))
    maps = np.linalg.solve(systems[fixed], target[triples[fixed]])  # (m, 3, 2): pixels to cm
    errors = np.linalg.norm(np.einsum("ij,mjk->mik", design, maps) - target, axis=2)  # (m, n)
    inside = errors <= limit
    score = inside.sum(axis=1) - np.where(inside, errors, 0).sum(axis=1) / (limit * n + 1)
    return [int(i) for i in np.flatnonzero(inside[int(np.argmax(score))])]


def fit_places(source: np.ndarray, target: np.ndarray, limit: float,
               model: str = "affine") -> tuple[np.ndarray, list[int], np.ndarray, bool]:
    """The fit of the tiles' pixel centres (source, n x 2) to their rig.yml cm (target, n x 2), judging each tile's place.

    The fitting starts from the most tiles one affine map through three of them places within CONSENSUS_SHARE of
    `limit` (`consensus`), with every tile the fit of those within `limit` taken back, until they settle, so one far-off
    tile cannot bend the start. Then a kept tile's place error is its distance from where the fit of the other kept tiles
    puts it (leave-one-out), and while the worst is over `limit` that tile is dropped and the rest refitted, keeping more
    than half the tiles (and the model's least); a tile not kept is judged by the fit of those kept.

    Returns (the fit on the tiles kept, pixels to cm as a 3 x 3 matrix; the kept indices; each tile's place error, NaN
    where leaving it out leaves no fit; whether a kept tile is still over `limit`, so no fit placing over half the tiles
    was found). Raises ValueError, saying what to check, for a centre or place that is not a number, fewer tiles than
    the model needs, or kept tiles on or near one line in rig.yml or as the camera saw them."""
    fit = homography if model == "homography" else affine
    least = HOMOGRAPHY_LEAST if model == "homography" else AFFINE_LEAST
    source, target = np.asarray(source, float), np.asarray(target, float)
    if not (np.isfinite(source).all() and np.isfinite(target).all()):
        raise ValueError("a tile's pixel centre or rig.yml place is not a number: check rig.yml's xCm and yCm")
    n = len(source)
    if n < least:
        raise ValueError(f"only {n} complete tiles, and a fit needs {least}")

    def flat(tiles) -> bool:
        return on_a_line(target[tiles]) or on_a_line(source[tiles])

    keep = list(range(n))
    floor = max(least, n // 2 + 1)
    if math.isfinite(limit) and n > floor:
        agreed = consensus(source, target, CONSENSUS_SHARE * limit)
        if len(agreed) >= floor and not flat(agreed):
            try:
                for _ in range(3):  # every tile the fit of the agreed places within the limit, until they settle
                    near = [int(i) for i in np.flatnonzero(
                        np.linalg.norm(apply(fit(source[agreed], target[agreed]), source) - target, axis=1) <= limit)]
                    if len(near) < floor or near == agreed or flat(near):
                        break
                    agreed = near
                keep = agreed
            except ValueError:  # the agreed fix no homography (a row and one tile off it): start from them all
                pass
    while True:
        if flat(keep):
            raise ValueError(on_a_line_words(len(keep)))
        h = fit(source[keep], target[keep])
        left_out = np.full(len(keep), np.nan)
        for k, i in enumerate(keep):
            others = [j for j in keep if j != i]
            try:
                left_out[k] = float(np.linalg.norm(apply(fit(source[others], target[others]), source[[i]])[0] - target[i]))
            except ValueError:  # the others fix no fit: this tile cannot be judged by them
                pass
        worst = int(np.nanargmax(left_out)) if np.isfinite(left_out).any() else -1
        over = worst >= 0 and left_out[worst] > limit
        if not over or len(keep) <= floor:
            break
        del keep[worst]
    error = np.linalg.norm(apply(h, source) - target, axis=1)
    error[keep] = left_out
    return h, keep, error, over
