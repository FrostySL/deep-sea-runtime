'use strict'

// Reference set for the original PC campaign, independent of the installed file count.
const campaign = [
  '0-Lighthouse.bsm', '1-Medical.bsm', '1-Welcome.bsm', '2-Fisheries.bsm', '2-SubBay.bsm',
  '3-Arcadia.bsm', '3-Market.bsm', '4-Recreation.bsm', '5-Hephaestus.bsm', '5-Ryan.bsm',
  '6-Resi.bsm', '6-Slums.bsm', '7-BossFight.bsm', '7-Gauntlet.bsm', '7-Science.bsm'
]

function failure(result) {
  if (result.error) return result.error.code === 'ETIMEDOUT' ? 'timeout' : 'launch_error'
  return result.status === 0 ? null : 'failed'
}

function measure(result, name) {
  const status = failure(result)
  if (status) return { status }
  let stats
  try { stats = JSON.parse(result.stdout) } catch { return { status: 'invalid_output' } }
  if (stats?.MapName !== name.slice(0, -4) ||
      !Number.isFinite(stats.LoadMilliseconds) || stats.LoadMilliseconds < 0 ||
      !Number.isSafeInteger(stats.PeakWorkingSet64) || stats.PeakWorkingSet64 < 0) {
    return { status: 'invalid_output' }
  }
  return { status: 'ok', loadMs: stats.LoadMilliseconds, peakWorkingSetBytes: stats.PeakWorkingSet64 }
}

function checkCampaign(run, freeBytes, report) {
  const listing = run('list-maps')
  const error = failure(listing)
  if (error) {
    report({ stage: 'list-maps', status: error })
    return 1
  }
  const files = listing.stdout.split(/\r?\n/).filter(Boolean)
  const expected = new Set(campaign.map(name => name.toLowerCase()))
  const extra = files.filter(name => !expected.has(name.toLowerCase())).length
  if (extra) report({ status: 'unexpected_maps', count: extra })

  let failed = extra > 0
  for (const map of campaign) {
    const matches = files.filter(name => name.toLowerCase() === map.toLowerCase())
    let result
    if (matches.length !== 1) {
      result = { status: matches.length ? 'duplicate' : 'missing' }
    } else if (freeBytes() < 4 * 1024 ** 3) {
      result = { status: 'low_memory' }
    } else {
      result = measure(run('load-stats', matches[0]), matches[0])
    }
    report({ map, ...result })
    if (result.status !== 'ok') failed = true
  }
  return failed ? 1 : 0
}

module.exports = { campaign, checkCampaign }

if (require.main === module) {
  const { spawnSync } = require('node:child_process')
  const { freemem } = require('node:os')
  const { resolve } = require('node:path')
  const dll = resolve(__dirname, '../tools/DeepSea.Inspector/bin/Release/net10.0/DeepSea.Inspector.dll')
  const run = (...args) => spawnSync('dotnet', [dll, ...args, '--no-remastered-textures'], {
    encoding: 'utf8',
    windowsHide: true,
    timeout: 120000,
    killSignal: 'SIGKILL',
    env: { ...process.env, DOTNET_PROCESSOR_COUNT: '2', DOTNET_NOLOGO: '1' }
  })
  process.exitCode = checkCampaign(run, freemem, row => console.log(JSON.stringify(row)))
}
