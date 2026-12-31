# coen_rigs.zapit

The Zapit maths without hardware, Qt or sockets: transforms, scanner and laser fits, waveforms, conditions files, the atlas, the bank builder, per-experiment scanner calibration, the sample (clicks and registration) and the rig.yml `zapit` reader.

It is the `zapit` extra of this package: `uv sync --extra zapit` (numpy, scipy, opencv-python). The core installs without it, and nothing outside `src/coen_rigs/zapit/` imports it (`tests/zapit/test_zapit_layering.py`). It moved here from the Zapit app's `lib_zapit/` folder at commit 9dbb1af of that repo (version 0.1.0 there); its import name was `lib_zapit`.

Tests: `uv run pytest tests/zapit -n auto`.

## Modules

| Module | Public functions |
| --- | --- |
| `rig_config` | `read_rig_zapit(rig_yml, require=True) -> ZapitRigConfig \| None`, `ZapitRigConfig.from_dict(block)`, `ZapitRigConfig.laser(fit=None)` |
| `safety` | `max_control_volts(laser, ceiling_mw)`, `laser_volts(laser, mw, ceiling_mw)` |
| `scanner` | `with_found_area(settings, still)` and `with_rectangle_area(settings, (u0, v0, u1, v1))` -> (settings with the grid kept on the target less the buffer, or None and why), `grid_points_mm(settings)`, `calibration_plan(settings, laser, ceiling_mw) -> ScanPlan` (at `calibration_power_mw`, 2 mW by default, capped by `ceiling_mw`), `fit_scanner(plan, frames, backgrounds, settings) -> ScannerFit`, `fit_scanner_run(plan, folder, settings)`, `accuracy_plan(settings, fit, laser, ceiling_mw) -> ScanPlan`, `measure_accuracy(plan, frames, backgrounds, settings) -> Accuracy`, `measure_accuracy_run(plan, folder, settings)`, `load_frames(folder)`, `save_frames(folder, points, backgrounds)`, `ScannerSettings.from_rig(rig, image_size, roi_offset_mm, **grid)`, `ScannerFit.to_dict()` (the experiment's record: strict JSON, with its `mapping` and `scanner_fit_hash`), `mapping_from_record(record)` (the mapping back from that record alone) |
| `sample` | `sample_from_clicks(bregma_px, second_px, settings, second_ap_mm) -> Sample` (the second point a midline atlas AP the caller gives, MATLAB Zapit's refAP; no lambda), `register_sample(reference_image, reference_sample, image, settings) -> Registration`, `skull_mask(img)`; constants `MIN_INLIERS = 30`, `MIN_CORRELATION = 0.6`, `MAX_ROTATION_DEG = 20` (and the other tunables) at the top of `sample.py` |
| `bank` | `build_bank(conditions_path, out_dir, mapping, laser, ref_stereotaxic, ref_sample, blanking, sample_rate, ceiling_mw, powers_mw=None, stamp=None) -> (json_path, bin_path)`, `read_bank(json_path) -> (index, BankData)`, `assemble(index, data, condition, laser_on, power_mw, n_cycles)` (the reference for the node), `find_variant` |
| `play` | `plan_play(index, condition, ceiling_mw, buffer_seconds, task_seconds=None, power_mw=None) -> PlayPlan` (raises `PlayRefused`), `play_problem(*, went, laser_disabled, bank_loaded, sample_accepted, busy=False, playing=False, unknown=False) -> str`, `ConditionPlay` (one Play Condition at a time, on its own thread) |

`ceilingMw` caps every volts value handed out (bank, calibration and accuracy grids). The laser is off at `safety.laser_off_volts`: its 0 mW volts (the laser curve, or rig.yml's linear line), never above 0 V (one rig: -0.04 V, where 0 V is about +0.4 mW); the bank's laser-off samples sit there and its index records it as `laser_off_volts`, which ZapitDaq writes on every zero once the bank is loaded. **`ceilingMw: 0` means the laser is disabled**: no laser volts value is above 0 V (bank laser blocks null, at the off level; calibration and accuracy grids 0 V), and `staircase_volts(..., ceiling_mw=0)` raises `PermissionError`. The laser-curve staircase alone bypasses a non-zero ceiling, and `staircase_volts` raises `PermissionError` unless `test_subject=True`.

## rig.yml `zapit` block (the reader's fields)

Required: `device`, `galvoXChannel`, `galvoYChannel`, `laserChannel` (AO lines), `ledChannel` (an AO line held at 0 V, open so that the card's shared output buffer is split four ways), `photodiodeChannel` (AI), `triggerChannel` (PFI), `sampleRate`, `laserMinMaxMw` (rising pair), `laserMinMaxControlVolts` (rising pair), `ceilingMw` (0 or above; 0 = laser disabled), `micronsPerPixel`, `voltsPerPixel`, `camera: Camera-Zapit` (exactly that: the camera is rig.yml's `camera: zapit:` entry, `discriminatorType: PylonCamera` with `serialNumber`, `pfsPath` and `recordingWhiteCounts`). Optional: `calibrationPfsPath` (default `calibration/Zapit-Calibration.pfs`, relative to rig.yml's folder), `viewWhiteMargin` (0 < x <= 100, default 1.0), `invertXScanner`, `invertYScanner` (default false). `ledChannel` is reserved: ZapitDaq opens it in every task and writes it 0 V, so nothing else may be wired to it, and removing the key stops ZapitDaq (the masking light is lit by the Behavior board's `ZapitTrigger` line, not by this line). The camera may be written before the NI card: `camera` without `device` is valid, and every check that needs the card waits for `device`. `ZapitRigConfig.from_rig` reads the whole rig.yml and resolves the entry (`ZapitRigConfig.camera`); a block of the shape before 4 Dec 2026 (`camera` a mapping) is refused, naming the move. A trial's length is the task's alone: its Zapit trial buffer, its shortest laser trigger to the next less the conditions file's ramp-down and the arm time (`coen_rigs.opto.zapit_trial_seconds`), at most `ZapitBank.LongestTrialSeconds` (60 s, a memory bound); the retired `maxTrialSeconds` is an unknown key. Numbers must be finite. Unknown keys (including the retired `safetyGate`, and `earlyStopLeadSeconds` and `triggerFilterSeconds`, now lib-coen-rigs constants), a missing field and a bad value are refused with the field named. No block is `None` with `require=False` (a desk, a rig with no Zapit).

## Frame folders (scanner calibration and Measure Accuracy)

One folder per run (`runs\zapit-scanner\<run>\` for the fit, any folder for accuracy), lossless grey PNG, 8 or 16 bit, the ROI image as the camera delivers it:

- `point_<index>.png`: the frame saved after moving to plan point `index` (0-based, into `ScanPlan.points_mm`; zero padding free, the writer uses 4 digits). A missing index counts as a missed point.
- `background_<k>.png`: laser-off frames, `k` = 0..3 (4 frames; the background is their per-pixel maximum, and their flicker sets the dimmest spot accepted).

The workflow's steps: write `ScanPlan.volts[i]` to the galvos, laser at `ScanPlan.laser_volts` (laser off for the backgrounds), skip 3 frames (`SKIP_FRAMES`), save one frame. The first background set is taken with the beam at point 0, laser off.

## Bank files

`Settings_ZapitBank_<DateTime>.json` (index) and `.bin`. The bin is float32 little-endian: a **scan section** of `scan_rows` x 2 (galvo X, galvo Y, interleaved) followed by a **laser section** of `laser_rows` x 1 (control volts). Offsets and lengths are in rows of their own section. Identical blocks are stored once, so a real task's bank (8 conditions of 1 or 2 points, one power, a 0.5 s ramp, 40 Hz, 100 kS/s) is about 0.65 MB; the laser ramp tail is one column and shared by conditions alike in points, ramp and ephys.

Index fields: `version` (3), `lib_zapit` (the code that built it: `<version>+g<commit>`, `-dirty` for local edits, as the version never moves; the key keeps its old name), `conditions_name`, `conditions_sha256`, `bin` (file name), `sample_rate`, `modulation_hz`, `ceiling_mw`, `blanking_times_ms` (blanking time, onset and offset shift, as used), `scan_channels`, `dtype`, `layout`, `scan_rows`, `laser_rows`, `hashes: {scanner_fit, laser_curve, sample, bin}` (the `bin` hash is the sha256 of the file), and `conditions[]`:

- `condition` (1-based), `points_mm` (the workflow's draw points, sample mm), `stereotaxic_mm`, `n_points`
- `scan_cycle {offset, length}`: one modulation cycle, scan section (L = length rows)
- `variants[]`: `laser_on`, `power_mw` (0 for laser off), `capped_power_mw`, `power_capped`, `laser_cycle {offset, length: L} | null`, `laser_tail {offset, length} | null`, `tail_cycles` (ramp length in cycles; 0 = no ramp), `tail_replaces` (0, or 1 when there is no ramp)

A `null` laser block means zeros. A trial of N cycles has `n_body = N*L - tail_replaces` body rows and `tail_rows = tail_cycles*L` (1 when `tail_cycles` is 0). Build the buffer, 3 channels: scan X, Y = `scan_cycle` tiled `N + tail_cycles` times, cut to `n_body + tail_rows`; laser = `laser_cycle` tiled N times cut to `n_body`, then `laser_tail` (zeros where null). The node only selects, tiles and concatenates; `bank.assemble` is the same in Python and `tests/zapit/test_zapit_bank.py` holds it equal to the app's `Zapit.trial_waveforms`.

## Bank records and `source()`

The index's `lib_zapit` value names a Zapit-app commit for a bank built before a consumer moved to this package, and a commit of this repository after. Readers check presence only. `source()` gives a wheel install's full version (`1.0.0` for a release, `1.1.0.dev0+gab12cd3` for a dev build), the commit from the installed distribution's `direct_url.json` (PEP 610) when the package was installed from git, and `git rev-parse` only in an editable or source checkout (the version alone when no checkout tracks the folder or git is not on the PATH; a git that does not answer in 60 s raises rather than leave a version that did not run).

## The contract fixture

`tests/zapit/data/contract_expected.npz` is a frozen record: it was made at commit 9dbb1af of the Zapit app by its `make_contract_fixture.py`, which needed that app's `Zapit` class and was not moved. Its LED column was cut when the DAQ stopped driving one, every other value unchanged. A change to how a trial is built regenerates it from `bank.assemble` itself, deliberately. `src/CoenRigs.Zapit.Tests/Data/make_fixture.py` turns it into the C# tests' fixture: `uv run python src/CoenRigs.Zapit.Tests/Data/make_fixture.py tests/zapit`.

## Licence

`coen_rigs.zapit` is LGPL-2.1-only, upstream's terms (`LICENSE` in this folder), not this repository's BSD-3-Clause. Its transforms, waveforms and calibration scheme are ports of [Zapit-Optostim/zapit](https://github.com/Zapit-Optostim/zapit) by Maja Skretowska and Rob Campbell (SWC), whose `LICENSE` is LGPL-2.1 and whose source headers grant no "or later". Decided by the repository maintainer, 26 Nov 2026: keep upstream's terms rather than relicense, as only upstream's authors can grant more.
