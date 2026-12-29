# Contributing to Deep Sea Runtime

Contributions are welcome, including AI-assisted work. Focus each PR on a change you can explain and demonstrate.

Mainline recreates the original PC base game. A proposal should identify the campaign behavior it restores or the part of the engine, tooling or documentation it improves. Rendering improvements can use optional Remastered textures and opt-in decorative scenery. Both are visual only. Immersive controls, dual-wield combat, custom modes, custom campaigns and gameplay overhauls belong in separate GPLv3 forks.

Use English for code, identifiers, comments, UI, command output, documentation, commit messages, issues, pull requests and reviews. Preserve the spelling of on-disk identifiers required to read game data.

## When to open an issue

If an issue already exists, consider leaving a short note there about what you plan to tackle so others can avoid duplicating work.

For your first external contribution, fork the repository. For each change, create a branch from upstream `main`, push it to your fork, and open a PR against upstream `main`. Collaborators with push access can use a branch in the project repository.

Open a draft when you want feedback on work in progress. The policy check can report missing evidence while you work. When the evidence is ready, update the description and select **Ready for review**. GitHub reruns the check.

| Change | Before starting work | In the pull request |
| --- | --- | --- |
| Small PR (up to 1000 lines and up to 20 files) | An issue is optional (open one if you want early feedback on scope or design). | Link an existing issue (`#123`), or put `None` in the related-issue field. |
| Large PR (over 1000 lines or over 20 files) | Agree with a maintainer in an issue on the scope and how to verify it before implementation. | Link the agreed issue (`#123`), list commits in review order, and obtain `large-pr-approved` on the PR. |

Count additions **plus** deletions. The limits apply to bug fixes, features and maintenance. Give each independently useful and testable change its own PR. If one fix addresses several reports with the same cause, put one issue in the related-issue field, link the others in the description, and show evidence for each report.

## Source provenance and independent contributions

Submit work you have the right to license under GPL version 3 only. Identify the source, license and required notices of third-party material. Treat installed games as read-only. Keep proprietary source, decompiler output, game files, extracted assets, SDK binaries and generated caches out of commits and attachments. Create synthetic test inputs from scratch. Direct questions about the origin of code or assets to the maintainer privately. [Reporting policy](SECURITY.md)

For new readers, tables, text, shaders, generated resources and tools, describe how you obtained the information and what you wrote or reused. Cite the applicable specification or upstream revision and explain how you checked it. Distinguish tools used locally from components or output shipped to players. Check permission for each use, including publication of test evidence. Keep private research and game content out of AI prompts.

Prefer a short reproduction with synthetic inputs. When exact lookup names or observed values are necessary, explain what would go untested without them. Keep gameplay captures, full reports, saves and raw logs private. For public demonstrations, use original examples or material explicitly licensed for publication. Credit its source and include the required notices.

## Evidence required for review

Every PR needs a clear before-and-after comparison and local verification so reviewers can see what changed and reproduce the result. Keep the template's section markers. Run the same scenario before and after your change and record the expected and observed results in **Before** and **After**.

| Change | What to show |
| --- | --- |
| Visuals, animation, UI or player-facing gameplay | Prefer results from the same named synthetic test in both sections. You can also link matched images or time ranges in a comparison clip made with synthetic or licensed material. Include observations from all three maps in either case. |
| Parsers, engine logic, scripting, AI, audio or save/load | Name the unit or integration check and its input. Show the result before and after, and record observations for all three maps. |
| Documentation, CI or map-independent tooling | Exercise the changed instruction, job or tool before and after and show what happened. |

For a visual comparison, put the link to each shareable view in its corresponding section. Use `./scripts/capture-pr.ps1` with PowerShell 7.2 or later for repeatable local checks. Match the map, camera pose, field of view, input, frame, renderer, resolution, texture mode and decorative scenery setting. Upload only media you have the right to share to the GitHub PR description. Keep screenshots, clips and other binaries out of Git.

For a visual PR using synthetic test evidence, enter one line in **Before** and one in **After** using `Test evidence: <test name> | <observed result>`. Use the identical test name in both lines and give a measured value, actual output or specific failure you observed on each revision.

**Rule of 3 Maps.** For every visual or runtime change, including parser changes, exercise `0-Lighthouse.bsm`, `1-Welcome.bsm` and `1-Medical.bsm`. Record one sanitized line per map in **Map coverage** using `- MAP | operation and texture mode | before observation | after observation`. If a map lacks the feature, record the behavior you could verify there and demonstrate the feature on an additional map where needed. For engine or importer refactors, select the affected visual or logic category and show which behavior stayed the same.

Use `Map-independent: <reason>` only for genuinely map-independent changes confined to documentation, CI or tooling. Explain why the changed instruction, job or tool can be verified without loading a map.

## Local checks and AI disclosure

Run the applicable commands from the repository root with the toolchain in the README. The unit suite uses synthetic inputs. The full suite exercises local game data. For adapter changes, also build the Godot project and play through the affected behavior. Set `DEEPSEA_SILENT_AUDIO=1` for automated smoke tests and captures. Verify sound changes in an interactive run with audio enabled. [Setup and controls](README.md)

```powershell
./scripts/test.ps1 -Mode UnitOnly -Configuration Release
./scripts/test.ps1 -Mode WithGameData -Configuration Release
```

Have the actual PR diff reviewed by the contributor, a maintainer, or a named review tool such as Codex. Record who or what reviewed it in the `Diff reviewed by:` field. For each applicable check, record who ran it, the revision or source fingerprint, commands, results, exit status, platform, tool versions and coverage gaps. Distinguish contributor, maintainer, tool and CI results. For text-only changes, check the rendered text, links and commands. If you need help running checks that require local game data, ask in the issue or PR and say which checks you need help with.

A maintainer can approve a verified wave snapshot and its named review units together. Record that approval, snapshot and applicable unit in each PR, and confirm the actual PR diff matches the approved unit. Obtain renewed approval for changes outside the approved scope.

AI-assisted work is welcome at any level (research, drafting, code, tests or review). Select the applicable AI disclosure level in every PR, including hand-written work. When AI assisted, name the tool and specific model ID or version, and summarize the work and checks it performed alongside any checks performed by people.

The maintainer reviews the evidence before merging. Missing evidence blocks review. The labels `needs-evidence` and `out-of-scope` block merging.
