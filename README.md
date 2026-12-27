# lib-coen-rigs

> **Coen-Lab/lib-coen-rigs** is the Coen Lab's rig library: its `main` is what every lab workflow runs. It grew from [open-rigs](https://github.com/open-rigs/open-rigs) and keeps its BSD 3-Clause licence. How the lab uses it is in claude-tools [`docs/architecture/COEN-LAB.md`](https://github.com/Coen-Lab/claude-tools/blob/main/docs/architecture/COEN-LAB.md).

Repository for the lab's rigs: shared rig schemas (Python), Bonsai acquisition operators (.NET), and a Copier template used to scaffold new experiment repositories.

Full documentation is in [`docs/`](docs): [articles](docs/articles), [tutorials](docs/tutorials) and [operator pages](docs/bonsai-operators). It is not published as a website; build it locally (below) for the site with the API reference.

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
- **A new kind of device:** add its part to the rig model (`src/coen_rigs/components/`, then `uv run regenerate-lab-rig`), and write its piece in `CoenRigs.Devices`: one externalised `Name` mapped to `RigDevice`, its `AsyncSubject` and its log (`LogHarpDevice` for a Harp device), `CommandsSubjectName` and `DataSubjectName` defaulting empty or `UNMAPPED` (never a real subject's name), a refusal at Start naming what is missing, and an `AnnounceStage` into `ReadyStages` if a task must wait for it. Teach `workflow_lint` its file and subjects, and add it to the acceptance fixture in `tests/rigs/test_workflow_lint.py`.

## Python workflow

```bash
uv sync --all-extras
uv run --all-extras pytest
```

## What is upstream and what the lab added

Where each project in `src/` came from, compared with open-rigs/open-rigs `main` on 29 Nov 2026 (this repo 827 commits ahead, upstream 14 it had not taken). "Candidate" marks a project with nothing lab-only in it that could be offered upstream; that is a judgement, not a plan.

| Project | What it is | Origin | Upstream |
|---|---|---|---|
| `coen_rigs` (Python) | Rig schemas, the rig model and generators | Upstream, patched; the lab added `rigs/` (rig.yml, `workflow_lint`), `trials/` (the shared trial columns, the conditioned task, task checks), `opto.py`, `scripts/`, `zapit/` (LGPL), `chunks.py`, `trial_log.py`, `devices/led_arena_fit.py` (the LED arena's tile fit) | Patches in open-rigs/open-rigs#44, #45, #46 |
| `CoenRigs.Core` | Common classes and types | Upstream, patched | Patches in open-rigs/open-rigs#45 |
| `CoenRigs.Rigs` | The rig model generated from `coen_rigs.rigs.lab_rig`, and `ReadLabRig` | Added by the lab (in `CoenRigs.Devices` until 1.0.0) | Candidate, with the Python model |
| `CoenRigs.Devices` | Hardware pieces, one include per device | Upstream, patched (most of the lab's device work) | Patches in open-rigs/open-rigs#43, #44, #45 |
| `CoenRigs.Logging` | Data logging | Upstream, patched | Patches not yet offered |
| `CoenRigs.Streaming` | Live telemetry over ZeroMQ | Upstream, patched | Patches not yet offered |
| `CoenRigs.Video` | Camera logging | Upstream, patched | Patches not yet offered |
| `CoenRigs.Vision` | Visual stimuli | Upstream, patched | Patches not yet offered |
| `CoenRigs.Audio` | Speakers, mixer and equalised sounds | Added by the lab | Candidate, less the lab's penalty sound |
| `CoenRigs.Control` | Ready state and commands from a controller app | Added by the lab | Candidate |
| `CoenRigs.LiveView` | Streams each rig.yml device | Added by the lab | Candidate, with Streaming |
| `CoenRigs.Records` | `manifest.json`, Harp device checks and register records in each experiment folder | Added by the lab | Candidate; its readers (sync, ingest) are the lab's |
| `CoenRigs.Trials` | The trial loop every task runs, and the opto task contract every opto system shares | Added by the lab | Candidate |
| `CoenRigs.Blocks` | Blocks that wire several devices or records together: rig lists, experiment logs and records, outcome effects | Added by the lab | Candidate, with what it wires |
| `CoenRigs.Zapit` | Zapit on an NI DAQ | Added by the lab | Candidate |
| `CoenRigs.Opto` | Zapit's adapter to the trial loop: a conditioned task's Go rules, laser timing, draw and includes on ZapitDaq | Added by the lab | Candidate, with Trials |
| `CoenRigs.Core/Shared` | Internal C# the lab packages share through Core (rig devices, workflow file, Harp register maps) | Added by the lab | Goes with Core |

The table is a record of that comparison: the repo no longer follows upstream.

## Licence

`coen_rigs.zapit` (`src/coen_rigs/zapit/`, the `zapit` extra) is LGPL-2.1-only, upstream Zapit's terms; the rest is BSD-3-Clause. See `THIRD-PARTY-NOTICES.md`.
