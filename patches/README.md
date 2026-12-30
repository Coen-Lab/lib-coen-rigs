# What the lab packages change in upstream code

The lab packages are built from this repository's `src\`, all at the one version in `VERSION`, and ship inside the coen-rigs wheel of each release (`scripts\release.ps1`). Their IDs are `CoenRigs.*`, so a restore never confuses them with an upstream package. They grew from open-rigs' branch `rig-config-resolver` at `3788bfb` (the per-machine config operators `ResolveRigConfigDirectory`, `ReadRigConfig`, `ResolveRigFile`), upstream `main` merged at `f313716` (4 Nov 2026), and the changes below. This repository's own additions are not listed. open-rigs has published no release yet (ucl-open/ucl-open#12).

Upstream column: an issue where reported, else "Not reported".

| Package | Change | Upstream |
|---|---|---|
| Core | `ResolveRigFile` refuses a full path, naming its `Setting` | Not reported |
| Core | Upstream's calibration operators (`BuildCalibrationCurve`, `FitCalibrationCurve`, `LookupCalibration`, `PulseBurst`) replaced by `CalibrationCurve`, with `pulseGapMs` and `linearFit` (fits in Python), and `FirePulses` | Not reported |
| Devices | `PollBalance`: the prints' schedule starts once the tare is sent, not on a second timer; `RunningWheel`: the encoder in position mode, enabled then zeroed; `LicketySplit`, `LickSpoutStage`, `BehaviorBoard` and `SerialBalance` rewritten as device pieces on rig.yml's entries | Not reported |
| Core, Logging | `GroupByTime`'s `ChunkSize` 0, one chunk for the whole run, the default of every logger (`LogHarp`, `LogHarpDemux`, `LogData`, `LogVideoFfmpeg`), so a device writes one file a run, except `LogAudio`, 3 h a WAV (the most a 192 kHz WAV can hold under its 4 GB limit; rig.yml caps the microphone at 192 kHz), still one file for any real session; upstream's spec forbids turning chunking off | Not reported |
| Logging | Experiment folder `ses-<Session>_<DateTime>` (no `date-`; local time and UTC offset) in `LogController` | ucl-open/roadmap#37 |
| Logging | `CsvWriter`'s `AutoFlush`, `PublishRows`, `LoggedRows`, `ColumnNames`, and a `harpTime` first column for a Harp-timestamped record | Not reported |
| Logging | `JsonWriter`: a date-like text is written as it is, and the file is flushed at once | Not reported |
| Logging | `BinaryLogWriter` for `LogHarp` and `LogHarpDemux` in place of `MatrixWriter`, on a foreground thread so headless Bonsai stays open until each file is closed | Not reported |
| Streaming | Stream controllers on the task pool, so Stop cannot hang; `EncodeJpeg` (a JPEG at a set quality, as Bonsai.Vision's `EncodeImage` can run at quality 0), used by `PackVideoMessage` and the live view's templates; otherwise upstream's at the base commit | Not reported |
| Video | `TriggeredSpinnaker`: the region reset to full frame after binning; the chunk fields copied inside the camera callback; a new `ExposureTime` or `Gain` sent to the open camera, both per frame in `VideoChunkData`; `Name`, `CamerasOpen` once streaming, frame gaps filled | ucl-open/ucl-open#66, #67 |

`CoenRigs.Streaming` declares Bonsai.Dsp and Bonsai.Vision 2.9.0 and Bonsai.Scripting.Expressions 2.10.0; Bonsai restores only what a workflow's `Bonsai.config` lists, so a workflow on 2.8.0 runs it on its 2.8.0 assemblies.

The lab's pins differ from upstream's: every package and `.bonsai\Bonsai.config` on YamlDotNet 17.1.0 (upstream's Core on 16.0.0, open-rigs/open-rigs#41), and `.bonsai\Bonsai.config` on the workflows' Bonsai.Scripting.Expressions 2.10.0, System.Buffers 4.6.1, System.Memory 4.6.3, System.Numerics.Vectors 4.6.1 and System.Runtime.CompilerServices.Unsafe 6.1.2 (22 Nov 2026), so the lab's workflow update finds one third-party pin set across this file and every workflow.

## Upstream

The library no longer follows upstream (11 Dec 2026); the table records what differs, for anyone offering a change back.

## Proposed upstream

`TriggeredSpinnaker` `PixelFormat`: withdrawn; the lab adopted upstream's meaning (blank keeps the camera's stored format). Upstream's branch `triggered-spinnaker` carries the format (`518ca24`), the chunk copy inside the callback (`7a441c2`, ucl-open#67), the region reset after binning (`1d0b4a2`, ucl-open#66) and a start signal for the cameras (`6f81c6c`). Converging the two is open.
