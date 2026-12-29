'use strict'

const { test } = require('node:test')
const assert = require('node:assert/strict')
const { campaign, checkCampaign } = require('../../scripts/check-campaign.cjs')

function success(name, elapsed = 0) {
  return {
    status: 0,
    stdout: JSON.stringify({ MapName: name.slice(0, -4), LoadMilliseconds: elapsed, PeakWorkingSet64: 1024 })
  }
}

function simulate({ names = campaign, first, listing, free = 8 * 1024 ** 3 } = {}) {
  const calls = []
  const rows = []
  const code = checkCampaign((command, map) => {
    if (command === 'list-maps') return listing ?? { status: 0, stdout: names.join('\r\n') + '\r\n' }
    assert.equal(command, 'load-stats')
    calls.push(map)
    return calls.length === 1 && first ? first : success(map)
  }, () => free, row => rows.push(row))
  return { code, calls, rows }
}

test('loads the entire campaign in order and preserves actual filename case', () => {
  const names = campaign.map(name => name.toUpperCase())
  const { code, calls, rows } = simulate({ names: [...names].reverse() })
  assert.equal(code, 0)
  assert.equal(rows.length, 15)
  assert.deepEqual(calls, names)
  assert.ok(rows.every(row => row.status === 'ok' && row.loadMs === 0 && row.peakWorkingSetBytes === 1024))
})

test('one unexpected map cannot substitute for a missing campaign map', () => {
  const { code, calls, rows } = simulate({ names: ['Extra.bsm', ...campaign.slice(1)] })
  assert.equal(code, 1)
  assert.equal(calls.length, 14)
  assert.equal(rows[0].status, 'unexpected_maps')
  assert.equal(rows[1].status, 'missing')
})

test('does not load ambiguous filenames', () => {
  const { code, calls, rows } = simulate({ names: [...campaign, campaign[0].toUpperCase()] })
  assert.equal(code, 1)
  assert.equal(calls.length, 14)
  assert.equal(rows[0].status, 'duplicate')
})

test('discovery failure or low free memory prevents a load', () => {
  for (const options of [{ listing: { status: 1 } }, { free: 0 }]) {
    const { code, calls } = simulate(options)
    assert.equal(code, 1)
    assert.equal(calls.length, 0)
  }
})

for (const [label, first, expected] of [
  ['timeout', { error: { code: 'ETIMEDOUT' } }, 'timeout'],
  ['unavailable process', { error: { code: 'ENOENT' } }, 'launch_error'],
  ['nonzero exit', { status: 1 }, 'failed'],
  ['malformed JSON', { status: 0, stdout: '{' }, 'invalid_output'],
  ['wrong map', success(campaign[1]), 'invalid_output'],
  ['missing time', success(campaign[0], null), 'invalid_output'],
  ['negative time', success(campaign[0], -1), 'invalid_output']
]) {
  test(label + ' marks the run failed without losing later results', () => {
    const { code, calls, rows } = simulate({ first })
    assert.equal(code, 1)
    assert.equal(calls.length, 15)
    assert.equal(rows[0].status, expected)
    assert.equal(rows[14].status, 'ok')
  })
}
