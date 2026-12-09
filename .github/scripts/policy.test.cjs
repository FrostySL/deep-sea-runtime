const test = require('node:test')
const assert = require('node:assert/strict')
const { readFileSync } = require('node:fs')
const { join } = require('node:path')
const { inspectPolicy } = require('./policy.cjs')
const { checkPath, checkText, MAX_BLOB_BYTES } = require('./files.cjs')
const { filledBody, base, head } = require('./policy-fixture.cjs')

const template = readFileSync(process.env.DEEPSEA_TEST_PR_TEMPLATE ??
  join(__dirname, '..', 'PULL_REQUEST_TEMPLATE.md'), 'utf8')
const draft = filledBody(template)
const aiDraft = filledBody(template, { ai: true })
const approved = [{ name: 'large-pr-approved' }]
const large = filledBody(template, { issue: '#321', reviewOrder: 'Read the parser before the test fixture.' })
const feature = filledBody(template, { purpose: 'feature', issue: '#12', kind: 'logic', ai: true })
const legacyRead = 'I reviewed the PR diff and can explain its scope, evidence and trade-offs. For an approved wave, I checked it against the approved snapshot and review unit.'
const legacyBody = draft.replace(/^(- \[x\] ).+( <!-- ds:read -->)$/m, '$1' + legacyRead + '$2')
const reviewerLine = /^- Diff reviewed by:.*$/m

const visual = filledBody(template, { kind: 'visual' })
const beforeTest = 'Test evidence: OverlayRevisionLabel | Observed an empty revision label at frame 90.'
const afterTest = 'Test evidence: OverlayRevisionLabel | Observed all 40 revision characters at frame 90.'
const testedVisual = visual
  .replace(' https://example.org/before', '\n' + beforeTest)
  .replace(' https://example.org/after', '\n' + afterTest)
  .replace('- Test or check: Comparison output', '- Test or check: OverlayRevisionLabel')
const expandedCaptures = visual
  .replace(/^(.*revision\.) (https:\/\/example\.org\/(?:before|after))$/gm,
    '<details>\n$1\n<img src="$2">\n</details>')
  .replace('The comparison includes the revision. Exit 0.', '\n<pre>\nThe comparison includes the revision. Exit 0.\n</pre>')

function evaluate(body, meta) {
  const issues = new Set()
  const details = inspectPolicy({ additions: 1, deletions: 0, changed_files: 1, labels: [], body, ...meta },
    { base, head, template }, issues)
  return { issues: [...issues], ...details }
}

for (const [name, body, meta, number, needsApproval] of [
  ['small bugfix at both size limits', draft, { additions: 601, deletions: 399, changed_files: 20 }, null, false],
  ['small feature with three-map logic evidence without prior approval', feature, {}, 12, false],
  ['small feature without linked issue', filledBody(template, { purpose: 'feature', issue: 'None', kind: 'logic', ai: true }), {}, null, false],
  ['approved large bugfix', large, { additions: 600, deletions: 401, labels: approved }, 321, true],
  ['small maintenance with issue', filledBody(template, { purpose: 'maintenance', issue: '#8' }), {}, 8, false],
  ['small maintenance without issue', filledBody(template, { purpose: 'maintenance' }), {}, null, false],
  ['submitted old checkbox wording with a named reviewer', legacyBody, {}, null, false],
  ['diff reviewed by a maintainer', filledBody(template, { reviewer: 'Sam Example (maintainer)' }), {}, null, false],
  ['diff reviewed by a numeric GitHub handle', filledBody(template, { reviewer: '@12345' }), {}, null, false],
  ['before and after mentioning multiple commit SHAs alongside observations', draft.replace('The output now includes the tested revision.', base + ' ' + head + ' The output now includes the tested revision.'), {}, null, false],
  ['visual change with two links and three map results', filledBody(template, { kind: 'visual' }), {}, null, false],
  ['visual change with the same named test and measured before and after results', testedVisual, {}, null, false],
  ['test output containing a literal pipe', testedVisual.replace(beforeTest,
    'Test evidence: OverlayRevisionLabel | Output: label | 0 characters at frame 90.'), {}, null, false],
  ['test output supplies the only observation on both sides', testedVisual
    .replace('The old output omitted the revision.', '').replace('The output now includes the tested revision.', ''), {}, null, false],
  ['capture links inside HTML details and local output inside pre', expandedCaptures, {}, null, false],
  ['concrete model ID without a numeric version', aiDraft.replace('GPT-5.2', 'deepseek-reasoner'), {}, null, false],
  ['specific model and a completed verification section', aiDraft, {}, null, false]
]) {
  test('accepts ' + name, () => {
    assert.deepEqual(evaluate(body, meta), { issues: [], issueNumber: number, requiresApproval: needsApproval })
  })
}

for (const [name, body, meta, message] of [
  ['unfilled template', template, {}, /Describe what changed/],
  ['1001 lines without approval', large, { additions: 1001 }, /large-pr-approved/],
  ['21 files without approval', large, { changed_files: 21 }, /large-pr-approved/],
  ['approved large feature without issue', feature.replace('#12\n', 'None\n'), { additions: 1001, labels: approved }, /over 1000 changed lines or 20 files/],
  ['approved large bugfix without issue', draft, { additions: 1001, labels: approved }, /over 1000 changed lines or 20 files/],
  ['large change without review order', filledBody(template, { issue: '#45' }), { additions: 1001, labels: approved }, /review order/],
  ['small change without a reviewer field', draft.replace(reviewerLine, ''), {}, /Diff reviewed by/],
  ['approved large change without a reviewer field', large.replace(reviewerLine, ''), { additions: 1001, labels: approved }, /Diff reviewed by/],
  ['old diff checkbox with no attributed review', legacyBody.replace(reviewerLine, ''), {}, /Diff reviewed by/],
  ['blank reviewer field followed by a verifier note', draft.replace(reviewerLine, '- Diff reviewed by:\n  For details, see the results below.'), {}, /Diff reviewed by/],
  ['reviewer field inside a code block', draft.replace(reviewerLine, '```\n$&\n```'), {}, /Diff reviewed by/],
  ['duplicate reviewer fields', draft.replace(reviewerLine, '$&\n$&'), {}, /Use the Diff reviewed by field once/],
  ...['TBD', '**TODO.**', '<reviewer>', 'contributor, maintainer or named tool', 'AI'].map(reviewer => [
    'reviewer entered as ' + reviewer,
    filledBody(template, { reviewer }), {}, /Diff reviewed by/
  ]),
  ['missing change purpose', draft.replace('Change purpose: bugfix', 'Change purpose:'), {}, /Complete Change purpose/],
  ['duplicate change purpose', draft.replace('Change purpose: bugfix', 'Change purpose: bugfix\nChange purpose: feature'), {}, /Complete Change purpose/],
  ['before without an observation', draft.replace('The old output omitted the revision.', ''), {}, /before comparison/],
  ['after containing only a bare commit SHA', draft.replace('The output now includes the tested revision.', head), {}, /after comparison/],
  ['missing model', aiDraft.replace(' GPT-5.2', ''), {}, /Models and versions/],
  ['generic model', aiDraft.replace(' GPT-5.2', ' ChatGPT'), {}, /specific model/],
  ['conflicting disclosure', aiDraft.replace('- [ ] None (hand-written)', '- [x] None (hand-written)'), {}, /exactly one/],
  ['unconfirmed clean-room statement', draft.replace(/- \[x\](.*ds:clean -->)/, '- [ ]$1'), {}, /every verification/],
  ['renamed checkbox', draft.replace(/^(- \[x\] ).+( <!-- ds:read -->)$/m, '$1I skimmed.$2'), {}, /original form checkboxes/],
  ['quoted checkbox', draft.replace(/(- \[x\].*ds:tested -->)/, '> $1'), {}, /original form checkboxes/],
  ['checkbox inside a code block', draft.replace(/(- \[x\].*ds:read -->)/, '~~~\n$1\n~~~'), {}, /original form checkboxes/],
  ['checkbox inside HTML details', draft.replace(/(- \[x\].*ds:read -->)/, '<details>\n$1\n</details>'), {}, /original form checkboxes/],
  ...['SKIP', 'skipped', 'not tested'].map(value => [
    'map observation given as ' + value,
    feature.replace(/(^- 1-Medical\.bsm \|.*?) \| revision present$/m, '$1 | ' + value),
    {}, /1-Medical/
  ]),
  ['missing section marker', draft.replace('<!-- ds:ai -->', ''), {}, /heading/],
  ['missing visual attachment', visual.replace('https://example.org/after', ''), {}, /Test evidence/],
  ['one-sided test evidence', testedVisual.replace(beforeTest, ''), {}, /Test evidence/],
  ['one media link and a test result on the other side', testedVisual.replace(afterTest, 'https://example.org/after'), {}, /Test evidence/],
  ['unnamed test evidence', testedVisual.replace(beforeTest, 'Test evidence: | Empty label at frame 90.'), {}, /Test evidence/],
  ['placeholder test name', testedVisual.replaceAll('Test evidence: OverlayRevisionLabel', 'Test evidence: TBD'), {}, /Test evidence/],
  ['placeholder result', testedVisual.replace(afterTest, 'Test evidence: OverlayRevisionLabel | TBD'), {}, /Test evidence/],
  ['unsupported visual claim', testedVisual.replace(afterTest, 'Test evidence: OverlayRevisionLabel | looks good'), {}, /Test evidence/],
  ['test result containing only a link', testedVisual.replace(afterTest,
    'Test evidence: OverlayRevisionLabel | https://example.org/log'), {}, /Test evidence/],
  ['bare pass/fail assertions', testedVisual.replace(beforeTest, 'Test evidence: OverlayRevisionLabel | failed')
    .replace(afterTest, 'Test evidence: OverlayRevisionLabel | passed'), {}, /Test evidence/],
  ['different before and after tests', testedVisual.replace(afterTest, afterTest.replace('OverlayRevisionLabel', 'OverlayTimestamp')), {}, /Test evidence/],
  ['duplicate evidence entries in one section', testedVisual.replace(afterTest, afterTest + '\n' + afterTest), {}, /Test evidence/],
  ['test evidence with no local verification command', testedVisual.replace('- Commands: node --test', '- Commands:'), {}, /Commands/],
  ['test evidence with missing map coverage', testedVisual.replace(/^- 1-Medical\.bsm \|.*$/m, ''), {}, /1-Medical/],
  ['test evidence with missing verification checkbox', testedVisual.replace(/^- \[x\].*ds:tested -->$/m, ''), {}, /original form checkboxes/],
  ['incomplete three-map results', feature.replace(/^- 1-Medical\.bsm \|.*$/m, ''), {}, /1-Medical/],
  ['needs-evidence label', draft, { labels: [{ name: 'needs-evidence' }] }, /requested additional evidence/],
  ['out-of-scope label', draft, { labels: [{ name: 'out-of-scope' }] }, /outside the base-game scope/]
]) {
  test('rejects ' + name, () => {
    assert.match(evaluate(body, meta).issues.join('\n'), message)
  })
}

test('fails closed on invalid size metrics or a malformed trusted template', () => {
  assert.throws(() => evaluate(draft, { additions: null }), /metadata/)
  assert.throws(() => inspectPolicy({ additions: 0, deletions: 1, changed_files: 1, labels: [] },
    { base, head, template: '' }, new Set()), /trusted/)
})

test('checks all specified asset and build suffixes including mixed-case paths', () => {
  for (const ext of 'bsm blk u utx ukx usx uax ibf bdc fsb dds bik gltf glb nupkg webm exe dll zip'.split(' ')) {
    const issues = new Set()
    checkPath('src/fixture.' + ext.toUpperCase(), issues)
    assert.ok(issues.size, ext)
  }
})

test('checks complete source blobs for home paths, private names, credentials, binary and encoded content', () => {
  for (const fixture of [
    ['C:', 'Users', 'example'].join('\\'), ['', 'Users', 'example'].join('/'), ['', 'home', 'account'].join('/'),
    ['ref', 'eng'].join('-'), ['.ai', 'work'].join('-'), ['.co', 'dex'].join(''), ['ai', 'workflow', 'framework'].join('-'),
    ['cook', 'sdk'].join('-'), ['UCC', 'exe'].join('.'), ['Bio', 'DecookLibrary'].join(''), ['Bio', 'ExportPackage'].join(''),
    'version ' + 'https://git-lfs.github.com/spec/v1', 'ghp_' + 'A'.repeat(20), 'x'.repeat(160), '0xff,'.repeat(48),
    ('Z'.repeat(76) + '\n').repeat(3), Buffer.alloc(MAX_BLOB_BYTES + 1), Buffer.from([255, 254]), Buffer.from([0]),
    'line\r\n', 'MZ' + 'S'.repeat(16)
  ]) {
    const issues = new Set()
    checkText(Buffer.from(fixture), issues)
    assert.ok(issues.size > 0)
  }
})

test('source code may name retail file formats and contain example SHAs', () => {
  const issues = new Set()
  checkPath('.github/scripts/policy.test.cjs', issues)
  checkText(Buffer.from('Read S3TC texture blocks from Catalog.bdc and Level.bsm.\nRevision ' + base + '\n'), issues)
  assert.deepEqual([...issues], [])
})
