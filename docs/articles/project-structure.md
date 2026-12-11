# Project Structure

> **Lab workflows differ.** This page describes the generic coen-rigs template, where a project has its own rig model in `rig.py` and its own `examples\rig.py`. A lab workflow has neither: every lab rig is `coen_rigs.rigs.lab_rig.LabRig`, read from the machine's `rig.yml` (camelCase keys such as `behaviorBoard`, `timestampGeneratorGen3`, `licketySplit` and `camera`, each device kind a group of named entries; `coen_rigs\rigs\rig-template.yml` is the whole file), and its devices are the pieces in [Building Blocks](building-blocks.md). A new lab device is a new part of `LabRig`, not a field of a project's rig.

When you run the copier template you are asked for three inputs:

| Input | Example | Description |
|---|---|---|
| `project_name` | `my-experiment` | Kebab-case name for this experiment |
| `author_name` | `Jane Doe` | Your name |
| `prefix` | `coen-rigs` | Lab or organisation prefix (kebab-case) |

From these inputs the template auto-generates a set of internal names used throughout the project:

| Variable | Example | Used for |
|---|---|---|
| `python_folder_name` | `coen_rigs_my_experiment` | Python module directory and import name |
| `python_package_name` | `coen-rigs-my-experiment` | `pyproject.toml` package name |
| `dotnet_name` | `MyExperiment` | .NET class name fragment |
| `dotnet_full_name` | `CoenRigs.MyExperiment` | .NET namespace |
| `python_class_prefix` | `CoenRigsMyExperiment` | Prefix for generated Python/C# schema classes |

The resulting project looks like this (using `my-experiment` as an example):

```
my-experiment/
├── .bonsai/                        # Bonsai environment
│   ├── Bonsai.config               # Package references
│   ├── NuGet.config                # NuGet feeds (includes coen-rigs' package folder in .venv)
│   └── Setup.cmd / Setup.ps1       # Scripts to bootstrap the Bonsai environment
├── .config/
│   └── dotnet-tools.json           # Pinned dotnet tool versions (e.g. Bonsai.Sgen)
├── examples/                       # Example JSON parameter files
│   ├── rig.py                      # Example rig schema instantiation
│   ├── experiment.py                  # Example experiment schema instantiation
│   └── task.py                     # Example task schema instantiation
├── scripts/
│   ├── deploy.cmd                  # Deploy script (Windows CMD)
│   └── deploy.ps1                  # Deploy script (PowerShell)
└── src/
    ├── coen_rigs_my_experiment/     # Python module (your schema definitions)
    │   ├── __init__.py             # Package version helpers (__version__, __semver__)
    │   ├── regenerate.py           # Script to compile schemas and run sgen
    │   ├── rig.py                  # Rig schema definition
    │   └── task.py                 # Task schema definition
    ├── Extensions.csproj           # .NET project for generated C# extensions
    └── main.bonsai                 # Main Bonsai workflow
```

### Key directories

**.bonsai/**
The self-contained Bonsai environment for this project. Running `Setup.cmd` installs all required Bonsai packages into this directory so that the experiment is reproducible and isolated from other Bonsai installations on the machine.

**src/coen_rigs_my_experiment/**
The Python module where you define your experiment schemas. This is the main file you will edit when specifying experiment parameters. The module name is derived automatically from your `prefix` and `project_name` inputs.

**src/Extensions.csproj**
A .NET project that builds the workflow's C# in `src/TaskLogic` (the generated schema classes from `regenerate.py`, and any task logic) into `.bonsai/Extensions/Extensions.dll`, which Bonsai loads at start; `.bonsai/Setup.ps1` builds it. Not `src/Extensions`: beside the csproj, Bonsai would compile that at every start. You generally do not need to edit this file directly.

**examples/**
Jinja-templated example scripts that demonstrate how to instantiate each schema. These are useful as a starting point for creating parameter JSON files to pass to a running experiment.

**The lab's packages**
The coen-rigs C# libraries the workflow uses (`CoenRigs.Core`, `CoenRigs.Rigs` for the rig model, `CoenRigs.Devices`, `CoenRigs.Logging`, `CoenRigs.Video`, `CoenRigs.Trials` for a task's trial loop, with `CoenRigs.Opto` for a task with optogenetics, and on a rig with speakers `CoenRigs.Audio`) come inside the coen-rigs wheel the project pins in `pyproject.toml`. `uv sync` installs them in `.venv\Lib\site-packages\coen_rigs\packages\`, the local NuGet feed `.bonsai/NuGet.config` names; no package is committed.

**scripts/**
Helper scripts for deploying the project to a rig machine. See the [Build and Deploy](../tutorials/building-deploying.md) section for details.

### The schema compile step

Before opening Bonsai you need to run `regenerate.py` at least once. This script:

1. Combines the `rig.py` and `task.py` schemas into a single JSON schema file at `src/DataSchemas/<python_folder_name>.json`
2. Calls `Bonsai.Sgen` to generate `src/TaskLogic/<python_class_prefix>.Generated.cs` — the C# classes Bonsai will use to read your parameter files

```
uv run src/coen_rigs_my_experiment/regenerate.py
```

You will need to re-run this step any time you change your Python schemas. The generated files are committed to the repository so that the project can be built on a rig machine without a Python environment.
