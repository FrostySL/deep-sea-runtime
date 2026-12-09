# Instructions for coding agents

Deep Sea Runtime recreates the original PC base campaign. Preserve classic movement, combat, scripting and save behavior. Compatible rendering improvements and optional Remastered visual overlays (high-resolution textures and planned opt-in, purely visual decorative scenery props read from a user's Remastered installation, #128) are in scope. Alternative controls, dual-wield combat, custom modes and overhauls belong in separate GPLv3 forks.

Use English for code, comments, documentation, UI, logs, scripts, commit messages, issues and pull requests. Preserve native package identifiers used for exact lookups.

## Work in the owning project

- Put binary decoding in `DeepSea.Packages` and game rules, script execution and persistent state in `DeepSea.Core`. Keep both projects independent of Godot.
- Use `DeepSea.Game` to translate engine state into Godot scenes, input, audio and rendering. Keep diagnostics in `DeepSea.Inspector` and regression checks in `DeepSea.Tests`.
- Keep edits to the world controller, Godot startup and script interpreter focused on the behavior under review. Trace the existing callers and save/load paths first. Put new readers, rules or adapter behavior in a focused component in its owning project. Avoid drive-by refactors and whole-file reformatting in these large files. [World controller](game/Scripts/WorldRuntimeController.cs) · [Godot startup](game/Scripts/DeepSeaApp.cs) · [Script interpreter](src/DeepSea.Core/LevelScriptRuntime.cs)

## Work from data

Derive behavior from package structure, types, properties and references. Never select a runtime path using a single map name, actor instance name or export index. Apply the **Rule of 3 Maps** to map-facing changes. Exercise `0-Lighthouse.bsm`, `1-Welcome.bsm` and `1-Medical.bsm`, record an observation per map and identify any feature that needs another map for coverage.

Use independent implementations and synthetic fixtures. Check the origin and license of any third-party code, tables or test data. Use game installations as read-only inputs. Keep game files, extracted assets, decompiler output, caches and private research out of commits, review attachments and AI prompts. Use the supported installation variables. [Data paths](README.md)

## Before submitting a pull request

1. Confirm the change fits the base game. Small PRs (at most 1000 additions plus deletions and at most 20 files) can be opened directly with a linked issue or `None`. For larger PRs, agree on scope and verification in an issue before implementation, list commits in review order and obtain the maintainer's `large-pr-approved` label. [Contribution rules](CONTRIBUTING.md)
2. Run `./scripts/test.ps1 -Mode UnitOnly -Configuration Release`. For campaign changes, run `./scripts/test.ps1 -Mode WithGameData -Configuration Release` and the three-map checks. For Godot changes, run a smoke test that exercises the affected behavior. Use `DEEPSEA_SILENT_AUDIO=1` for automation.
3. Check staged files and attribute review of the actual PR diff to the contributor, a maintainer, or a named tool. Provide before-and-after observations, who ran the checks, the tested revision or source fingerprint, commands, results and coverage gaps. Disclose the AI tool, specific model ID and brief workflow used. For a maintainer-approved wave, verify the PR diff against the named review unit and approved snapshot. Distinguish maintainer playtesting, Codex or contributor checks, and CI. Obtain renewed approval for content changes outside the approved scope.
