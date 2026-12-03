// Build every synthetic submission from the trusted template used by the workflow.
const base = 'a'.repeat(40)
const head = 'b'.repeat(40)

function filledBody(template, { purpose = 'bugfix', issue = 'None', kind = 'docs-ci', ai = false, reviewOrder = '',
  reviewer = ai ? 'Codex CLI (GPT-5.2)' : '@sample-reviewer' } = {}) {
  const maps = ['0-Lighthouse.bsm', '1-Welcome.bsm', '1-Medical.bsm']
  const selected = new Set([kind, ai ? 'ai-assisted' : 'ai-none', 'read', 'tested', 'scope', 'clean', 'english'])
  const evidence = {
    summary: 'Retain the tested revision in the comparison output.',
    before: 'The old output omitted the revision.',
    after: 'The output now includes the tested revision.',
    maps: kind === 'logic' || kind === 'visual'
      ? maps.map(map => '- ' + map + ' | capture with original textures | blank revision | revision present').join('\n')
      : 'Map-independent: the comparison tool reads two result records.',
    issue
  }
  if (kind === 'visual') {
    evidence.before += ' https://example.org/before'
    evidence.after += ' https://example.org/after'
  }
  const fields = {
    'Commands': 'node --test',
    'Test or check': 'Comparison output',
    'Result and exit status': 'The comparison includes the revision. Exit 0.',
    'Environment': 'Linux with Node 24',
    'Diff reviewed by': reviewer
  }
  if (ai) {
    fields['Tools and interfaces'] = 'Codex CLI'
    fields['Models and versions'] = 'GPT-5.2'
    fields['Workflow and affected work'] = 'The assistant drafted the assertion. I ran the check and verified its output.'
  }

  return template.replace(/\r\n/g, '\n')
    .replace(/^(## .+ <!-- ds:([a-z-]+) -->)$/gm, (line, _, key) => evidence[key] ? line + '\n\n' + evidence[key] : line)
    .replace(/^- \[ \] .+ <!-- ds:([a-z-]+) -->$/gm, (line, key) => selected.has(key) ? line.replace('[ ]', '[x]') : line)
    .replace(/^- ([^:\n]+):$/gm, (line, name) => fields[name] ? line + ' ' + fields[name] : line)
    .replace(/^Change purpose:$/m, 'Change purpose: ' + purpose + (reviewOrder ? '\n' + reviewOrder : ''))
}

module.exports = { filledBody, base, head }
