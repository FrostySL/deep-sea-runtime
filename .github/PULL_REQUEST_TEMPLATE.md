<!-- Write in English. Keep the headings, checkboxes and field names.
     Use a draft while collecting evidence. Keep game files and extracted assets out of Git and attachments. -->

## What changed and why? <!-- ds:summary -->

<!-- Describe the problem, who encounters it, and the base-game behavior or project workflow this change supports. -->

## Change types <!-- ds:kinds -->

Select every type that applies. For an engine or importer refactor, also select the affected runtime type.

- [ ] Visuals, animation, UI or player-facing gameplay <!-- ds:visual -->
- [ ] Parser, engine logic, scripting, AI, audio or save/load <!-- ds:logic -->
- [ ] Documentation, CI or map-independent tooling <!-- ds:docs-ci -->
- [ ] Behavior-preserving refactor <!-- ds:refactor -->

## Before <!-- ds:before -->

<!-- Give the full commit SHA of the merge base with main. Describe what you observed.
     For a visual change, choose one form of evidence for both revisions.
     For media, attach a shareable before image or link to the before segment of a comparison clip.
     Synthetic image pairs are welcome. Use ./scripts/capture-pr.ps1 for repeatable in-game captures.
     For synthetic test output, run the named test on the merge base. Add the following line outside
     this comment, replacing both placeholders with the test name and the result you actually observed.
     Test evidence: <test name> | <observed result>
     For a logic fix or feature, name the unit or integration test, its input and the failure or missing behavior.
     For docs, CI or a refactor, show the old instruction, job output or baseline result. -->

## After <!-- ds:after -->

<!-- Give the full commit SHA of the PR head. Repeat the same case and show the result.
     For media, attach the matching after image or link to the after segment of the comparison clip.
     Match the map, camera pose, FOV, input, frame, renderer, resolution and texture settings.
     For synthetic test output, rerun the same test on the PR head. Add the following line outside
     this comment with the identical test name and the value, output or failure observed on this revision.
     Test evidence: <test name> | <observed result>
     For either form of visual evidence, record what you observed before and after on each of the
     three baseline maps under Map coverage.
     For a refactor, identify the observable values that stayed the same. -->

## How I verified this locally <!-- ds:local -->

<!-- Give the commands you ran, the named test or check, the relevant output and the exit status.
     Record the applicable build and test runs, including ./scripts/test.ps1 -Mode UnitOnly and,
     for game-data changes, ./scripts/test.ps1 -Mode WithGameData. Include the OS, renderer and versions.
     For captures, record the shot settings and whether you enabled the Remastered texture overlay.
     Share short, redacted results you can publish. -->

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

<!-- Replace this comment with # and the issue number in this repository (for example, #123).
     You may enter None only for a bugfix with at most 500 additions plus deletions and at most 15 files. -->

Change purpose:

<!-- Enter exactly one of bugfix, feature or maintenance in the field above. Use lowercase.
     Every feature, and every PR over 500 additions plus deletions or over 15 changed files, requires
     prior maintainer agreement in the linked issue. The maintainer applies large-pr-approved to the PR.
     For a large PR, list the commits in review order below and say what each demonstrates. -->

## AI disclosure <!-- ds:ai -->

Choose one. Include help with research, drafting, implementation, tests and review.

- [ ] None (hand-written) <!-- ds:ai-none -->
- [ ] Assisted (research, review, small snippets) <!-- ds:ai-assisted -->
- [ ] Substantial / Agent-driven <!-- ds:ai-substantial -->

<!-- For assisted or agent-driven work, complete all three fields below. Identify the actual model for
     each tool or agent group, including review agents. Record the displayed model version or model ID
     and any reasoning setting separately. Describe the setup (single chat, agents, prompts or scripts),
     their tasks or files, and the work you checked or wrote yourself. Leave these lines empty for None. -->
- Tools and interfaces:
- Models and versions:
- Workflow and affected work:

## Personal verification <!-- ds:verify -->

<!-- Verify that engine and importer changes work without hardcoded map-specific export IDs, actor names or controllers. -->

- [ ] I have read every changed line and can explain the implementation, tests and trade-offs myself. <!-- ds:read -->
- [ ] I personally ran the applicable local build and tests, including documentation checks for docs changes, and recorded my commands and results above. <!-- ds:tested -->
- [ ] I verified the change against the base-game scope and the map coverage described above. <!-- ds:scope -->
- [ ] I used independently sourced implementation material and no decompiled original source. I included no original game files or extracted assets in commits or attachments. I have the right to share the evidence above. <!-- ds:clean -->
- [ ] I checked that the contribution, including its commit messages and user-facing text, is in English. <!-- ds:english -->
