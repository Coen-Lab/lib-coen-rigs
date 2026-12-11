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
- A dev build of the committed HEAD, to try on a Test Rig: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build.ps1 -Install <workflow repo>` (`-Test` runs every test first). It is versioned `1.N.0.dev0+g<sha>`, so it never equals a release, and pins the workflow to the wheel by a path source, which update-workflows and the push refuse on `main`.
- A release, by the release owner: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release.ps1` (`-DryRun` first to see the refusals; `-Force` on the release owner's word inside 90 minutes of the last release, passed on to update-workflows, whose `-Force` skips the same rule). `-PublishOnly` publishes without the workflow update: it neither checks nor runs `update-workflows.ps1`, and ends by printing the line that runs it later, with the `-Force` and `-ToCoenRigs` it was given.
- Before a release: this clone on a clean `main` equal to `origin/main`, with `.bonsai\Setup.ps1` run on it; the setup tool's clone beside it (the folder `release.ps1` takes `update-workflows.ps1` from), clean and on its latest `main`; `gh` signed in to github.com as the release owner (it makes the GitHub release).
- `git push` signs in through Git's credential helper, not through `gh`, unless `gh auth setup-git` was run: that credential must be the release owner's, able to push tags.
- The release owner must be on the `main` ruleset's bypass list with bypass mode "Always"; "pull requests only" does not allow a direct push. A rejected push is undone cleanly: the local tag is deleted and `main` is untouched.
- It builds and tests in a fresh worktree, commits `VERSION` there, tags `v1.N.0` with the wheel's sha256, pushes `main` and the tag together, publishes the one wheel (Python, the 15 `.nupkg` files and `Directory.Packages.props`) as the release's asset, checks its digest, and runs the lab's workflow update (`update-workflows.ps1`; `-UpdateWorkflows` names another).
- A failure before the push leaves nothing behind: fix it and run the same command again.
- A failure after the push: run the same command again. It reads the last release's GitHub state first. No release, or a release without its wheel: it publishes the wheel in `dist\` if its sha256 is the tag's (a release that is immutable and lacks its wheel is refused, as GitHub's docs do not say it takes a new asset). A leftover draft: refused with the line that deletes it (`gh release delete v1.N.0 --repo Coen-Lab/lib-coen-rigs --yes`, keeping the tag), then run again. An asset whose digest is not the tag's: refused; never run update-workflows for that version.
- A failed workflow update: running the same command again checks the release's digest and gives the update-workflows line to run on its own.
- After a rollback (the restructure reverted), re-landing it sets `VERSION` to the newest release tag's version, so the next release follows that tag.

### The cut-over (the first CoenRigs release)

The consumer apps must lock the published wheel before the workflows move, so the release and the workflow update run apart:

1. Publish 1.0.0 alone: `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release.ps1 -Force -PublishOnly -ToCoenRigs`. It ends with the update-workflows line to run in step 3: `powershell -NoProfile -ExecutionPolicy Bypass -File <setup tool's clone>\workflows\update-workflows.ps1 -Force -ToCoenRigs`, with the clone's full path.
2. In the setup tool and the other apps that pin this library, drop the branch's temporary dev-wheel pin, `uv lock` against the published 1.0.0 wheel, run the tests, and merge.
3. With the setup tool's clone on its latest `main`, run the line step 1 printed. Nothing remembers it: to see it again, `powershell -NoProfile -ExecutionPolicy Bypass -File scripts\release.ps1 -Force -ToCoenRigs` refuses with "nothing new to release" and prints the same line. A failed update: run the line again.

## Commits

Imperative subject under 72 characters (`Fix timer to use harp time, not uptime`). A body only when the reason isn't obvious from the diff, and then a few lines.

## AI-assisted contributions

- Say so in one line at the top of the issue or PR. Leave the tool's `Co-Authored-By` trailer off commits: you are the author and answer for the change.
- You have read every line and can defend it in review. If you can't explain a change, take it out.
- Same length and format as everything else here: no confidence scores, badges or emoji headings, and no lists of possible causes or alternative designs. Say what was tested and what wasn't.
