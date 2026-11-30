# open-rigs

> **Coen-Lab/lib-open-rigs** is the Coen Lab's fork: its `main` is what every lab workflow runs. How the lab uses it is in claude-tools [`docs/architecture/COEN-LAB.md`](https://github.com/Coen-Lab/claude-tools/blob/main/docs/architecture/COEN-LAB.md).

Repository for the open-rigs ecosystem: shared rig schemas (Python), Bonsai acquisition operators (.NET), and a Copier template used to scaffold new experiment repositories.

Full documentation, including tutorials and API reference, is published at **https://open-rigs.github.io/open-rigs** (deployed on release).

## Prerequisites

| Tool | Purpose |
|------|---------|
| [Git](https://git-scm.com/) | Version control |
| [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) | Building the C# packages and the DocFX site |
| [Python 3.11+](https://www.python.org/downloads/) with [`uv`](https://docs.astral.sh/uv/) | Python package, schema generation, tests |
| [Bonsai](https://bonsai-rx.org/) | Optional, only needed to render workflow SVGs locally |

## Build the docs locally

```bash
dotnet tool restore
dotnet docfx docs/docfx.json --serve
```

DocFX will print a `http://localhost:8080`-style URL. Open it to preview the site.

To also render workflow images (requires Bonsai on Windows), run `pwsh docs/build.ps1` instead.

## Adding a rig or a device

A workflow builds its rig from device pieces, one include per device instance ([Building Blocks](docs/articles/building-blocks.md)).

- **A new rig of devices the lab already has:** give the rig its `rig.yml` with an entry per device, then in its workflow include `ReadLabRig` (set `ConfigRoot`), `ReadyGate`, one clock (`ClockFromTimestampGenerator` or `ClockFromBoard`), one piece per device with its `Name` set, `CameraTriggers` if it has a camera, `SpeakerMixer` if it has a speaker array and `ProjectorDisplay` if it has a projector. Set `PieceStages` to the stages the pieces announce (`SpeakerMixer` announces `MixerStarted`). Run `scripts\check-workflow.ps1` (`-Workflow <file>` for one other than `main.bonsai`) and the workflow's tests: `workflow_lint.hardware_problems` names anything missing or misnamed. No new hardware code. When a second task runs on the same rig kind, move its pieces into a rig list include beside `DomeHardware`, and add it to `RIG_LISTS` and `SIGNATURES` in `workflow_lint.py`.
- **A new kind of device:** add its part to the rig model (`src/open_rigs/components/`, then `uv run regenerate-lab-rig`), and write its piece in `OpenRigs.Devices`: one externalised `Name` mapped to `RigDevice`, its `AsyncSubject` and its log (`LogHarpDevice` for a Harp device), `CommandsSubjectName` and `DataSubjectName` defaulting empty or `UNMAPPED` (never a real subject's name), a refusal at Start naming what is missing, and an `AnnounceStage` into `ReadyStages` if a task must wait for it. Teach `workflow_lint` its file and subjects, and add it to the acceptance fixture in `tests/rigs/test_workflow_lint.py`.

## Python workflow

```bash
uv sync
uv run pytest
```

## What is upstream and what the lab added

Where each project in `src/` came from, compared with open-rigs/open-rigs `main` (29 Nov 2026: the fork 827 commits ahead, upstream 14 the fork has not taken). "Candidate" marks a project with nothing lab-only in it that could be offered upstream; that is a judgement, not a plan.

| Project | What it is | Origin | Upstream |
|---|---|---|---|
| `open_rigs` (Python) | Rig schemas, the rig model and generators | Upstream, patched; the lab added `rigs/` (rig.yml, `workflow_lint`, task checks), `scripts/`, `zapit/` (LGPL), `chunks.py`, `experiments.py`, `trial_log.py` | Patches in open-rigs/open-rigs#44, #45, #46 |
| `OpenRigs.Core` | Common classes and types | Upstream, patched | Patches in open-rigs/open-rigs#45 |
| `OpenRigs.Devices` | Hardware pieces, one include per device | Upstream, patched (most of the lab's device work) | Patches in open-rigs/open-rigs#43, #44, #45; its Zapit-MATLAB client is lab-only and goes when MATLAB Zapit retires |
| `OpenRigs.Logging` | Data logging | Upstream, patched | Patches not yet offered |
| `OpenRigs.Streaming` | Live telemetry over ZeroMQ | Upstream, patched | Patches not yet offered |
| `OpenRigs.Video` | Camera logging | Upstream, patched | Patches not yet offered |
| `OpenRigs.Vision` | Visual stimuli | Upstream, patched | Patches not yet offered |
| `OpenRigs.Audio` | Speakers, mixer and equalised sounds | Added by the lab | Candidate, less the lab's penalty sound |
| `OpenRigs.Control` | Ready state and commands from a controller app | Added by the lab | Candidate |
| `OpenRigs.HarpDevices` | Harp device checks and register records | Added by the lab | Candidate |
| `OpenRigs.LiveView` | Streams each rig.yml device | Added by the lab | Candidate, with Streaming |
| `OpenRigs.Manifest` | `manifest.json` in each experiment folder | Added by the lab | Candidate; its readers (sync, ingest) are the lab's |
| `OpenRigs.Trials` | The trial loop every task runs | Added by the lab | Candidate |
| `OpenRigs.Zapit` | Zapit on an NI DAQ | Added by the lab | Candidate |
| `OpenRigs.Opto.ZapitBonsai` | The trial loop's adapter for Zapit-Bonsai | Added by the lab | Candidate, with Trials and Zapit |
| `OpenRigs.Opto` | A conditioned task's trial optogenetics over every adapter: the task-file device, Go rules, laser timing, draw and includes | Added by the lab | No while it carries MATLAB Zapit; then a candidate with Trials |
| `OpenRigs.Opto.ZapitMatlab` | The trial loop's adapter for MATLAB Zapit | Added by the lab | No: deleted when MATLAB Zapit retires |
| `Shared` | C# source compiled into several packages (rig devices, Harp register maps) | Added by the lab | Goes with whichever package moves |

This table may change as projects move upstream or out of the fork; refresh it from `git diff upstream/main origin/main -- src/<project>`.

## Licence

`open_rigs.zapit` (`src/open_rigs/zapit/`, the `zapit` extra) is LGPL-2.1-only, upstream Zapit's terms; the rest is BSD-3-Clause. See `THIRD-PARTY-NOTICES.md`.
