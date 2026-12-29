<!-- Write in English. Keep the headings, checkboxes and field names.
     For an early draft, start with the symptom, how to reproduce it and what you still need to check.
     Complete the evidence below when the change is ready for review. Keep game files and extracted assets out of Git and attachments. -->

## What changed and why? <!-- ds:summary -->

<!-- Describe the problem, who encounters it, and the base-game behavior or project workflow this change supports.
     For new material, summarize the method, sources, licenses and notices, including generated output and tools.
     Explain why exact data is needed when a synthetic fixture would miss a regression. Keep private records out. -->

## Change types <!-- ds:kinds -->

Select every type that applies. For an engine or importer refactor, also select the affected runtime type.

- [ ] Visuals, animation, UI or player-facing gameplay <!-- ds:visual -->
- [ ] Parser, engine logic, scripting, AI, audio or save/load <!-- ds:logic -->
- [ ] Documentation, CI or map-independent tooling <!-- ds:docs-ci -->
- [ ] Behavior-preserving refactor <!-- ds:refactor -->

## Before <!-- ds:before -->

<!-- Describe what you observed on the merge base before this change.
     For a visual change, choose one form of evidence for both revisions.
     Prefer a named synthetic test. Keep local gameplay captures and full reports private.
     For media, link a before image or clip segment made with original or licensed material.
     Use ./scripts/capture-pr.ps1 for repeatable local checks.
     For synthetic test output, run the named test on the merge base. Add the following line outside
     this comment, replacing both placeholders with the test name and the result you actually observed.
     Test evidence: <test name> | <observed result>
     For a logic fix or feature, name the unit or integration test, its input and the failure or missing behavior.
     For docs, CI or a refactor, show the old instruction, job output or baseline result. -->

## After <!-- ds:after -->

<!-- Repeat the same case on this branch and describe the observed result.
     For media, attach the matching after image or link to the after segment of the comparison clip.
     Match the map, camera pose, FOV, input, frame, renderer, resolution, texture mode and decorative scenery setting.
     For synthetic test output, rerun the same test on the PR head. Add the following line outside
     this comment with the identical test name and the value, output or failure observed on this revision.
     Test evidence: <test name> | <observed result>
     For either form of visual evidence, record what you observed before and after on each of the
     three baseline maps under Map coverage.
     For a refactor, identify the observable values that stayed the same. -->

## How I verified this locally <!-- ds:local -->

<!-- Name the person (a public handle is enough) or tool that reviewed the diff.
     For each check, give who ran it, the revision or source fingerprint tested, the command,
     relevant output and exit status. Distinguish maintainer playtesting, Codex or contributor checks,
     and CI. Record the applicable build and test runs, including ./scripts/test.ps1 -Mode UnitOnly and,
     for game-data changes, ./scripts/test.ps1 -Mode WithGameData. Include the OS, renderer and versions.
     For captures, record the shot settings, texture mode and decorative scenery setting.
     Share short, redacted results you can publish. -->

- Diff reviewed by:
- Commands:
- Test or check:
- Result and exit status:
- Environment:

## Map coverage <!-- ds:maps -->

<!-- For visual or runtime changes, apply the Rule of 3 Maps. Add one line per map in this format:
     - MAP | operation and Original/overlay setting | before observation | after observation
     Use 0-Lighthouse.bsm, 1-Welcome.bsm and 1-Medical.bsm. Exercise the affected path on each map.
     Record actual observations. A skipped map supplies no evidence.
     For map-independent documentation, CI or tooling, write "Map-independent: " and explain why. -->

## Related issue and review order <!-- ds:issue -->

<!-- Replace this comment with # and the issue number in this repository (for example, #123),
     or enter None for a small PR (at most 1000 additions plus deletions and at most 20 files). -->

Change purpose:

<!-- Enter exactly one of bugfix, feature or maintenance in the field above. Use lowercase.
     Small PRs (up to 1000 additions plus deletions and up to 20 files) can be opened directly.
     Any PR over 1000 additions plus deletions or over 20 changed files requires prior maintainer
     agreement in the linked issue, the large-pr-approved label, and a commit review order below.
     For an approved wave, record the maintainer approval, snapshot and review unit here.
     Mention an issue for a partial fix. Use a closing keyword only for a fully demonstrated fix. -->

## AI disclosure <!-- ds:ai -->

AI-assisted contributions are welcome. Choose one level (include help with research, drafting, implementation, tests or review).

- [ ] None (hand-written) <!-- ds:ai-none -->
- [ ] Assisted (research, review, small snippets) <!-- ds:ai-assisted -->
- [ ] Substantial / Agent-driven <!-- ds:ai-substantial -->

<!-- For assisted or agent-driven work, complete all three fields below so reviewers know what was generated
     and who verified them. Name the tool, the specific model ID or version (not just a generic product name),
     and summarize what the AI did and who performed the local checks. Leave these lines empty for None. -->
- Tools and interfaces:
- Models and versions:
- Workflow and affected work:

## Verification <!-- ds:verify -->

<!-- Verify that engine and importer changes work without hardcoded map-specific export IDs, actor names or controllers. -->

- [ ] The diff reviewer is named above and checked the scope, evidence and regression risks. For an approved wave, the diff matches the approved snapshot and review unit. <!-- ds:read -->
- [ ] I verified that the required checks were run and recorded who ran each one, the tested revision, commands and results. <!-- ds:tested -->
- [ ] I verified the change against the base-game scope and the map coverage described above. <!-- ds:scope -->
- [ ] I verified implementation provenance and the right to share the evidence. The commits and attachments contain no decompiled original source, original game files or extracted assets. <!-- ds:clean -->
- [ ] I checked that the contribution, including its commit messages and user-facing text, is in English. <!-- ds:english -->
