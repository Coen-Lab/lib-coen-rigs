# Backlog

Changes considered and not made, with the reason, so they are not proposed again without a new one.

## Audit 2026-12-17 (/audit-rigs, full)

Changed (the C#, the `.bonsai` include and `coen_rigs` text reach rigs only with the next release, a minor one: `LedArenaPort.ReadySeconds` is a new property):
- L2-H1: `LedArenaPort.ReadySeconds` (default 10, in `LedArena.bonsai`): a board that sends no ready line in time (a portName that is another device, no sketch) stops the workflow naming the piece, rig.yml's portName, the seconds and the last line it sent, not ReadyGate's 180 s watchdog (`ABoardThatNeverSaysReadyStopsTheWorkflowNamingThePortAndItsLastLine`). `LedArenaLink`'s constructor takes the port name and the ready time.
- L2-M1: the port-will-not-open refusal was already reached by `PiecesSubscribeTests.LedArena` (COM97); it now also checks the PC's ports are named.
- L2-L2: TrialLoop's summary and `trial-loop.md` say an input sent from inside a rules call is taken at once (`AGateClosedFromInsideTheDrawHoldsTheTrialItDraws`).
- L2-L3: `ZapitSetupCapture`'s timeouts run on an internal `Timers` scheduler; `FramesInTimeKeepTheRunGoing` runs on a virtual clock.
- L2-L4 / T3: `LedArenaPort.cs`'s two empty catches at the end carry their reason. L2-L5: `KeepAliveMs`'s comment and `led-arena.md` say the 700 ms holds while the events' subscribers return promptly.
- L3-M1 (the dry-run half): `release.ps1 -DryRun` runs update-workflows' rehearsal (`-DryRun -TestWheel <wheel> -LibCoenRigs`) after the build and says "a release would stop here" when it fails, then prints `refresh-local-clones.ps1 -DryRun`'s plan (`test_a_dry_run_rehearses_the_workflow_update_on_its_wheel_and_prints_the_refresh_s_plan`).
- L3-M1 (the real-release half), on the release owner's word (17 Dec 2026, Q7): a real `release.ps1` runs the same rehearsal after the build and before `git tag`, and a failure stops it with nothing tagged or pushed; one copy of the code serves both. Dropped on the release owner's word (18 Dec 2026): the real update-workflows checks every workflow again and commits none that fails, so the rehearsal was a duplicate; a real release now ends non-zero naming each workflow left unmoved (`test_a_real_release_does_not_rehearse_and_builds_without_nuget_s_cached_copy_of_its_version`).
- L3-L2: a Bonsai whose path cannot be read skips only the clone whose `.bonsai\Bonsai.exe` is in use, not every clone; `COEN_RIGS_REFRESH_TEST_BONSAI` is the tests' seam (`test_the_refresh_skips_a_clone_bonsai_runs_from_and_one_unreadable_bonsai_skips_only_its_own`).
- L3-L5: `-Bump`'s comment and CONTRIBUTING say a finishing run still needs it and ignores it.
- L4-L1: `quietWaitSeconds`' shared description names the trial loop's start gate. Each trial-loop task holds a copy in `schemas\trial-columns.yml` that its `test_trial_columns` compares (the release dry run's rehearsal caught three failing), so `regenerate-trial-columns` (`regenerate_shared_descriptions`) rewrites a task file's shared descriptions, and nothing else, from the installed coen-rigs; the setup tool's update-workflows runs it at each pin move, in the same commit (`test_a_task_s_shared_descriptions_are_regenerated_in_place_and_nothing_else`). L4-L2: the projector live view's `rate` says "at most 60", schema and `LabRig.Generated.cs` regenerated.
- L3-L1, on the release owner's word (17 Dec 2026): the 90-minute rule is gone, with `Get-ReleaseRefusal` and `release.ps1 -Force`; a release passes update-workflows only `-LibCoenRigs`, and `Get-UpdateWorkflowsRefusals` asks for `-LibCoenRigs`, `-DryRun` and `-TestWheel` in place of `-Force`.
- S4-M1 / L3-M3: `fixtures\rig-yml\{B1,B2,G1,G2}.yml` recopied byte for byte from the share on 17 Dec 2026 (they had been edited by hand on 14 Dec); the docstrings say they are recopied, never edited, whenever the model changes a key; the Python and C# fixture tests expect the first blue rig's Zapit and the sync square's height 40; `test_lab_free.py`'s counts follow the real files.

Not changed, do not raise again without new information:
- T1 (lab modules imported inside functions) is the rig app's, another repository's, not this one's.
- L2-L4's other two lines (`KeepWindowOnTop.cs:39`, `ExpectedFiles.cs:206`): the accepted finding was the LED arena port's catches only.
- Open questions for the maintainers, not declined: L2-L1 (a frame replaced while another is in flight leaves no trace in the frame log), L3-L4 (the nightly CI packs the wheel and runs its check), L3-M2 (update-workflows in two phases, in the setup tool's repository).

## Audit 2026-12-12 second run (/audit-rigs, changed repos and seams)

Rigs run 1.1.0 for Monday's recordings, so nothing a workflow runs changed: no package source, no `coen_rigs` runtime code, no version.

Changed (fixtures, tests, a check script and docs):
- S4-H1 / L2-M1 / L3-M1: `fixtures\rig-yml\{B1,B2,G1,G2}.yml` recopied byte for byte (Copy-Item) from the share's machines folder on 12 Dec 2026; they had drifted in their bodies (Motor0 `reversed: true` on two rigs, the blue rig's Zapit camera and `zapit` block, the green rig's replacement board, the `microphone:` blocks, DO3 unused on the green rigs). The docstrings say when and how they were taken rather than that they equal the share. `test_every_fixture_loads` and `test_the_copies_keep_a_reversed_motor_the_zapit_camera_and_a_microphone` (Python), `EveryFixtureDeserializes` and `TheCopiesKeepAReversedMotorTheZapitCameraAndAMicrophone` (C#, `RigZapitTests`) load every fixture through the real models and fail if a copy loses those fields. `B2-both.yml`'s first line says it is a test input, not a copy. No other repo holds a copy of these fixtures.
- L3-L2: `scripts\check-config-schemas.py` refuses a NaN or infinite value anywhere in a config file, naming its path, as the build does at Go (`test_a_nan_or_infinite_value_fails_naming_its_path`).
- L2-L1 (this repo's docs): `log-video-ffmpeg.md` says the `.avi` reading is for older runs, LogVideo deleted in 1.1.0; `specs\logging.md` no longer lists an `.avi` among this library's writers. L1-L1: the first run's Setup.ps1 line says the workflow repos carry it.

Questions (shipped code: for 1.2.0, after Monday's recordings):
- L2-L1 `src\coen_rigs\video\video_frames.py:3,45` still name LogVideo as a current writer. Line 3: "A camera logs <Device>/<Device>_<time>.mkv (CoenRigs.Logging's LogVideoFfmpeg); a run from before 1.1.0 may hold .avi (LogVideo, since deleted), each with a .csv". Line 45: "# The frame counter's column: FfmpegVideoWriter's, LogVideo's (runs before 1.1.0; Bonsai member paths), then old behaviour-box CSVs'." Line 5 stays (the reason older AVIs are counted).
- L4-M1: a number field holding the text `NaN`, `Infinity` or `1e400` stops at Go with "Exception during deserialization", no field named (only reachable by hand-editing the run's task copy; the rig app refuses all three at launch). Smallest fix: `TaskYaml.Read` (`CoenRigs.Core\TaskFiles.cs:72`) rethrows a YamlException with its inner exception as "line L, column C: <inner message>", with a TrialConditionsTests case expecting "line". Recommendation: 1.2.0.
- L4-L1: a task-level NaN is reported once per condition, each blamed on that condition. Smallest fix: in `TrialConditions.Build`, check the task's own leaves (less trialConditions) once before the loop and leave those paths out of each combination's `NotFinite`; test: a task-level `.nan` with two conditions gives one problem. Recommendation: 1.2.0.
- All three went into 1.2.0: `video_frames.py` lines 3 and 45 as worded above; `TaskYaml.Read` names "line L, column C: <reason>" (`AValueThatDoesNotConvertNamesItsLineAndColumn`); a task-level NaN is one problem, by its path (`ATaskLevelNaNIsNamedOnceWithoutACondition`).

Not changed, do not raise again without new information:
- The second behaviour box's rig.yml as a fixture: its share file still holds CHANGE-ME placeholders; the model's refusal of them is already tested in `test_lab_rig.py`.
- The share's microphone comment "OpenRigs.Devices Microphone" (L4-L2) is in the B1, B2, G1 and G2 copies because they are byte copies; it changes here when the share's files change and are recopied.
- A desk test diffing the fixtures against the share: the share is not on CI and its path would break `test_lab_free.py`; the copies are dated instead.

## Audit 2026-12-12 (/audit-rigs, full, after the lib-coen-rigs cut-over and task values as lists)

Changed (Python, tests, docs, comments and metadata; the `.bonsai` Description and the `.csproj`/`.cs` text reach rigs only with the next release):
- L4-M1: `performance()` decides go/no-go from `go`/`noGo` targets only, so a `noReward` probe in a two-spout run no longer makes its response rate NaN in `summarise-experiment` (test `test_a_no_reward_probe_in_a_two_spout_run_keeps_its_response_rate`).
- L4-M3 / S5-M3: `trial_log` says a converted run's combinations table holds a value not known as the text "NaN" (read as NaN by `check`) and that `read` gives `task.` values as the table holds them (numbers, "mute", "NaN"); a test holds a row in that exact form. `read` is not changed: converting would change what readers get.
- L3-M1: the template's `.bonsai\Setup.ps1` refuses `UV_PROJECT_ENVIRONMENT` with a sentence naming it (test in `test_copier_template.py`); all seven workflow repos carry it since 12 Dec 2026.
- L3-L1, L3-L2, L3-L3: `release.ps1` passes `-LibCoenRigs` (this clone) to update-workflows and refuses an update-workflows without that parameter; `-Force` and rollback wording made true; the origin refusal no longer says the repo must be renamed.
- L3-L4, L2-L2, L2-L3, L1-L1, S2-L1, L2-L1, S5-L3, S5-L4, S5-L6: wheel description, Video package metadata, notices heading (Rigs, Vision), Control README, package names in comments and the SpeakerMixer Description, fork-era wording, "Test Rig", the docs site line.
- L4-L1: the penalty summarise test holds a null block at the task, the shape the build writes.
- `fixtures\lab-settings\v1\as-on-k.yml` recopied byte for byte from its other reader (lib-coen-rigs on line 1).

Decided (12 Dec 2026, for 1.1.0):
- Q1 (a): `TrialConditions.Build` refuses a combination holding a NaN or infinite value (YAML `.nan` or `.inf`, which `TaskBlock` refuses in Python), naming the path, and `CombinationsJson` throws on one rather than write a bare `NaN` (`ANaNOrInfiniteTaskValueIsRefusedAtTheBuildAndByTheWriter`). Converted runs keep the text "NaN"; no reader changed.
- Q2: the unused upstream pieces are deleted, after a grep of every workflow repo and the lab's apps: LogVideo and LogRawVideo (with their test, docs page and the lint rule that refused them), FrameFlip, SyncQuad (with its docs page and the Python `SyncQuad` and `RandomFlip`), RandomInterval, CreateSoftwareEvent, ConvertByteArrayToString, CreateStepperMessage (CreateRepository was already gone). Kept: Hobgoblin and ScreenConfiguration, as the reaction-time tutorial is built on them (with the Python `HarpHobgoblin` and the copier template; deleting them is deleting the tutorial); WriteCalibrationArtefact, as the rig app's calibrations module names it as the artefact's format and calibration.md as the writer of an artefact made in Bonsai.

Open: build tests for DomeHardwareTaps, BBoxHardwareTaps and ExperimentLogs (L2-I1: each needs a Pieces wrapper with the subjects it reads; held meanwhile by `test_workflow_lint.py` and the setup tool's builds of every workflow).

Not changed, do not raise again without new information:
- L2-L1 `components/video.py:85` "CoenRigs.Video's VideoEncoder.Read": right, `CoenRigs.Video` has an internal `VideoEncoder` with `Read` (the Rigs one is the rig.yml model class).
- L2-L4 the rig.yml fixtures' `$schema` line: the fixtures move after the share's rig.yml files do (they had drifted in their bodies; recopied byte for byte in the second run, below).
- L4-I3 the v6 manifest fixture's `CoenRigs.Records 0.1.1-example.1`: an example version, read by nothing.

## Audit 2026-12-10 (/audit-rigs, full)

Changed (tests and docs only; no package source, so no package is changed since built):
- C3-L3: `RewardLineTests.ACurveCarryingAcceptedChangeLoadsAndPlansAsTheFixtureDoes` loads the fixture with the calibration writer's `acceptedChange` `{was, now, at}` added: the line, its gap and its plans at 0.5, 2 and 6.5 µl are the fixture's, and `CalibrationJson` (the run's logged copy) keeps the field. A strict member setting on `CalibrationCurve` would now fail a test rather than stop every rig with an accepted curve at Start. The writer's repo holds its half.
- T2: the two wall-clock tests bound from their own deadlines, not a fixed 1 s margin. `TheWaitIsRegisteredForEndAfterStop` reads the clock either side of `Dispose()` and asserts the deadline lies 5.5 s after a moment between them, exact on any machine; Control.Tests' "... holds the join only to its own deadline" keeps its lower bound and asserts the join ends within 2.5 s (the Video tests' stall margin) of `never`'s registered deadline.
- S5-M2 (this repo's line): building-blocks.md's Sound paragraph says `SpeakerBuffer` equalises the background noise as a stimulus (`Equalise` true in BackgroundNoise.bonsai since Audio .27), no longer "or not (a background noise)". The two workflow repos' words are deferred to their owners.
- S5-L3: the 9 Dec section below says Zapit .33 and Control .28 released on 10 Dec, and that 9 Dec's Q3 was answered (built on #48's branch, open until #48 merges).

Carried: L2-M2 (open in the 9 Dec section; needs a rig).

Decided (11 Dec 2026):
- Q2 (L4-H1): a written rule only. speakers.md says to change the noise between sessions and check the first runs' manifests; no refusal at Start. Do not raise again without a mixed run found.
- Q3 (L4-M2): the manifest does not record package versions for now; the workflow commit pins them.
- Q1: the noise script on the server is `_make-background-noise.py`, so rigs no longer mirror it; it writes a temporary file and replaces.
- README's Python commands take `--all-extras`: without it the Zapit tests are not collected (636 tests, not 856).

## Audit 2026-12-09 (/audit-rigs, full)

Changed:
- L2-H1 (Zapit .33, released 10 Dec 2026): when the Zapit camera has not closed within the close wait's limit (5 s, `ZapitCameraOpening.CloseLimit`, internal so a test can shorten it), the wait writes `WARNING ZapitPylonCapture: the Zapit camera (serial <s>) had not closed 5 s after the workflow ended; Bonsai exits without it. If this repeats, power-cycle the camera.` on stderr. `TheWaitSaysSoWhenTheCameraDoesNotCloseInTime` holds it.
- L2-L1 (Zapit .33): a stop before the camera's Configure leaves the close wait to Configure, which starts it, so a launch stopped while the camera opens also keeps the process for its close. `AStopBeforeTheCameraIsConfiguredStillKeepsTheProcessForItsClose` holds it.
- L4-M1: `test_lab_free` allows `local_packages/built.tsv` one lab line per data row (each names its .nupkg, whose version is the lab's), so a build no longer reddens it; lick-spout-stage.md names no rig ("one rig").
- L4-L1: an unquoted `serialNumber` is told to be quoted "as written on the camera, as serialNumber: \"40123456\"", not as the number YAML read (`0123` reads as 83), in LabRig and ZapitRig; the test runs `24876055` and `0123`.
- L2-L2 (Video tests): `FfmpegVideoWriterTests`' wait for 140 written frames fails after 30 s naming the count, not hanging the run; the two speed asserts keep their claims with bounds from the stop timeout (review of #49): Finish under a busy thread pool under the stop timeout, Finish's 1 s and 2.5 s for a loaded machine's stall of the test thread (4.5 s; a late kill's longer wait is 7 s), and 50 frames added within the stop timeout (1 s) on a thread of their own, so a blocking `Add` fails the test rather than hanging it; both keep their "was killed" and Dropped asserts.
- L2-M1 (Control .28 and Zapit .33, released 10 Dec 2026; option a, decided 9 Dec): EndAfterStop joins every close wait registered with `EndAfterStop.AddCloseWait` (thread and UTC deadline; the AppDomain slot `OpenRigs.CloseWaits` until CoenRigs 1.0.0, when Zapit came to reference Control), each up to its own deadline, once its grace has passed, then looks again for waits registered meanwhile (a camera whose Configure came after the grace) and joins those too, each once and to its own deadline (review of #49; .27, never released, is replaced), then gives Bonsai 1 s to exit by itself before it ends it, saying which waits it gave time to; `ZapitCameraOpening` registers its close wait there (deadline 5 s and 0.5 s for its warning), so the 2 s grace of the two-camera rig preflight and the Zapit calibration no longer ends Bonsai mid-close. Held by Faults cases `stop-close-wait` (a 3 s close outlasts the 2 s grace, no EndAfterStop line, exit 0) and `stop-close-overrun` (a close that never ends holds the end only to its 3 s deadline) and `TheWaitIsRegisteredForEndAfterStop`; the late wait and the bound by Control.Tests' "a close wait registered while the first is joined is joined too" and "... holds the join only to its own deadline". The workflows need no edit.

Open:
- L2-M2 (carried, tests): the projector window tests' crash is inside `DisposeOnRenderThread_GivesUpOnABusyRenderThread_SayingSo` (21 of 22 results on a crashed run), an unhandled managed exception (e0434352) on Bonsai.Shaders' render thread as OpenTK destroys the window, not at exit after every assert. Fix: a small net472 console host (`CoenRigs.Devices.WindowHost`) that references CoenRigs.Vision and the test operators, runs the test body with an `AppDomain.UnhandledException` handler printing the type and stack, and exits 0 only when every check passed; the MSTest method starts it, waits at most 60 s and asserts its exit code, quoting stderr. Whether a projector rig crashes there needs a rig.
- L4-H2 + L4-M2 (Devices, held until #48 merges, its file `LickSpoutDrivers.cs`; built on #48's branch): an unanswered DisableDriver (`:128`) or a move past the 30 s MoveLimit (`:118`) leaves the spout motors powered with nothing said, and a 2 s confirm timeout's message (`:119-121`) sends the person to the cable. Fix: Events rows `SpoutMotorsLeftPowered` (Detail the driver, "DisableDriver unanswered") and `SpoutMoveNotStopped` (the driver and target), multicast into `Events` by LickSpoutStage.bonsai, held by `AnUnansweredDisableDriverIsSentAgainThenGivenUp` and `AMoveThatNeverStopsIsUnpoweredAfterTheLimitFromItsOwnTarget`; the timeout message says the state and the step ("StepperDriver-A did not confirm EnableDriver within 2 s: the spouts may be in reach and its motors powered. Take the mouse out, then power-cycle StepperDriver-A (its USB events may still be coming)."), held in `AnUnansweredEnableDriverOrMoveIsSentAgainAndNothingFollowsUntilItIsAnswered`. Adds Events rows: check the ingest reads unknown Events names through.
- L2-L2 (rest, tests, with each package's next build): `ZapitSetupCaptureTests.ARenewedAimStaysOnAndAnEndedAimIsNotTimedOutLater` renews every 100 ms against a 400 ms aim timeout and `ZapitDaqTests.cs:1008` asserts `second < 0.35`: a 300 ms stall of the test thread fails them. Fix: an aim timeout of 2 s with renewals over more than 2 s and sleeps past it; a looser bound with the reason. `StopStimulusSoundsTests.cs:212` snapshots after a fixed 1.2 s with a timer tick due then. Fix: `Take(4)` on the test workflow's timers and a wait for the count up to 10 s.
- Zapit close wait across subscriptions (review of #49; not reachable today, no workflow resubscribes the camera): `ZapitCameraOpening.Open` clears `grabThread` and `closing` on every subscription, so a second subscription (Retry or Repeat, which resubscribes inside the first's OnError, before its `Using` disposes) would leave the first camera's close with no wait. Fix: per-subscription close state that Configure reaches, with a test that resubscribes during the first close; with Zapit's next build.

Q3 answered (9 Dec 2026): built on #48's branch (72aefb3); closes when #48 merges.

For #48's owner: L4-H1 (Devices .98 sends EnableDriver to powered motors), with the notes in the audit's L3-L4 report.

## Audit 2026-12-04 (/audit-rigs, full)

Changed (tests, `src\open_rigs` and docs only; no package source, so no package is changed since built):
- L1-M1: `AnnouncedStages_AllReachTheWatchdog` asserts that READY came after one of A, B or C and that nothing was named missing, not that C came last: headless Bonsai subscribes the three Timers' branches one at a time, so the order is not the workflow's to promise.
- L1-M2: Trials' piece tests that assert what arrives (`RunEffects`, `RunZapitDaq` with a `count`) wait for that many outputs up to 10 s, so a slow runner waits and a fast one returns at once; the two that assert something never comes (`ZapitDaqTrialsBackstopAfterStoppingSendsOnlyAHarmlessEarlyStop`, `ZapitDaqTrialsWithoutALaserSendsNoCommand`) keep the fixed 1.6 s.
- L2-M1: `AnEncoderFfmpegLacks_TheErrorQuotesFfmpeg` gives ffmpeg the product's deadline, `FfmpegVideoWriter.DefaultStopTimeout` (20 s), not 5 s, which ran out on a loaded runner before ffmpeg had started.
- L3-L1: `regenerate-lab-rig` marks `discriminatorType` required on both camera kinds in `schemas\lab_rig.json`, so an editor or a jsonschema reader refuses a kindless camera entry as every workflow does at Start (M7); the generated C# is unchanged (regenerated and compared). The schema is not in any .nupkg. `test_the_committed_schema_refuses_a_camera_entry_that_does_not_state_its_kind` holds it.
- L4-L1: the Python LabRig says M3 for a `camera: zapit:` entry of another kind and M4 for a PylonCamera under another name before pydantic picks a kind, so changing only the entry's word no longer gives "delete pfsPath"; two RULES rows hold it.
- L4-L3: a blank `serialNumber` on the Zapit camera is refused by LabRig as by ZapitRig and the C#, and an unquoted one is told to be quoted (`SERIAL_IS_A_NUMBER`) by both Python validators.
- L4-L2 (M1 only): M1 ends with its step, "add camera: zapit: { discriminatorType: PylonCamera, serialNumber, pfsPath }, or take zapit.camera out".
- L4-L4: building-blocks' Operators table has a row for `SpinnakerCameraEntry`, `PylonCameraEntry` and `CheckZapitCamera`.
- S5-L9: patches README's Devices row names `SpinnakerCameraEntry` and `PreflightTap`, the Zapit row `PylonCameraEntry`, `ZapitViewWhite`, `ZapitShownFrame`, `ZapitCameraErrors` and `ZapitFrameDepth`.
- S5-L5: the PackVideoMessage decline gives its true reason: the Zapit camera is Mono12, and ZapitViewWhite sends the live view 8-bit frames (checked in `ZapitViewWhite.cs`).

Open, each with its package's next build (a package source edit makes its .nupkg changed since built, which blocks the next release until it is rebuilt):
- L2-L2 (Vision): CopyDisplay's Description (`CopyDisplay.cs:21`) and Stop comment (`:198`) say a bad Rate or Width stops the workflow "at start"; since 527472a it is at the window's first frame. Fix: "Stops the workflow at the window's first frame on a Rate ..." in both. No data change.
- T2 (Opto.ZapitBonsai, Opto): `ConnectForTaskZapitDaq.bonsai:265` and `ConnectOptoForTask.bonsai:20` name the retired `lib_zapit` in LaserCeilingVolts' description. Fix: `coen_rigs.zapit`; the workflow repos take it at their next repin. Docs only.
- T3 (Opto.ZapitBonsai): `ConnectForTaskZapitDaq.bonsai:23`, `:170` default `OptogeneticsSwitch` to the retired `TaskParameters.Optogenetics.Enabled`, and the descriptions at `:11` and `:301` say so. Fix: default `TaskParameters.Optogenetics.ZapitBonsai`, the two descriptions to match, held by the Opto include test. No data change.
- L4-L2's M8 (Devices): `SpinnakerCameraEntry.cs:31-32` names the fault but not the fix. Fix: add ": write discriminatorType: SpinnakerCamera for a FLIR camera; only camera: zapit: is a PylonCamera".
- L2-L1 (Devices tests, with the next Devices build): the HarpClockOff Events row's wiring in `HarpClockAgrees.bonsai` is never run by a test. Fix: an `InProcessWorkflow` piece test that includes it with a stand-in device, drifts after Go, and asserts one `HarpClockOff,BehaviorBoard-Main,<s>` row in Events and no `BehaviorBoard-Main` in ReadyStages after it.
- S5-I2 (Streaming): `src\CoenRigs.Streaming\README.md` repeats nine sentences of `docs\bonsai-operators\CoenRigs.Streaming\streaming.md`, but it is packed into the Streaming .nupkg. Fix: cut it to a pointer to streaming.md plus anything only it says.
- L2-M2's harness (tests; restated by 9 Dec's L2-M2 above, which found the crash inside one test): the projector window tests crash the test host at exit about one run in four (0xC000041D, after every assert passed). Fix: run the window tests in a child process, as `BonsaiWorkflowRunner` does for headless runs, and report its exit code in the assert. Whether Bonsai on a projector rig ever exits with that code needs a rig (deferred).

Decided:
- Q10 (S5-M6, with claude-tools): decided 5 Dec 2026, "lib-open-rigs' BACKLOG": this BACKLOG takes the lines of claude-tools' `lib-open-rigs-backlog.md` that are still true (the last three sections, one block, "Audit rounds 1 to 3" to "Deferred leads"), and the open item that sat in the rig app's BACKLOG (removing `ApplyBalancePort` and `BalancePort`); claude-tools deletes that file and reverses the retired row.

## Audit 2026-12-03 (/audit-rigs, full)

Changed:
- L2-M1: the live view tests' `AssertSeen` matches a message's header `stream` field, not its text, so the `liveview` report (which names every stream in `Streamed`) is no longer taken for the spectrum; `TheLiveviewReportIsNotTakenForAStreamItNames` holds it.
- L2-M2: `ZapitDaqTests.Harness.ErrorMessage` waits up to 5 s for the refusal, which the monitor thread may deliver, and `Error` is volatile.
- L1-M1: the two `LoggedRows` tests that count rows from the process's subject are `[DoNotParallelize]`.
- L2-L1: ZapitDaq's `Deliver` comment and the outbox line above say a command's events usually come inside its call, as the monitor may deliver them itself.
- L4-L1: MicrophoneCapture's summary says the device's channel count is reported on stderr, not checked (only the rate stops the workflow).
- T3: a reason comment on each of ZapitDaq's seven empty catches at exit.
- L3-L2: patches README's Core row names Core's balance operators (`ApplyBalancePort`, `ManualWeighingEvent`) for `ManualBalance`, which is the Devices include.
- S5-L8: patches README has rows for the Opto and Zapit packages.
- Repeats: the "Lab workflows differ" note is whole in Project Structure only, the five tutorials point to it; LogEvents' docs point to LogTrials' for the flush and publish paragraph.
- L4-H1 (decided 3 Dec 2026): after Go, a Harp device that falls off the rig's clock also writes a `HarpClockOff` row into the experiment's Events (`Detail` the device, `Value` its clock minus the rig's in seconds), once each time it falls out, as its stderr warning; no row for its return. Changes what a rig records; reaches rigs with the next Devices release.

Open:
- L4-L2 (changes data): MicrophoneCapture drops the last part-buffer and any queued blocks at Stop, in no record. Fix: on Dispose stop the stream (`StopStream`, not Abort), drain `blocks` and send the part-buffer as a shorter last buffer; a test of a `MicrophoneBuffers` flush. The WAV gains its tail.
- L4-L3: the trial loop's Stopping, and ZapitDaqTrials' zero at it, come only when a running piece declares a stop delay (`ControlServer` sends Stopping only for `StopDelaySeconds > 0`; only LickSpoutStage declares one). Fix: ZapitDaqTrials declares its own `StopDelaySeconds` (0.5 s), the Trials docs say Stopping needs one, and workflow_lint checks that a workflow using the stopping overload has a piece with a stop delay.
- L1-I2: `ControlState.FinishedAt` (`ControlServer.cs`) is read by `ControlExperiment` across threads with no lock or volatile. Fix: a `Locked` read, or a volatile backing flag, as `StopReason` has.
- S2-H1: an answered Stop after a workflow error was recorded `stopped`. Fixed in the rig's control agent alone: an answered stop wins only with the stopped mark in stderr or no error line. A `taken` field in CoenRigs.Control's stop reply is not needed for it; left as an option.
- L4-H1 (return row): no Events row is written when a Harp device comes back onto the rig's clock, so a second `HarpClockOff` row is the only sign it came back and fell out again. A return row needs a name of its own beside `HarpClockOff` (`HarpClockAgrees.cs`); like that row it changes what a rig records and reaches rigs with the next Devices release (decided 4 Dec 2026, backlogged).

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

## The Zapit camera alone, 4 Dec 2026 (open)

- ZapitCameraView catches the camera's error twice by design: on ZapitCamera's own branch (ZapitCameraErrors, the message) and on Camera-Zapit.Frames' readers (OnErrorResumeNext), as Bonsai 2.9's PublishSubject passes its source's error to them. A second reader of Camera-Zapit.Frames in a workflow with ZapitCameraView must catch it too.
- Matching Mono8 truncation in the /16 grid scale: not done, as the offset is under half a count.
- Queuing crop requests so superseded ones are answered: not done, as the protocol has the agent send one at a time and resend on a timeout.
- Cropping with the camera's hardware ROI, or supporting packed Mono12p: not done, as ROI changes the stills' pixel frame (the pfs load breaks) and Mono12p is refused with a PixelFormat message.
- Rewording the crop and play grammar (`Ended 3 Ended`, the twice-echoed number in a malformed crop) or renaming the `Full Frame` stage: not done, as the agent parses it and two docs and the tests pin it.
- Dropping the Thread.Sleep(500) before the negative assert in ZapitSetupTests: left, as it can only false-pass.
- Another mW clamp, or a C# `CappedPowerMw` check, in ZapitPlay: not done, as ZapitDaq's per-sample volts check, LoadBank and Arm already bound the laser.
- Per-channel galvo or LED limits beyond NI's range: not done, as nothing needs them.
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

- After Bonsai dies mid-trial the Zapit trigger line (DO3, with the masking light) stays high up to its rig.yml FixedPulse width (10 s in one rig's rig.yml, 29 Nov 2026); the laser and galvo lines are zeroed within a second by the agent. Dropping it sooner needs the agent to clear DO3 over the Behavior board's port once Bonsai has exited (in the rig app), or a per-trial pulse width written before each trigger in place of the fixed width.
- `ZapitDaq.Open()`'s guard (a Point past Handle's check writes nothing after the exit's zeros) is held by `APointPastHandlesCheckWritesNothingAfterTheExitsZeros`; the older test of that name is now `APointInFlightPastTheExitsWaitLeavesTheLinesAtZero`, which holds the end state after `ZeroIfExiting`.
- The shared laser-limit vectors grew from 205 to 261 (sample rates other than 100 kHz, per-condition laserToStimulus and response windows, a lead of 0 or below, a weight-0 laser over its own limit, every tail 0 at 50 kHz): Python and C# agreed on every one.

## Projector display in the live view, 4 Dec 2026 (open)

`ProjectorDisplay` publishes a small copy of what the projector shows on `Projector-Display.Data` (CoenRigs.Vision `CopyDisplay`, `rig.yml`'s `projector.liveView`), streamed as `Projector-Display.video`. Its OpenGL steps are tested in a hidden window on a known picture; nothing has run on a projector. A failure while copying is written once on stderr and ends the copies for the run, never the display; a `width` wider than the window is shrunk to it.
- Run `ProjectorDisplayTests` and `CopyDisplayTests` on a desk with a display before the release.
- Measure frame timing on one projector rig with the copy on and off before it goes to all rigs: the photodiode on the sync square, or the render loop's frame intervals, over a few minutes of a task each way, looking for frames dropped or late when a copy is taken, at 10 a second.
- Not measured either: whether the read into the pixel buffer returns at once on the projector rigs' NVIDIA drivers (some drivers wait on a read into a buffer object), and how long the halving blits take on the GPU at 1920 x 1080.
- `CopyDisplayTests.ProjectorDisplayPublishesACopy_OfRigYmlsWidth_NoWiderThanTheWindow` (the whole display on a 64 px window: a 32 px copy arriving for `width: 32`, a 64 px one for the 480 left out) and `ProjectorDisplayTests.ProjectorDisplayRendersFrames_WithMeshAndGamma` open a window, so they have not been run here.
- The copy is taken after BonVision's `Gamma` shader's queued draws (`CopyDisplay.ShaderName`), which relies on Bonsai.Shaders 2.9 dispatching each shader's queue in order once the frame's chain has run; a Bonsai.Shaders or BonVision upgrade must rerun the test above.

## Spouts out at the stop, 30 Nov 2026 (open)

`LickSpoutStage` declares a 2 s stop delay (`StopDelaySeconds`), five times the computed retract (1500 steps at 280 us on separate motors in parallel, about 0.4 s plus the firmware's ramp), and the workflow ends when it has passed. Follow-up: end the delay early on arrival, once each moving motor's `MotorStopped` has come for the retract, so a stop takes only as long as the spouts do. Needs a way for a piece to release the delay (Control) and the drivers' `MotorStopped` joined in the piece; measure the retract on a rig first.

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
- The hand-written `rig.yml` readers (Core's internal `RigDevices`, Audio's `SpeakerSet`) can read the rig model now that `CoenRigs.Rigs` sits directly above Core: a later change that breaks no workflow.
- The speaker check and test pattern moved into lib includes: arena work, and it needs hardware tests.
- Preflight taps generated from rig.yml (a `TapDevices` builder) instead of a hand list per rig kind (`DomeHardwareTaps`, `BBoxHardwareTaps`).
- Lint rules: the run-trials shape; every property a rig list externalises is carried on its target node (the Binning trap).
- A review of `harp_delays_off_the_clock` (`workflow_lint`); ClockFromBoard's SVG is stale (`docs\export-images.ps1` may launch Bonsai).
- Removing `ApplyBalancePort` and `BalancePort` (CoenRigs.Core `Calibration\ManualBalance.cs`, their tests, and the mentions in `ManualBalance.bonsai`, `docs\articles\calibration.md` and `patches\README.md`), unused since the lab's valve calibration went manual-only (decided 6 Nov 2026).
