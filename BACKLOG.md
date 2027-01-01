# Backlog

Changes considered and not made, with the reason, so they are not proposed again without a new one.

## Audit 2026-12-28 (/audit-rigs, full)

Changed:
- WorkflowData_Trials and WorkflowData_Events are UTF-8 (no byte-order mark), not ASCII; a date-like text in a settings file or a controller request stays as given (L1-M1, L1-I1).
- A Harp device's error names the device (`HarpDeviceErrors` in each piece), and says so when it was lost mid-run (L2-F2).
- `summarise-experiment` and `trial_log.read` say a trial row that does not fit its header, and a half-written last row (L4-M1).
- A Zapit still waits for `Zeroed` and skips 3 frames, so a beam still aimed is never in it (L2-L1).
- release.ps1's last line says "nothing was pushed" only when a workflow branch was held (L3-M1).
- A Harp glitch in a recording of 20 to 199 frame steps is found, not only in a longer one (L4-L1); Zapit conditions, twice-written config keys, a task model that fails to load and a mistyped `check-videos` folder are said (L3-L2, L4-L2 to L4-L4).
- Tests for a microphone that goes silent mid-run or is in use at Start (L4-M2).
- The Control harness's "device-throws" case no longer fails now and then with exit code -1073741819: its workflow could end before the harness read `ControlState.Current`.
- A Harp board that hangs with no serial error stops the workflow before Go and after it is a warning and one `HarpDeviceSilent` row, naming the board that hung (`HarpDeviceSilence`); the rig's clock, which the trials run on, stops the run after Go too, its warning and row first (L2-M1).
- The rig's clock frozen while its device's heartbeats go on is a warning and one `HarpClockFrozen` row each time; before Go the workflow goes on, after it the row comes first and then the stop, as for a hung clock (decided 30 Dec 2026).
- `patches\README.md` lists only what changes upstream code (L3-L3).

Open question: frames a triggered camera loses before its first delivered one shift every later harpTime (L2-L2). Counting from `FrameID` 0 is not the fix: four minutes after launch, a session's three cameras stood at `frameId` 12909117, so the counter does not start at 0 for a run. The fix needs a start value the camera gives, read on a rig first.

Not changed, do not raise again without new information:
- "neighbour(s)" in the Harp glitch note (L4-L5): chosen in #109, as an end frame has one neighbour and any other two.
- The manifest's `IsClosed` opening a file with `FileShare.None` (L1-I2): held for a moment, and no lost write is known.
- Main ahead of the last tag refusing update-workflows (L3-I1): by design.
- A malformed `syncChannel`, `penaltySoundChannel` or `syncGain` read as absent (L4-I1): the rig model types all three.
- A reward answered after the next trial's outcome (L4-I2): outcomes are seconds apart and answers take milliseconds.

## Audit 2026-12-17 (/audit-rigs, full)

Not changed, do not raise again without new information:
- T1 (lab modules imported inside functions) is the rig app's, another repository's, not this one's.
- L2-L4's other two lines (`KeepWindowOnTop.cs:39`, `ExpectedFiles.cs:206`): the accepted finding was the LED arena port's catches only.
- Open question for the maintainers, not declined: L3-M2 (update-workflows in two phases, in the setup tool's repository).

## Audit 2026-12-12 second run (/audit-rigs, changed repos and seams)

Not changed, do not raise again without new information:
- The second behaviour box's rig.yml as a fixture: its share file still holds CHANGE-ME placeholders; the model's refusal of them is already tested in `test_lab_rig.py`.
- The share's microphone comment "OpenRigs.Devices Microphone" (L4-L2) is in the B1, B2, G1 and G2 copies because they are byte copies; it changes here when the share's files change and are recopied.
- A desk test diffing the fixtures against the share: the share is not on CI and its path would break `test_lab_free.py`; the copies are dated instead.

## Audit 2026-12-12 (/audit-rigs, full, after the lib-coen-rigs cut-over and task values as lists)

Decided (12 Dec 2026, for 1.1.0):
- Q1 (a): `TrialConditions.Build` refuses a combination holding a NaN or infinite value (YAML `.nan` or `.inf`, which `TaskBlock` refuses in Python), naming the path, and `CombinationsJson` throws on one rather than write a bare `NaN` (`ANaNOrInfiniteTaskValueIsRefusedAtTheBuildAndByTheWriter`). Converted runs keep the text "NaN"; no reader changed.
- Q2: the unused upstream pieces are deleted, after a grep of every workflow repo and the lab's apps: LogVideo and LogRawVideo (with their test, docs page and the lint rule that refused them), FrameFlip, SyncQuad (with its docs page and the Python `SyncQuad` and `RandomFlip`), RandomInterval, CreateSoftwareEvent, ConvertByteArrayToString, CreateStepperMessage (CreateRepository was already gone). Kept: Hobgoblin and ScreenConfiguration, as the reaction-time tutorial is built on them (with the Python `HarpHobgoblin` and the copier template; deleting them is deleting the tutorial); WriteCalibrationArtefact, as the rig app's calibrations module names it as the artefact's format and calibration.md as the writer of an artefact made in Bonsai.

Not changed, do not raise again without new information:
- L2-L1 `components/video.py:85` "CoenRigs.Video's VideoEncoder.Read": right, `CoenRigs.Video` has an internal `VideoEncoder` with `Read` (the Rigs one is the rig.yml model class).
- L2-L4 the rig.yml fixtures' `$schema` line: the fixtures move after the share's rig.yml files do (they had drifted in their bodies; recopied byte for byte in the second run, below).
- L4-I3 the v6 manifest fixture's `CoenRigs.Records 0.1.1-example.1`: an example version, read by nothing.

## Audit 2026-12-10 (/audit-rigs, full)

Decided (11 Dec 2026):
- Q2 (L4-H1): a written rule only. speakers.md says to change the noise between sessions and check the first runs' manifests; no refusal at Start. Do not raise again without a mixed run found.
- Q3 (L4-M2): the manifest does not record package versions for now; the workflow commit pins them.
- Q1: the noise script on the server is `_make-background-noise.py`, so rigs no longer mirror it; it writes a temporary file and replaces.
- README's Python commands take `--all-extras`: without it the Zapit tests are not collected (636 tests, not 856).

## Audit 2026-12-04 (/audit-rigs, full)

Decided:
- Q10 (S5-M6, with claude-tools): decided 5 Dec 2026, "lib-open-rigs' BACKLOG": this BACKLOG takes the lines of claude-tools' `lib-open-rigs-backlog.md` that are still true (the last three sections, one block, "Audit rounds 1 to 3" to "Deferred leads"), and the open item that sat in the rig app's BACKLOG (removing `ApplyBalancePort` and `BalancePort`); claude-tools deletes that file and reverses the retired row.

## Audit 2026-12-03 (/audit-rigs, full)

Not changed, do not raise again without new information:
- L4-L4: `coen_rigs.zapit` reading rig.yml with a plain `safe_load`: the launch check reads the whole rig.yml through `rig_yaml.load` first, which refuses a duplicate key and a leading zero.

## Audit 24 Nov 2026 (not recommended)

- The agent's Zapit backstop skips while another Bonsai runs: not changed, as a running Bonsai may own the NI lines and zeroing them under it would fight it.
- No backstop for a Zapit-Bonsai workflow that dies before Ready (the agent marks it Zapit-Bonsai only at Ready): not changed, as before Ready no command has driven the lines, and ZapitDaq zeroes them when it opens.

## Audit 28 Nov 2026, Zapit-Bonsai and live view (not recommended)

- Tightening Go's laser limit to the laser rounded up to whole cycles (a task's TrialDraw adds a whole scan cycle through ZapitDaqTrial.FreeAfterLaserSeconds, up to one cycle more than a trial plays): not done, as the limit errs safe and C# is the one rule; the rig app's Python matches it, held by the shared Data\zapit-laser-limit-vectors.json (ZapitLaserLimitVectorTests), so a change here changes that file in both repos.

- Catching device errors in IgnoreCompletion (or swallowing them): not done, as a failed camera or board must stop the experiment with its message, and in Bonsai the device's own branch errors first anyway.
- Replacing IgnoreCompletion with stock operators, or moving it into LiveViewPlan generation or the sink side: not done, as Bonsai.Reactive has no Never source and one node per template at the source is the minimum.
- Gating IgnoreCompletion to Camera-Zapit only, or wrapping Report, LoggedRows and StreamController: not done, as wrapping every device is the general rule and those sources never complete.
- Reporting ended devices in `liveview`: not done, as a frozen tile is enough for a rare case and a report adds surface.
- Changing PackVideoMessage for Mono16 frames: not done, as the Zapit camera's Mono12 frames reach the live view as 8 bit (ZapitViewWhite scales them to the recording's fixed white); revisit if a camera piece streams Mono12 itself.
- Changing the live view's resize from Area to Linear: not done, as it saves 1.4 ms at 5 frames/s and loses the anti-aliasing.
- Stretching the Zapit frame again in the rig app: not done, as the rig app's video code documents the flicker that caused.
- Gen2 garbage collection every two frames from the per-frame 8-bit and crop images: left, as it is the normal Bonsai pattern and memory stays bounded.
- A smoothed top for the percentile stretch, and a fixed floor for dark frames: left, as real skull scenes show no flicker (0.2% swing on the rig) and MinTop keeps a dim skull visible. The percentile stretch was replaced by a fixed scale on 1 Dec 2026 (recordingWhiteCounts times viewWhiteMargin), CoenRigs.Zapit's ZapitViewWhite, which ConnectForTaskZapitDaq and ZapitCameraView run since 4 Dec 2026: no task keeps a copy.

## The Zapit camera alone, 4 Dec 2026 (not recommended)

- ZapitCameraView catches the camera's error twice by design: on ZapitCamera's own branch (ZapitCameraErrors, the message) and on Camera-Zapit.Frames' readers (OnErrorResumeNext), as Bonsai 2.9's PublishSubject passes its source's error to them. A second reader of Camera-Zapit.Frames in a workflow with ZapitCameraView must catch it too.
- Matching Mono8 truncation in the /16 grid scale: not done, as the offset is under half a count.
- Queuing crop requests so superseded ones are answered: not done, as the protocol has the agent send one at a time and resend on a timeout.
- Cropping with the camera's hardware ROI, or supporting packed Mono12p: not done, as ROI changes the stills' pixel frame (the pfs load breaks) and Mono12p is refused with a PixelFormat message.
- Rewording the crop and play grammar (`Ended 3 Ended`, the twice-echoed number in a malformed crop) or renaming the `Full Frame` stage: not done, as the agent parses it and two docs and the tests pin it.
- Dropping the Thread.Sleep(500) before the negative assert in ZapitSetupTests: left, as it can only false-pass.
- Another mW clamp, or a C# `CappedPowerMw` check, in ZapitPlay: not done, as ZapitDaq's per-sample volts check, LoadBank and Arm already bound the laser.
- Per-channel galvo limits beyond NI's range: not done, as nothing needs them.
- Making ZapitPlay refusals errors: not done, as steps keep the setup experiment alive, which is right.
- Zeroing from inside ConditionPlay on a killed workflow: not done, as the app's backstop already zeroes the lines.
- A TakeUntil on LaserOff's Zero: not done, as it must stay open after Go.
- Refusing Trigger on in the workflow unless a play is armed, or having Go clear the line with nothing armed: not done, as the agent gates it and sends LaserOff before Go, and a high line with the AO at 0 V drives nothing.
- Making the Aim metric drop "Aiming" when a play's Arm zeroes the beam: not done, as the error is in the safe direction and Go zeroes anyway.
- Wrapping ZapitPylonCapture's observer (and ZapitSetupCapture's input OnError handlers) in Observer.Synchronize: not done, as the lock would create a new deadlock with the setup gate and the race is harmless today.
- An observer that throws from OnCompleted or OnError on the monitor thread, and a swallowed OnNext exception: not guarded, as that breaks the Rx contract and AutoDetach zeroes the lines.
- Removing the monitor's Deliver: not done, as its events would wait for the next command.
- Replacing ZapitDaq's outbox with ObserveOn(EventLoopScheduler), or waiting for events under ZapitDaq's gate again: not done, as a command's events usually come inside its call (the monitor, polling every 1 ms, may deliver them itself, so a caller waits for them) and the gate wait reopens the LaserOff-during-a-grid deadlock.
- An unbounded ZapitDaq Dispose join: not done, as it risks the deadlock at stop it was meant to cure, and the lines are zeroed before the join.
- Removing Python `plan_play`'s ceiling and cycles checks because C# repeats them: not done, as the app needs the shortened plan before it sends anything and C# stays the authority.
- Removing the second validator (pydantic schema plus `rig_config`): not done, as this repo already validates twice, once for the editor schema and once at runtime.
- Hardening Python for inputs YAML and the library never produce (integers over 308 digits, non-dict combinations, `.inf`, a corrupted sample file or bank index, a null request, unchecked channel strings): not done, as the schema or C# already refuses them.
- Culture-neutral C# refusal messages: not done, as the lab culture is en-GB.
- Splitting `ZapitCameraSettings` into a separate crop type: not done, as it needs a second subject and more wiring.
- A per-kind map for ZapitDaq refusal text (`cannot LoadBank while Play Condition is armed`): not done, as the generic text over `command.Kind` is enough.
- Renaming the Play metric's `Ended <n> Ended`, or the `Zapit-Main.*` commands: not done, as they are agent-only and renaming churns the protocol and tests.
- Retitling task.py's ` in the Task's Own Parameters` and ` in Stage <label>` to lower case: not done, as the rig app's regex matches that exact text.
- Renaming "in Stage Stage Two" and replacing "trial 0" in Descriptions: not done, as they match `zapit_open_ended_laser` and `SetupTrial = 0`.
- Removing the unreachable `Trial 1 cannot arm while trial 0 still plays.`: left, as it is a harmless guard and Go zeroes an armed play first.
- Showing crop refusals to the operator, or putting operator steps in these docs: not done, as the grammar is agent-only and the app owns the steps (they go stale against the UI).
- Changing sample.py's "second point": not done, as the library cannot know the UI's name and the meaning is clear.
- Making LiveView keep aspect for every camera tile: not done, as it changes every tile and the rig app's crop-aspect logic.
- Gating StreamDevices' Camera-Zapit plan on the task file: not done, as it cannot be known at build time and IgnoreCompletion covers it.
- Line-length tidy of the new files (task.py, play.py): not done, as E501 is not enabled and the hunks follow their files.
- Re-using package versions .10, .6, .24 or `-Force` on the packaging scripts, or packing past build-package: not done, as a reused version leaves stale NuGet caches with old contents.
- A Devices release for a description-only schema edit: kept, as the generated code must match the schema, so every rig takes the new Devices.
- Moving app main's lib pin on its own: not done, as `sample_from_clicks` needs `second_ap_mm`, so the pin moves only with the rig app's Zapit branch merge.

## Audit 28 Nov 2026 evening, ending headless Bonsai (not recommended)

- Raising the teardown watchdog's 10 s or 60 s: not done, as the rig's stop to exit measured at most 4.7 s on a rig's runs (20 to 28 Nov) and 60 s is over twice ffmpeg's 26 s and the manifest's 25 s closes; only its message now says "slow or held up".
- Exiting with the intended code (TerminateProcess) when the watchdog's 3 s kill fires: not done, as Process.Kill's -1 only says the end was cut short, and the reason is already on stderr.
- Moving ZapitDaq's `Live.Remove` after Dispose's zeroing: not done, as a Dispose held on the experiment's gate is held by a command in an NI call, which the exit's zeroing could not get past either.
- Looser runner match for the watchdog (any `WorkflowRunner`): not done, as a false begin ends a healthy experiment and a missed one only delays the end.

## Re-audit 28 Nov 2026 night, ending headless Bonsai (not recommended)

- Sending a subscriber's exception to the workflow after Rx's `SafeObserver` has detached it: not done, as the detached observer forwards nothing; `ControlServer` now says so and its watchdog ends headless Bonsai after 10 s.
- Watching every live `ControlServer` in a process rather than the latest (two at once, on different ports): not done, as the latest one's watch, or its 60 s after a teardown done, already ends a process whose earlier server is held up, and one watch per live server would change which watch ends Bonsai, risking a healthy run ended.
- Bounding ZapitDaq's NI calls at exit with threads of their own: not done, as an NI call that never returns cannot be zeroed past, and the 3 s kill must stay; a device call that returns after the exit's 1 s gate wait now zeroes the lines again itself, and the exit waits 0.7 s more for the gate, once per exit (not again at the process's exit after the watchdog's BeforeExit), and zeroes them again under it (independent audit of #17, 29 Nov 2026).
- The 60 s message's wording ("held up by a thread that never ended", also printed for a slow close): not changed in this pass.

## Independent audit 29 Nov 2026, #17 (known limit)

- `ZapitDaq.Open()`'s guard (a Point past Handle's check writes nothing after the exit's zeros) is held by `APointPastHandlesCheckWritesNothingAfterTheExitsZeros`; the older test of that name is now `APointInFlightPastTheExitsWaitLeavesTheLinesAtZero`, which holds the end state after `ZeroIfExiting`.
- The shared laser-limit vectors grew from 205 to 261 (sample rates other than 100 kHz, per-condition laserToStimulus and response windows, a lead of 0 or below, a weight-0 laser over its own limit, every tail 0 at 50 kHz): Python and C# agreed on every one.

## Projector display in the live view, 4 Dec 2026 (open)

`ProjectorDisplay` publishes a small copy of what the projector shows on `Projector-Display.Data` (CoenRigs.Vision `CopyDisplay`, `rig.yml`'s `projector.liveView`), streamed as `Projector-Display.video`. Its OpenGL steps are tested in a hidden window on a known picture; nothing has run on a projector. A failure while copying is written once on stderr and ends the copies for the run, never the display; a `width` wider than the window is shrunk to it.
- Run `ProjectorDisplayTests` and `CopyDisplayTests` on a desk with a display before the release.
- Measure frame timing on one projector rig with the copy on and off before it goes to all rigs: the photodiode on the sync square, or the render loop's frame intervals, over a few minutes of a task each way, looking for frames dropped or late when a copy is taken, at 10 a second.
- The scene before the mesh mapping (`CopyScene`, `Projector-Scene.Data`, 1 Jan 2027) is a second copy on the same settings, half an interval after the first. Measure the frame timing three ways on one projector rig before its release: no copies, the display's only, both. The half interval between them is decided (1 Jan 2027; `CopyScene.Offset`). Two more things before that release, or app-rig-control's names check refuses every launch that uses `ProjectorDisplay`: `Scene` listed under `Projector` in `K:\config\device-dictionary.json`, and app-rig-control #260 (which reads `Projector-Scene.video`) on every PC.
- Not measured either: whether the read into the pixel buffer returns at once on the projector rigs' NVIDIA drivers (some drivers wait on a read into a buffer object), and how long the halving blits take on the GPU at 1920 x 1080.
- `CopyDisplayTests.ProjectorDisplayPublishesACopy_OfRigYmlsWidth_NoWiderThanTheWindow` (the whole display on a 64 px window: a 32 px copy arriving for `width: 32`, a 64 px one for the 480 left out) and `ProjectorDisplayTests.ProjectorDisplayRendersFrames_WithMeshAndGamma` open a window, so they have not been run here.
- The copy is taken after BonVision's `Gamma` shader's queued draws (`CopyDisplay.ShaderName`), which relies on Bonsai.Shaders 2.9 dispatching each shader's queue in order once the frame's chain has run; a Bonsai.Shaders or BonVision upgrade must rerun the test above.
- Backlog L2-M2: the projector window tests run each in a process of its own (`CoenRigs.Tests.OwnProcess`, which starts `src\OwnProcessHost`'s exe; `CoenRigs.Tests` stays a library, as Bonsai's `--lib` scan loads only DLLs), so a crash on the render thread fails that one test, quoting the exception, and the run goes on (`OwnProcessTests`). Whether a projector rig's Bonsai crashes there is still open, answerable from the Bonsai dumps already on two rigs.

## Sample registration margin, 26 Nov 2026 (open)

The real pair (`tests/zapit/data`, the two skull stills) registers on 33 to 36 ORB inliers on Windows and 32 on Linux CI, against `MIN_INLIERS` 30; its round trip is 19 um on Windows and 56 um on Linux (limit 25), with the same opencv lock. So a small change in the matched set moves the rigid fit by a few pixels, and `test_the_real_pair_registers_both_ways_and_the_round_trip_lands_within_25_um` is Windows-only until this is fixed. Candidates: more ORB features, or a subpixel refinement (ECC on the contrast-equalised stills) after the rigid refit. Either changes rig behaviour, so test it on a Zapit rig before merging, then drop the skip.

## Opto port, 26 Nov 2026 (open)

CoenRigs.Trials now names no opto system: `TrialLoop` runs any `IOptoSystem`, and each system's adapter is in `CoenRigs.Opto`, which depends on Trials and each driver (`CoenRigs.Zapit`). Left for later, each with its reason:
- **Neutral `opto*` trial columns** (`optoSystem`, `optoCondition`, ..., `optoDetail`, a fixed block): deferred. The `laser*` columns, `TrialTimes.Laser*`, `LaserTiming` and the event names `Arm`, `Trigger`, `LaserCap`, `LaserOff`, `TriggerOff` keep their names until then, so no task's row, schema or workflow changed with the port.
- **Logging still forks by system** (`TaskLogs` vs the adapter's `TaskLogsZapitDaq`): a per-system log include passed to `TaskLogs` would end the fork.
- **The lab task kit** (spouts, penalties, sounds, `ConditionedTrial`, `TrialOutcome`) is still in Trials, so Trials still depends on Devices; split it out when a second task family adopts the loop.

## Audit rounds 1 to 3, 16 Nov 2026 (not recommended)

- A held lick holding the trial start: not changed, decided 16 Nov 2026.
- Deleting the upstream includes and types no lab workflow uses: done 12 Dec 2026, for 1.1.0, except Hobgoblin, ScreenConfiguration and WriteCalibrationArtefact (see Audit 2026-12-12).
- Stopping the camera triggers (sending `StopCameras`): not done, as it needs firmware evidence first; no piece sends it.
- Renaming the PulseController and CameraTriggerController subjects: not done, as they are upstream files, unpatched.
- A runtime Kind check in RigDevice: not done, as the lint covers it.
- PulseCommands refusals on stderr: not changed, as they are adequate as they are.
- A build-time RigClock: not done, as it would blind the lint and the checks.
- Copier `template\`: kept, as it is upstream's and the tutorials depend on it.
- A share layout for `../shared/sounds`: not done, as nothing resolves rig-relative paths from the share's machines folder.

## Audit round 5, 17 Nov 2026 (not recommended)

- Wiring `side:` vs `name:`, the word Radial, SpoutsDefault and lickSpoutDefaultPosition, ul vs µl: settled or declined twice.
- LickStateLeft: not renamed, as tasks read the spout and it is the most-used subject.
- Upstream and SDK names (TriggeredSpinnaker ExposureTime and Gain, VideoDataFrame exposureTime, LicketySplit channel0, DIPort0 beside DI3, BehaviorBoard, hostnames): not changed, as they are not lab names.
- The hourly file suffix outside WorkflowData: not changed, as it is upstream's.

## Deferred leads, 16 Nov 2026 (open)

- A shared `SpeakerSet.AtLevel`: not urgent; when an arena needs it.
- The speaker check and test pattern moved into lib includes: arena work, and it needs hardware tests.

## Audit 2026-12-19 (/audit-rigs, full, with the backlog review)

Not changed, do not raise again without new information:
- `ZapitDaqTests`' exit bound made deterministic: the gate waits are Monitor.TryEnter on the wall clock; a scheduler seam would change ZapitDaq itself.
- Ending the spouts' 2 s stop delay early once `MotorStopped` has come ("Spouts out at the stop"): not worth a Control API change (19 Dec 2026).
- Replacing the hand-written `rig.yml` readers (Core's `RigDevices`, Audio's `SpeakerSet`) with the rig model: left until one breaks (19 Dec 2026).
- A `TapDevices` builder in place of the per-rig tap lists: not now (19 Dec 2026).
