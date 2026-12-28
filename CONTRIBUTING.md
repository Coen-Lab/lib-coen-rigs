# Contributing

How to add docs pages and open a pull request is in [docs/articles/contributing.md](docs/articles/contributing.md). This page covers what we expect in issues, pull requests and commits. It applies to everyone, and in particular to anything written with an AI assistant.

This repository grew from [open-rigs](https://github.com/open-rigs/open-rigs) and keeps its BSD 3-Clause licence (`LICENSE`; other projects' terms are in `THIRD-PARTY-NOTICES.md`). A contribution is made under the same terms.

## Issues

- One problem per issue. A bug report or request is about 150 words: what is wrong, how you hit it (versions, what you ran, what came out), and the cause if you know it.
- A fix goes in a pull request from your fork that closes the issue, not as a diff in the issue.
- Long logs or measurements go in a `<details>` block, cut to the lines that matter.
- If you need a decision from a maintainer, ask it as a direct question.
- Search open and closed issues and PRs first. If something was removed or decided in a review, say why that reason no longer holds before proposing it again.

## Pull requests

- From a fork, against `main`, with `Closes #N`.
- About 200 words: what changed, and why if the issue doesn't already say. One line on what was tested and on what (hardware, unit test, simulated device). Don't restate the diff.
- One concern per PR. Unrelated fixes, refactors and follow-ups go in their own PR or issue.
- The smallest change that fixes it, in the idiom of the surrounding code. Use an existing operator or package before writing a new one. No options, layers or abstractions nobody asked for.
- Remove rather than keep: no commented-out code, disabled nodes, unused files or leftover dependencies.
- Names spelled out in full; task values are lists named in the singular (`initialContrast: [0.5, 1]`); a value with a unit names it at the end (`WheelDiameterMm`, `ExposureUs`, `itiSeconds`). A description says what this class does, not what is true of every class.

### Bonsai workflows

- Keep `WorkflowBuilder Version="2.9.0"`.
- Change only the nodes you mean to. If the editor re-serialises the file, revert the unrelated hunks so the diff can be reviewed.
- No absolute paths, machine names, or subject and session values in committed workflows, YAML or JSON.
- Don't commit `.bonsai/Settings/` or built `.nupkg` files.

## Building and releasing

- One version for every package and the Python package: `VERSION` holds the last release. No `.csproj` sets a version.
- A dev build of the committed HEAD, to try on a rig: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Install <workflow repo>` (`-Test` runs every test first). It is versioned as the next patch with the commit (`1.8.1.dev0+g<sha>` after 1.8.0), so it never equals a release, and pins the workflow to the wheel by a path source, which update-workflows and the push refuse on `main`.
- A release, by the release owner: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release.ps1 -Bump patch|minor|major`. Its flags:
  - `-Bump` is required, also on a run that finishes a pushed release (which ignores it), and names the part of MAJOR.MINOR.PATCH to raise: `patch` for fixes and small changes with no new interface (1.8.0 to 1.8.1), `minor` for new features (1.8.1 to 1.9.0), `major` for changes that break older workflows or rig.yml files (1.9.0 to 2.0.0).
  - `-DryRun` shows the refusals and tries a release by hand: it builds and tests the wheel, rehearses update-workflows on it (`-DryRun -TestWheel`: every workflow's checks and tests, about 15 minutes, nothing committed, pushed or written on the share; a failure says which workflows a release would leave unmoved) and prints the refresh's plan.
  - `-PublishOnly` publishes without the workflow update: it neither checks nor runs `update-workflows.ps1`, and ends by printing the line that runs it later; use it when the apps that pin this library must lock the published wheel before the workflows move. To see the line again, run the same command: it refuses with "nothing new to release" and prints it.
- Before a release: a PC with the Spinnaker SDK, a display with OpenGL 3.3 and ffmpeg on the PATH, as a rig has: the release sets `COENRIGS_REQUIRE_HARDWARE=1`, so a test that needs one of them fails where CI skips it (`CoenRigs.Tests`' `RequiredHardware`, and the Python video tests' `ffmpeg_missing`); this clone on a clean `main` equal to `origin/main`, with `.bonsai\Setup.ps1` run on it; the setup tool's clone beside it (the folder `release.ps1` takes `update-workflows.ps1` from), clean and on its latest `main`; `gh` signed in to github.com as the release owner (it makes the GitHub release).
- `git push` signs in through Git's credential helper, not through `gh`, unless `gh auth setup-git` was run: that credential must be the release owner's, able to push tags.
- The release owner must be on the `main` ruleset's bypass list with bypass mode "Always"; "pull requests only" does not allow a direct push. A rejected push is undone cleanly: the local tag is deleted and `main` is untouched.
- It removes NuGet's cached `coenrigs.*\<version>` folders for the version it releases (an earlier build at that version would otherwise be restored in place of its own packages), saying each, builds and tests in a fresh worktree, commits `VERSION` there, tags `vMAJOR.MINOR.PATCH` with the wheel's sha256, pushes `main` and the tag together, publishes the one wheel (Python, the 15 `.nupkg` files and `Directory.Packages.props`) as the release's asset, checks its digest, and runs the lab's workflow update (`update-workflows.ps1`, told this clone with `-LibCoenRigs`; `-UpdateWorkflows` names another).
- Last, it refreshes this machine's own clones, which the release leaves stale (`scripts\refresh-local-clones.ps1`, also run alone, `-DryRun` to see what it would do): this clone's `.venv` (`uv sync --locked --all-extras --reinstall-package coen-rigs`), and each workflow clone in `UCL-Open` beside the lab root (a git clone with `.bonsai\Setup.ps1`) that is on `main`, clean, not ahead of `origin/main` and has no Bonsai running from it (another account's Bonsai, whose path cannot be read, holds only the clone whose `.bonsai\Bonsai.exe` is in use) gets `git pull --ff-only` and `.bonsai\Setup.ps1`, each step killed after 6 minutes. Any other clone is skipped and named, never touched; no app's environment is synced (`uv run` syncs it). One line per clone; a failure never fails the release and is said with the line that reruns the refresh.
- A failure before the push leaves nothing behind: fix it and run the same command again.
- A failure after the push: run the same command again. It reads the last release's GitHub state first:
  - No release, or a release without its wheel: it publishes the wheel in `dist\` if its sha256 is the tag's (a release that is immutable and lacks its wheel is refused, as GitHub's docs do not say it takes a new asset).
  - A leftover draft: refused with the line that deletes it (`gh release delete vMAJOR.MINOR.PATCH --repo Coen-Lab/lib-coen-rigs --yes`, keeping the tag), then run again.
  - An asset whose digest is not the tag's: refused; never run update-workflows for that version.
- A real release does not rehearse the workflow update: `update-workflows.ps1` checks and tests each workflow itself and does not commit one that fails. When it leaves any unmoved, the release still refreshes this machine's clones, then exits 1 with a last line naming each workflow it did not move (read from update-workflows' rows file). Held branches moved nothing because another failed: update-workflows pushes no workflow unless every one passed, so nothing was pushed and `lab-package-versions.json` was left as it was; fix the failed one (a patch release or the workflow) and run the update again. With none held, some workflows may have been pushed, and an app shown as held gets its pin pull request once every workflow has moved: where a check or test failed, fix it and release a patch; where a push, a sync or the record failed, run the update again on its own. If the rows cannot be read, the last line gives the update-workflows line to run again on its own; running the release command again also gives it.
- To undo a release, revert on `main` and release the result as a new version: a revert alone reaches no rig, and `VERSION` keeps the newest release tag's version.
- `v1.0.0` (11 Dec 2026) was the first release under the CoenRigs names. The one-off move of the workflow repos from lib-open-rigs' names (`-ToCoenRigs`) is gone; its old-to-new table is in that tag: `git show v1.0.0:scripts/to-coen-rigs.json`.

## Commits

Imperative subject under 72 characters (`Fix timer to use harp time, not uptime`). A body only when the reason isn't obvious from the diff, and then a few lines.

## AI-assisted contributions

- Say so in one line at the top of the issue or PR. Leave the tool's `Co-Authored-By` trailer off commits: you are the author and answer for the change.
- You have read every line and can defend it in review. If you can't explain a change, take it out.
- Same length and format as everything else here: no confidence scores, badges or emoji headings, and no lists of possible causes or alternative designs. Say what was tested and what wasn't.
