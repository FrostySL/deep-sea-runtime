const test = require('node:test')
const assert = require('node:assert/strict')
const { readFileSync } = require('node:fs')
const { join } = require('node:path')
const { createHash } = require('node:crypto')
const { evaluate } = require('./run-pr-guard.cjs')
const { filledBody, base, head } = require('./policy-fixture.cjs')

const template = readFileSync(process.env.DEEPSEA_TEST_PR_TEMPLATE ?? join(__dirname, '..', 'PULL_REQUEST_TEMPLATE.md'), 'utf8')
const merge = 'c'.repeat(40)
const tree = 'd'.repeat(40)
const main = 'e'.repeat(40) // The current main tip can differ from the merge base.

function example(bodyOptions) {
  const bytes = Buffer.from('Source text.\n')
  const sha = createHash('sha1').update(`blob ${bytes.length}\0`).update(bytes).digest('hex')
  const pr = { number: 8, state: 'open', draft: false, base: { ref: 'main', sha: main, repo: { url: 'https://example.org/repos/org/project' } },
    head: { sha: head }, mergeable: true, merge_commit_sha: merge, body: filledBody(template, bodyOptions),
    additions: 4, deletions: 1, changed_files: 1, created_at: '2026-04-02T00:00:00Z', labels: [] }
  const issue = { id: 1, number: 123, repository_url: pr.base.repo.url, created_at: '2026-04-01T00:00:00Z', updated_at: '2026-04-01T01:00:00Z' }
  const entry = { path: 'src/test.txt', mode: '100644', type: 'blob', size: bytes.length, sha }
  const file = { filename: entry.path, status: 'added', sha }
  const files = [file], comments = [], events = [], open = [pr], statuses = [], failures = []
  const core = { warning() {}, setFailed(message) { failures.push(message) } }
  const rest = {
    pulls: { get: async () => ({ data: structuredClone(pr) }), listFiles() {}, list() {} },
    git: {
      getCommit: async ({ commit_sha }) => ({ data: commit_sha === head
        ? { sha: head, tree: { sha: tree } } : { sha: merge, parents: [{ sha: main }, { sha: head }] } }),
      getTree: async () => ({ data: { sha: tree, truncated: false, tree: [entry] } }),
      getBlob: async () => ({ data: { sha, encoding: 'base64', size: bytes.length, content: bytes.toString('base64') } })
    },
    repos: {
      compareCommitsWithBasehead: async ({ basehead }) => {
        assert.equal(basehead, main + '...' + head)
        return { data: { merge_base_commit: { sha: base } } }
      },
      createCommitStatus: async status => statuses.push(status)
    },
    issues: {
      get: async () => ({ data: structuredClone(issue) }), listComments() {},
      createComment: async ({ body }) => comments.push({ body, id: 12, user: { login: 'github-actions[bot]', type: 'Bot' } }),
      updateComment: async ({ comment_id, body }) => { comments.find(c => c.id === comment_id).body = body }
    }
  }
  const github = { rest, paginate: async (method, args) => {
    assert.equal(args.per_page, 100)
    if (method === rest.pulls.listFiles) return files
    if (method === rest.pulls.list) return open
    if (method === rest.issues.listComments) return comments
    if (method === 'GET /repos/{owner}/{repo}/issues/{issue_number}/events') return events
    throw Error('Unexpected API call.')
  } }
  const context = { repo: { owner: 'org', repo: 'project' }, sha: main, payload: { number: 8 }, runId: 1, serverUrl: 'https://example.org' }
  async function run() {
    await evaluate({ github, context, core, template, approverIds: '42' })
    assert.ok(statuses.every(s => s.sha === merge && s.context === 'Deep Sea PR policy'))
    return statuses.map(s => s.state)
  }
  return { pr, issue, entry, file, files, comments, events, open, statuses, failures, rest, run, context }
}

test('approves a complete bugfix on the merge commit, including a file without a REST patch', async () => {
  const ex = example()
  assert.deepEqual(await ex.run(), ['pending', 'success'])
  assert.equal(ex.failures.length, 0)
})

test('approves a small feature without prior approval or a linked issue', async () => {
  const ex = example({ purpose: 'feature', issue: 'None' })
  assert.deepEqual(await ex.run(), ['pending', 'success'])
  assert.equal(ex.failures.length, 0)
})

test('requires attribution when an incomplete draft becomes ready', async () => {
  const ex = example({ reviewer: '' })
  ex.pr.draft = true
  assert.deepEqual(await ex.run(), ['pending', 'failure'])
  ex.pr.draft = false
  assert.deepEqual((await ex.run()).slice(-2), ['pending', 'failure'])
  assert.match(ex.comments[0].body, /Diff reviewed by/)
  ex.pr.body = filledBody(template, { reviewer: 'Sam Example (maintainer)' })
  assert.deepEqual((await ex.run()).slice(-2), ['pending', 'success'])
  assert.equal(ex.comments.length, 1)
})

function largePr() {
  const ex = example({ purpose: 'feature', issue: '#123', reviewOrder: 'Read the parser before the test fixture.' })
  ex.pr.additions = 1001
  ex.pr.labels.push({ name: 'large-pr-approved' })
  ex.events.push({ event: 'labeled', id: 5, created_at: '2026-04-03T00:00:00Z', label: { name: 'large-pr-approved' }, actor: { id: 42 } })
  return ex
}

test('recognizes an earlier agreement and the latest effective maintainer approval', async () => {
  const ex = largePr()
  assert.deepEqual(await ex.run(), ['pending', 'success'])
})

test('accepts a linked issue created after an early draft PR once approved by a maintainer', async () => {
  const ex = largePr()
  ex.issue.created_at = ex.pr.created_at
  assert.deepEqual(await ex.run(), ['pending', 'success'])
})

for (const [name, arrange] of [
  ['unapproved label actor', ex => { ex.events.at(-1).actor.id = 3 }],
  ['revoked approval', ex => { ex.events.unshift({ ...ex.events[0], event: 'unlabeled', id: 6 }) }],
  ['issue redirected to another repository', ex => { ex.issue.repository_url += '/moved' }],
  ['PR link used in place of an issue', ex => { ex.issue.pull_request = {} }],
  ['shared merge preview', ex => { ex.open.push({ ...ex.pr, number: 9 }) }],
  ['restricted former name on rename', ex => { ex.file.status = 'renamed'; ex.file.previous_filename = 'data.bin' }],
  ['symbolic link', ex => { ex.entry.mode = '120000' }],
  ['over-budget blob', ex => { ex.entry.size = 2 ** 21 }],
  ['over-limit file listing', ex => { ex.pr.changed_files = 3001 }]
]) {
  test('rejects ' + name, async () => {
    const ex = largePr()
    arrange(ex)
    assert.deepEqual(await ex.run(), ['pending', 'failure'])
    assert.equal(ex.comments.length, 1)
    assert.equal(ex.failures.length, 1)
  })
}

for (const [name, arrange] of [
  ['unverified merge parents', ex => { ex.pr.base.sha = head }],
  ['old guard revision', ex => { ex.context.sha = head }],
  ['incomplete file listing', ex => { ex.files.length = 0 }],
  ['truncated Git tree', ex => { ex.rest.git.getTree = async () => ({ data: { sha: tree, truncated: true } }) }],
  ['mismatched blob content', ex => { const get = ex.rest.git.getBlob; ex.rest.git.getBlob = async () => { const result = await get(); result.data.content = ''; return result } }],
  ['API failure', ex => { ex.rest.git.getBlob = async () => { throw Error('Unavailable') } }],
  ['body change during verification', ex => { const get = ex.rest.git.getBlob; ex.rest.git.getBlob = () => { ex.pr.body = ''; return get() } }]
]) {
  test('fails closed on ' + name, async () => {
    const ex = example()
    arrange(ex)
    const states = await ex.run()
    assert.deepEqual(states, name === 'unverified merge parents' ? [] : ['pending', 'error'])
    assert.equal(ex.comments.length, 0)
    assert.equal(ex.failures.length, 1)
  })
}

test('changes a single bot comment after a body edit, ignoring a copied marker', async () => {
  const ex = example()
  ex.comments.push({ id: 1, user: { login: 'contributor', type: 'User' }, body: '<!-- deep-sea-pr-guard:v1 -->' })
  ex.pr.body = ''
  await ex.run()
  assert.equal(ex.comments.length, 2)
  assert.match(ex.comments[1].body, /before/i)
  ex.pr.body = filledBody(template)
  await ex.run()
  assert.equal(ex.comments.length, 2)
  assert.match(ex.comments[1].body, /passed/)
  assert.equal(ex.statuses.at(-1).state, 'success')
})

test('rechecks the approval event immediately before success', async () => {
  const ex = largePr()
  const readBlob = ex.rest.git.getBlob
  ex.rest.git.getBlob = async args => {
    ex.events.push({ ...ex.events[0], id: 6, actor: { id: 3 } })
    return readBlob(args)
  }
  assert.deepEqual(await ex.run(), ['pending', 'error'])
  assert.equal(ex.failures.length, 1)
})
