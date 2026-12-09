const ids = ['summary', 'kinds', 'before', 'after', 'local', 'maps', 'issue', 'ai', 'verify']
const kinds = ['visual', 'logic', 'docs-ci', 'refactor']
const aiLevels = ['ai-none', 'ai-assisted', 'ai-substantial']
const confirmations = ['read', 'tested', 'scope', 'clean', 'english']
const maps = ['0-Lighthouse.bsm', '1-Welcome.bsm', '1-Medical.bsm']
const localFields = ['Commands', 'Test or check', 'Result and exit status', 'Environment']
const reviewerField = 'Diff reviewed by'
const legacyReadTitle = 'I reviewed the PR diff and can explain its scope, evidence and trade-offs. For an approved wave, I checked it against the approved snapshot and review unit.'
const aiFields = ['Tools and interfaces', 'Models and versions', 'Workflow and affected work']
const meaningful = value => Boolean(value && value.trim()) &&
  !/^(?:todo|tbd|unknown|skip(?:ped)?|not (?:applicable|yet|tested|run|executed)|n\/?a|none|pending|[-.]+|<[^>]+>|\[[^\]]+\])$/i.test(value.trim())

function readForm(text) {
  const content = new Map()
  const headings = new Map()
  const boxes = new Map()
  const faults = []
  let section, fence, container
  const clean = text.replace(/\r/g, '').replace(/<!--[\s\S]*?(?:-->|$)/g, s =>
    /^<!-- ds:[a-z-]+ -->$/.test(s) ? s : s.replace(/[^\n]/g, ' '))
  for (const raw of clean.split('\n')) {
    if (!fence) {
      const tag = /^ {0,3}<(pre|blockquote|details|div|script|style|template)\b/i.exec(raw)
      if (container || tag) {
        container ??= tag[1].toLowerCase()
        if (['before', 'after', 'local'].includes(section) &&
            !['script', 'style', 'template'].includes(container)) {
          content.get(section).push({ plain: false, line: raw })
        }
        if (raw.toLowerCase().includes(`</${container}>`)) container = undefined
        continue
      }
    }
    const delim = /^ {0,3}(`{3,}|~{3,})(.*)$/.exec(raw)
    if (delim && !fence) {
      fence = delim[1]
      continue
    }
    if (delim && delim[1][0] === fence?.[0] && delim[1].length >= fence.length && !delim[2].trim()) {
      fence = null
      continue
    }
    if (!fence && /^\s*>/.test(raw)) continue
    if (!fence && /^##(?: |$)/.test(raw)) {
      const h = /^## (.+?) <!-- ds:([a-z-]+) -->\s*$/.exec(raw)
      section = h?.[2]
      if (section) {
        if (headings.has(section)) faults.push('Use each form heading once.')
        headings.set(section, h[1])
        content.set(section, [])
      }
      continue
    }
    if (!section) continue
    const box = !fence && /^- \[([ xX])\] (.+?) <!-- ds:([a-z-]+) -->\s*$/.exec(raw)
    if (box) {
      if (boxes.has(box[3])) faults.push('Use each form checkbox once.')
      boxes.set(box[3], { section, title: box[2], selected: box[1] !== ' ' })
    } else {
      content.get(section).push({ plain: !fence, line: raw })
    }
  }
  return { headings, boxes, content, faults }
}

function readFields(rows, names, faults) {
  const values = new Map()
  let name
  for (const { plain, line } of rows) {
    const h = plain && /^- ([^:]+):\s*(.*)$/.exec(line)
    if (h && names.includes(h[1])) {
      name = h[1]
      if (values.has(name)) faults.add(`Use the ${name} field once.`)
      values.set(name, [h[2]])
    } else if (name) {
      values.get(name).push(line)
    }
  }
  return (key, { inline = false } = {}) => {
    const lines = values.get(key)
    return inline ? lines?.[0].trim() : lines?.join('\n').trim()
  }
}

function readVisualComparison(rows) {
  const notes = []
  const fields = []
  for (const { plain, line } of rows) {
    const field = plain && /^ {0,3}Test evidence:(.*)$/.exec(line)
    if (field) fields.push(field[1])
    else notes.push(line)
  }

  const narrative = notes.join('\n')
  const entry = fields.length === 1 && /^([^|]*)\|(.*)$/.exec(fields[0])
  if (!entry) return { narrative }

  const [name, result] = entry.slice(1).map(value => value.trim().replace(/^`([^`]+)`$/, '$1').trim())
  const output = result.replace(/https?:\/\/\S+/gi, '').trim()
  const verdict = /^(?:(?:(?:the |all )?tests?|it) )?(?:pass(?:ed)?|fail(?:ed)?|ok|success|failure|fixed|better|works?(?: now| as expected)?|looks? (?:good|better)|as expected|(?:observed )?result)[.!]?$/i
  if (!meaningful(name) || !/[\p{L}\p{N}]/u.test(name) || /^(?:test(?: name)?|synthetic (?:test|check))$/i.test(name) ||
      !meaningful(output) || !/[\p{L}\p{N}]/u.test(output) || verdict.test(output)) {
    return { narrative }
  }
  return { narrative, name, result }
}

function inspectPolicy(pr, { base, head, template }, faults) {
  const metrics = [pr.additions, pr.deletions, pr.changed_files]
  if (!metrics.every(n => Number.isSafeInteger(n) && n >= 0) ||
      ![base, head].every(sha => /^[0-9a-f]{40}$/.test(sha)) ||
      !Array.isArray(pr.labels) || !pr.labels.every(l => typeof l?.name === 'string')) {
    throw new Error('Incomplete pull request metadata.')
  }

  const large = pr.additions + pr.deletions > 1000 || pr.changed_files > 20
  const labels = new Set(pr.labels.map(l => l.name))
  if (labels.has('out-of-scope')) faults.add('A maintainer marked this change as outside the base-game scope.')
  if (labels.has('needs-evidence')) faults.add('A maintainer requested additional evidence.')

  const reference = readForm(template)
  if (reference.faults.length || reference.headings.size !== ids.length || reference.boxes.size !== 12) {
    throw new Error('Invalid trusted pull request template.')
  }
  const body = pr.body ?? ''
  const form = readForm(body)
  for (const f of form.faults) faults.add(f)
  const rows = key => form.content.get(key) || []
  const value = key => rows(key).map(x => x.line).join('\n').trim()
  for (const key of ids) {
    if (!reference.headings.has(key)) throw new Error('Invalid trusted template')
    if (reference.headings.get(key) !== form.headings.get(key)) {
      faults.add(`Restore the "${reference.headings.get(key)}" heading from the template.`)
    }
  }
  for (const key of [...kinds, ...aiLevels, ...confirmations]) {
    const original = reference.boxes.get(key)
    const submitted = form.boxes.get(key)
    if (!original) throw new Error('Invalid trusted template')
    const legacyRead = key === 'read' && submitted?.title === legacyReadTitle
    if (!submitted || original.section !== submitted.section || (original.title !== submitted.title && !legacyRead)) {
      faults.add('Restore the original form checkboxes.')
    }
  }
  if (form.headings.size !== ids.length || form.boxes.size !== reference.boxes.size) {
    faults.add('Keep the original nine section headings and twelve checkboxes.')
  }
  const selected = key => form.boxes.get(key)?.selected === true
  if (!meaningful(value('summary'))) faults.add('Describe what changed and why.')
  if (!kinds.some(selected)) faults.add('Select the applicable change types.')
  const visual = selected('visual')
  const comparisons = {}
  for (const field of ['before', 'after']) {
    const text = value(field)
    const { narrative, name, result } = visual ? readVisualComparison(rows(field)) : { narrative: text }
    const observation = narrative.replace(/\b[0-9a-f]{40}\b/gi, '').replace(/<[^>]+>|https?:\/\/\S+/gi, '')
      .replace(/[`*#[\]()!:|+-]/g, '').trim()
    if (!meaningful(observation) && !result) {
      faults.add(`Complete the ${field} comparison with a concrete observation.`)
    }
    comparisons[field] = { media: /https:\/\/[^\s"')<>]+/i.test(narrative), name }
  }
  if (visual) {
    const { before, after } = comparisons
    const pairedTests = before.name && before.name === after.name
    if (!(before.media && after.media) && !pairedTests) {
      faults.add('Link both comparison views, or fill in "Test evidence: <test name> | <observed result>" in Before and After with the same synthetic test and its observed result on each revision.')
    }
  }
  const local = readFields(rows('local'), [...localFields, reviewerField], faults)
  for (const key of localFields) if (!meaningful(local(key))) faults.add(`Complete the ${key} field.`)
  const reviewer = local(reviewerField, { inline: true })
    ?.replace(/^[*`_]+|[*`_]+$/g, '').replace(/[.!?]+$/, '').trim()
  const placeholder = /^(?:name|reviewer(?: name)?|(?:a )?(?:named )?tool|contributor, maintainer or named tool|ai|assistant|reviewed|yes|done)$/i
  if (!meaningful(reviewer) || !/[\p{L}\p{N}]/u.test(reviewer) || placeholder.test(reviewer)) {
    faults.add('Name the contributor, maintainer or tool that reviewed the diff in the Diff reviewed by field.')
  }
  const exitResult = local('Result and exit status') || ''
  if (!/(?:\bexit(?:\s+(?:code|status))?\s*[:=]?\s*-?\d+\b|^\s*-?\d+\s*$)/i.test(exitResult)) {
    faults.add('Give the observed exit code in the local result field.')
  }
  if (selected('visual') || selected('logic')) {
    const records = rows('maps').filter(r => r.plain && r.line.startsWith('- '))
      .map(r => r.line.slice(2).split('|').map(s => s.trim()))
    for (const map of maps) {
      const found = records.filter(r => r[0] === map)
      if (found.length !== 1 || found[0].length !== 4 || !found[0].slice(1).every(meaningful)) {
        faults.add(`Record the operation, texture setting and both observations for ${map}.`)
      }
    }
  } else if (!meaningful(/^Map-independent:\s*([\s\S]+)$/.exec(value('maps'))?.[1])) {
    faults.add('Explain why this change is map-independent or select the applicable runtime type.')
  }
  const lines = rows('issue').filter(row => row.plain).map(row => row.line.trim()).filter(Boolean)
  const issue = /^#([1-9]\d{0,8})$/.exec(lines[0] || '')
  if (!issue && lines[0] !== 'None') faults.add('Enter a repository issue number or None on the first issue line.')
  const purposeLines = lines.filter(line => /^Change purpose:/.test(line))
  const purpose = purposeLines.length === 1 &&
    /^Change purpose: (bugfix|feature|maintenance)$/.exec(purposeLines[0])?.[1]
  if (!purpose) faults.add('Complete Change purpose with exactly one of bugfix, feature or maintenance.')
  const requiresApproval = large
  if (large && !issue) {
    faults.add('Link a repository issue for any PR over 1000 changed lines or 20 files.')
  }
  if (requiresApproval && !labels.has('large-pr-approved')) {
    faults.add('Ask a maintainer to confirm the agreed scope with the large-pr-approved label.')
  }
  const reviewOrder = lines.slice(1).filter(line => !purposeLines.includes(line)).join(' ')
  if (large && !meaningful(reviewOrder)) {
    faults.add('Describe the commit review order for this large change.')
  }
  const ai = readFields(rows('ai'), aiFields, faults)
  if (aiFields.some(key => ai(key) === undefined)) faults.add('Restore the three AI detail field names.')
  if (aiLevels.filter(selected).length !== 1) faults.add('Select exactly one AI disclosure level.')
  else if (selected('ai-none')) {
    if (aiFields.some(key => ai(key))) faults.add('Reconcile the AI disclosure level and its detail fields.')
  } else {
    for (const key of aiFields) if (!meaningful(ai(key))) faults.add(`Complete the ${key} field.`)
    const model = ai('Models and versions') || ''
    // Named model IDs need not include a digit. Flag generic tool names and routing placeholders.
    const generic = /^(?:ai|chatgpt|codex(?: cli)?|(?:github )?copilot|claude(?: code)?|gemini(?: cli)?|cursor|aider|gpt|unknown|auto|latest|ultra|high)$/i
    const modelNames = model.replace(/[*`]/g, '').split(/[,;\n]/).map(name => name.trim()).filter(Boolean)
    if (!modelNames.length || modelNames.some(name => generic.test(name) || !/[a-z]/i.test(name) ||
        /^(?:undisclosed|not (?:shown|known|available))\b/i.test(name))) {
      faults.add('Identify the specific model used by each tool or agent group.')
    }
  }
  if (!confirmations.every(selected)) faults.add('Complete every verification checkbox.')
  return { issueNumber: issue ? Number(issue[1]) : null, requiresApproval }
}

module.exports = { inspectPolicy }
