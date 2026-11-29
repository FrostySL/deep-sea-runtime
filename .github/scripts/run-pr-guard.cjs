const { readFileSync } = require('node:fs')
const { join } = require('node:path')
const { createHash } = require('node:crypto')
const { setTimeout: sleep } = require('node:timers/promises')
const { inspectPolicy } = require('./policy.cjs')
const { checkPath, checkText, MAX_BLOB_BYTES, MAX_TOTAL_BYTES } = require('./files.cjs')

const policyName = 'Deep Sea PR policy'
const approvalLabel = 'large-pr-approved'
const commentMarker = '<!-- deep-sea-pr-guard:v1 -->'
const gitId = /^[a-f0-9]{40}$/
const eventsRoute = 'GET /repos/{owner}/{repo}/issues/{issue_number}/events'

function snapshot(pr) {
  return JSON.stringify([pr.state, pr.draft, pr.mergeable, pr.base.ref, pr.base.sha,
    pr.head.sha, pr.merge_commit_sha, pr.body, pr.labels.map(label => label.name).sort(),
    pr.additions, pr.deletions, pr.changed_files])
}

async function inspectFiles(github, repo, pr, issues) {
  if (pr.changed_files > 3000) {
    issues.add('Split this change so GitHub can list every file for inspection.')
    return
  }
  const files = await github.paginate(github.rest.pulls.listFiles, { ...repo, pull_number: pr.number, per_page: 100 })
  const commit = (await github.rest.git.getCommit({ ...repo, commit_sha: pr.head.sha })).data
  if (commit.sha !== pr.head.sha || !gitId.test(commit.tree?.sha)) throw Error('Head commit changed.')
  const tree = (await github.rest.git.getTree({ ...repo, tree_sha: commit.tree.sha, recursive: '1' })).data
  if (tree.sha !== commit.tree.sha || tree.truncated !== false) throw Error('Incomplete head tree.')
  const entries = new Map(tree.tree.map(entry => [entry.path, entry]))
  if (entries.size !== tree.tree.length || files.length !== pr.changed_files ||
      new Set(files.map(file => file.filename)).size !== files.length) throw Error('Incomplete file list.')

  let remaining = MAX_TOTAL_BYTES
  for (const file of files) {
    const entry = entries.get(file.filename)
    if (file.status === 'removed') {
      if (entry && entry.type !== 'tree') throw Error('Inconsistent deletion.')
      continue
    }
    if (!['added', 'modified', 'changed', 'copied', 'renamed'].includes(file.status) ||
        !entry || entry.sha !== file.sha || !gitId.test(entry.sha)) throw Error('Unverified file.')
    checkPath(file.filename, issues)
    if (['renamed', 'copied'].includes(file.status)) {
      if (!file.previous_filename) throw Error('Missing previous filename.')
      checkPath(file.previous_filename, issues)
    }
    if (entry.type !== 'blob' || !['100644', '100755'].includes(entry.mode)) {
      issues.add('Use regular source files. Links and submodules cannot be inspected.')
      continue
    }
    if (!Number.isSafeInteger(entry.size) || entry.size < 0) throw Error('Missing blob size.')
    if (entry.size > MAX_BLOB_BYTES || entry.size > remaining) {
      issues.add('Split the change into smaller source files within the inspection budget.')
      continue
    }
    remaining -= entry.size
    const blob = (await github.rest.git.getBlob({ ...repo, file_sha: entry.sha })).data
    if (blob.encoding !== 'base64' || blob.sha !== entry.sha || blob.size !== entry.size) throw Error('Incomplete blob.')
    const bytes = Buffer.from(blob.content, 'base64')
    const hash = createHash('sha1').update(`blob ${bytes.length}\0`).update(bytes).digest('hex')
    if (hash !== entry.sha || bytes.length !== entry.size) throw Error('Blob mismatch.')
    checkText(bytes, issues)
  }
}

async function linkedIssue(github, repo, pr, number) {
  if (!number) return null
  try {
    const { data } = await github.rest.issues.get({ ...repo, issue_number: number })
    if (data.number === number && data.repository_url === pr.base.repo.url && !data.pull_request) return data
  } catch (error) {
    if (error.status !== 404 && error.status !== 410) throw error
  }
  return null
}

async function currentApproval(github, args, ids) {
  const events = await github.paginate(eventsRoute, { ...args, per_page: 100 })
  const relevant = events.filter(event => ['labeled', 'unlabeled'].includes(event.event) &&
    event.label?.name === approvalLabel)
  // Do not rely on pagination order for approval provenance.
  if (relevant.some(event => !Number.isSafeInteger(event.id) || !Number.isFinite(Date.parse(event.created_at)))) {
    throw Error('Incomplete label history.')
  }
  relevant.sort((a, b) => Date.parse(a.created_at) - Date.parse(b.created_at) || a.id - b.id)
  const last = relevant.at(-1)
  return last?.event === 'labeled' && ids.has(String(last.actor?.id)) ? last.id : null
}

async function evaluate({ github, context, core, template, approverIds = process.env.LARGE_PR_APPROVER_IDS }) {
  const repo = context.repo
  const n = context.payload.number
  const args = { ...repo, issue_number: n }
  const current = async () => (await github.rest.pulls.get({ ...repo, pull_number: n })).data
  const status = (sha, state, description) => github.rest.repos.createCommitStatus({
    ...repo, sha, context: policyName, state, description,
    target_url: `${context.serverUrl}/${repo.owner}/${repo.repo}/actions/runs/${context.runId}`
  })
  let target
  try {
    let pr = await current()
    for (let retry = 0; pr.state === 'open' && pr.mergeable === null && retry < 4; retry++) {
      await sleep(1500)
      pr = await current()
    }
    if (pr.state !== 'open' || pr.base.ref !== 'main') throw Error('Inactive pull request.')
    if (pr.mergeable !== true || !gitId.test(pr.merge_commit_sha)) throw Error('Merge preview unavailable.')
    const merge = (await github.rest.git.getCommit({ ...repo, commit_sha: pr.merge_commit_sha })).data
    if (merge.sha !== pr.merge_commit_sha || merge.parents.length !== 2 ||
        merge.parents[0].sha !== pr.base.sha || merge.parents[1].sha !== pr.head.sha) throw Error('Merge parents changed.')
    const key = snapshot(pr)
    const stillCurrent = async () => {
      if (snapshot(await current()) !== key) throw Error('Pull request changed.')
    }
    target = merge.sha
    await stillCurrent()
    await status(target, 'pending', 'Reviewing the current pull request.')
    if (pr.base.sha !== context.sha) throw Error('The trusted base has changed.')
    if (![pr.additions, pr.deletions, pr.changed_files].every(value => Number.isSafeInteger(value) && value >= 0)) {
      throw Error('Missing change metrics.')
    }
    const comparison = (await github.rest.repos.compareCommitsWithBasehead({
      ...repo, basehead: `${pr.base.sha}...${pr.head.sha}`, per_page: 1, page: 1
    })).data
    const base = comparison.merge_base_commit?.sha
    if (!gitId.test(base)) throw Error('Missing comparison base.')
    const issues = new Set()
    const form = template ?? readFileSync(join(__dirname, '..', 'PULL_REQUEST_TEMPLATE.md'), 'utf8')
    const { issueNumber, requiresApproval } = inspectPolicy(pr, { base, head: pr.head.sha, template: form }, issues)
    const issue = await linkedIssue(github, repo, pr, issueNumber)
    if (issueNumber && !issue) issues.add('Link an existing issue in this repository.')
    const ids = new Set((approverIds || '').split(',').map(id => id.trim()).filter(id => /^[1-9]\d*$/.test(id)))
    let approval
    if (requiresApproval && issue && pr.labels.some(label => label.name === approvalLabel)) {
      if (Date.parse(issue.created_at) < Date.parse(pr.created_at)) {
        approval = await currentApproval(github, args, ids)
      }
      if (!approval) issues.add('Link the issue agreed before opening this PR and ask an authorized maintainer to apply large-pr-approved.')
    }
    await inspectFiles(github, repo, pr, issues)

    const open = await github.paginate(github.rest.pulls.list, { ...repo, state: 'open', base: 'main', per_page: 100 })
    if (open.some(other => other.number !== n && other.merge_commit_sha === target)) {
      issues.add('This merge preview is shared by two pull requests. Give each change a distinct commit before review.')
    }
    const comments = await github.paginate(github.rest.issues.listComments, { ...args, per_page: 100 })
    const previous = comments.find(c => c.user?.type === 'Bot' && c.user.login === 'github-actions[bot]' &&
      c.body?.startsWith(commentMarker))
    const report = [commentMarker, '### Pull request policy', '',
      `This pull request changes ${pr.additions + pr.deletions} lines across ${pr.changed_files} files.`, '',
      ...(issues.size ? [...issues].map(message => `- ${message}`) : ['All automated policy checks passed.'])].join('\n')
    await stillCurrent()
    if (previous && previous.body !== report) {
      await github.rest.issues.updateComment({ ...repo, comment_id: previous.id, body: report })
    } else if (!previous && issues.size) {
      await github.rest.issues.createComment({ ...args, body: report })
    }
    if (!issues.size && issue) {
      const latest = await linkedIssue(github, repo, pr, issueNumber)
      if (!latest || latest.id !== issue.id || latest.updated_at !== issue.updated_at ||
          (requiresApproval && (!approval || await currentApproval(github, args, ids) !== approval))) throw Error('Approval changed.')
    }
    await stillCurrent()
    await status(target, issues.size ? 'failure' : 'success',
      issues.size ? 'Address the items in the policy comment.' : 'The current pull request passed.')
    if (issues.size) core.setFailed('The pull request needs changes. See the policy comment for details.')
  } catch {
    // Leave a pending or missing status blocking the merge if GitHub cannot verify the target.
    if (target) {
      try {
        const latest = await current()
        if (latest.state === 'open' && latest.base.ref === 'main' && latest.merge_commit_sha === target) {
          await status(target, 'error', 'Verification was incomplete. Refresh the pull request and re-run the guard.')
        }
      } catch {
        core.warning('GitHub could not record the incomplete verification.')
      }
    }
    core.setFailed('Policy verification was incomplete. Check the merge preview, refresh the pull request, and re-run the guard.')
  }
}

module.exports = { evaluate, inspectFiles }
