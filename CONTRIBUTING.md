# Contributing to Deep Sea Runtime

Mainline recreates the original PC base game. A proposal should identify the campaign behavior it restores or the part of the engine, tooling or documentation it improves. Rendering improvements can use the optional Remastered texture overlay. Immersive controls, dual-wield combat, custom modes, custom campaigns and gameplay overhauls belong in separate GPLv3 forks.

Use English for code, identifiers, comments, UI, command output, documentation, commit messages, issues, pull requests and reviews. Preserve the spelling of on-disk identifiers required to read game data.

## When to open an issue

| Change | Before starting work | In the pull request |
| --- | --- | --- |
| Small, ordinary bug fix | An issue is optional. | Link the issue, or put `None` in the related-issue field. |
| Feature of any size | Agree on scope and a test plan with the maintainer in an issue. | Link the agreed issue and obtain the maintainer's `large-pr-approved` label on the PR. |
| Any change over 500 lines or 15 files | Obtain the maintainer's agreement in an issue before implementation. | Link the issue, list commits in review order and obtain `large-pr-approved` on the PR. |

Count additions **plus** deletions. Either more than 500 changed lines **or** more than 15 changed files makes a PR large, including a bug fix. For example, a one-file feature needs advance agreement. A fix with 251 additions and 250 deletions does too. Give the issue number as `#123` in the template. The `Issue: None` exception is reserved for small, ordinary bug fixes.

## Clean-room contributions

Submit work you have the right to license under GPL version 3 only. Identify the source, license and required notices of third-party material. Treat installed games as read-only. Keep proprietary source, decompiler output, game files, extracted assets, SDK binaries and generated caches out of commits and attachments. Create synthetic test inputs from scratch. Direct questions about the origin of code or assets to the maintainer privately. [Reporting policy](SECURITY.md)

## Evidence required for review

Every PR needs a before-and-after comparison and personal verification. Keep the template's section markers. In **Before**, give the full commit SHA of the merge base with main. In **After**, give the full SHA of the PR head. Run the same case on both revisions and record the expected and observed results.

| Change | What to show |
| --- | --- |
| Visuals, animation, UI or player-facing gameplay | Link a matched pair of screenshots (including synthetic images) or the corresponding time ranges in a comparison clip. Alternatively, report the result of the same named synthetic test in both sections. Include all three map observations with either form of evidence. |
| Parsers, engine logic, scripting, AI, audio or save/load | Name the unit or integration check and its input. Show the result on each revision and record observations for all three maps. |
| Documentation, CI or map-independent tooling | Exercise the changed instruction, job or tool on both revisions and show what happened. |

For a visual comparison, put the link to each view in its corresponding section. Use `./scripts/capture-pr.ps1` with PowerShell 7.2 or later for repeatable captures. Match the map, camera pose, field of view, input, frame, renderer, resolution and texture settings. Upload only media you have the right to share to the GitHub PR description. Keep screenshots, clips and other binaries out of Git.

For a visual PR using synthetic test evidence, enter one line in **Before** and one in **After** using `Test evidence: <test name> | <observed result>`. Use the identical test name in both lines and give a measured value, actual output or specific failure you observed on each revision.

**Rule of 3 Maps.** For every visual or runtime change, including parser changes, exercise `0-Lighthouse.bsm`, `1-Welcome.bsm` and `1-Medical.bsm`. Record one sanitized line per map in **Map coverage** using `- MAP | operation and texture mode | before observation | after observation`. If a map lacks the feature, record the behavior you could verify there and demonstrate the feature on an additional map where needed. For engine or importer refactors, select the affected visual or logic category and show which behavior stayed the same.

Use `Map-independent: <reason>` only for genuinely map-independent changes confined to documentation, CI or tooling. Explain why the changed instruction, job or tool can be verified without loading a map.

## Local checks and AI disclosure

Run the applicable commands from the repository root with the toolchain in the README. The unit suite uses synthetic inputs. The full suite exercises local game data. For adapter changes, also build the Godot project and play through the affected behavior. Set `DEEPSEA_SILENT_AUDIO=1` for automated smoke tests and captures. Verify sound changes in an interactive run with audio enabled. [Setup and controls](README.md)

```powershell
./scripts/test.ps1 -Mode UnitOnly -Configuration Release
./scripts/test.ps1 -Mode WithGameData -Configuration Release
```

Read every changed line and make sure you can explain it. Record the platform, tool versions, commands, results and exit status you personally verified. For text-only changes, check the rendered text, links and commands. Record any gaps in coverage.

Select the applicable AI involvement level in every PR, including hand-written work. Count research, drafting, code, tests and review. For any AI assistance, identify each tool and interface, its exact model ID or version, its task and the files it affected. Describe the setup and workflow, including any agents, and distinguish their work from your own checks. A product name alone does not identify the model.

The maintainer reviews the evidence before merging. Missing evidence blocks review. The labels `needs-evidence` and `out-of-scope` block merging.
