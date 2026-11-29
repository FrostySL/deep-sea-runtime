// Limits apply to decoded Git blobs, including files whose REST patch is absent.
const MAX_BLOB_BYTES = 1024 * 1024
const MAX_TOTAL_BYTES = 16 * MAX_BLOB_BYTES
const extensions = new Set(
  ('bsm blk u utx ukx usx uax ibf bdc fsb dds bik exe dll lbf pkg gltf glb zip 7z rar tar gz ' +
   'nupkg tpz pck pak bin pdb so dylib mp3 wav ogg png jpg jpeg gif webp mp4 webm mov bundle').split(' ')
)
const privateNames = [
  ['ref', 'eng'].join('-'), ['.ai', 'work'].join('-'), ['.co', 'dex'].join(''),
  ['ai', 'workflow', 'framework'].join('-'), ['cook', 'sdk'].join('-'),
  ['ucc', 'exe'].join('.'), ['bio', 'decook', 'library'].join(''), ['bio', 'export', 'package'].join(''),
  ['deep', 'sea', 'private'].join('-'), ['bioshock', 'runtime'].join('-')
]
const privateDirectory = /^(?:\.git(?:modules)?|\.env(?:\..*)?|artifacts|checkouts|local|tmp|bin|obj|logs|\.godot|\.vs)$/i
const secret = /-----BEGIN (?:[A-Z0-9 ]+ )?PRIVATE KEY-----|github_pat_[a-z0-9_]{20,}|gh[pousr]_[a-z0-9]{20,}|AKIA[A-Z0-9]{16}/i

function privateText(text) {
  const value = text.normalize('NFKC').toLowerCase().replaceAll('\\', '/').replace(/\/+/g, '/')
  return privateNames.some(name => value.includes(name)) ||
    /[a-z]:\/(?:users|documents and settings)\//.test(value) ||
    /\/(?:users|homes?)\//.test(value) || secret.test(text)
}

function checkPath(path, issues) {
  const normalized = path.normalize('NFKC')
  const parts = normalized.split('/')
  const extension = /\.([^.\\/]+)$/.exec(normalized)?.[1].toLowerCase()
  if (extensions.has(extension) || privateText(normalized) ||
      parts.some(part => !part || part === '.' || /[. ]$/.test(part) || privateDirectory.test(part)) ||
      /[:\\\x00-\x1f\x7f]/.test(normalized)) {
    issues.add('Remove restricted file types, private paths and generated files from the change.')
  }
}

const binaryMagic = [
  Buffer.from([0xc1, 0x83, 0x2a, 0x9e]), Buffer.from([0x7f, 0x45, 0x4c, 0x46]),
  Buffer.from('MZ'), Buffer.from('DDS '), Buffer.from('FSB3'), Buffer.from('glTF'),
  Buffer.from([0x50, 0x4b, 3, 4]), Buffer.from([0x89, 0x50, 0x4e, 0x47])
]

function checkText(bytes, issues) {
  if (bytes.length > MAX_BLOB_BYTES) {
    issues.add('Keep each source file within the inspection limit of 1 MiB.')
    return
  }
  if (binaryMagic.some(magic => bytes.subarray(0, magic.length).equals(magic))) {
    issues.add('Remove binary content from the proposed source tree.')
    return
  }
  let text
  try {
    text = new TextDecoder('utf-8', { fatal: true }).decode(bytes)
  } catch {
    issues.add('Use UTF-8 source text.')
    return
  }
  if (/[\x00-\x08\x0b\x0c\x0e-\x1f\x7f]/.test(text) || /^version https:\/\/git-lfs\.github\.com\/spec\//m.test(text)) {
    issues.add('Remove binary content and Git LFS pointers.')
  }
  if (text.includes('\r')) issues.add('Use LF line endings in committed text files.')
  if (privateText(text)) issues.add('Remove private workspace references, credentials or hardcoded user paths.')
  if (/[a-z0-9+/]{160,}/i.test(text) ||
      /(?:^[ \t]*[a-z0-9+/]{60,}={0,2}[ \t]*\n){3}/im.test(text) ||
      /(?:0x[0-9a-f]{2},\s*){48}/i.test(text) ||
      /data:[\w.+/-]+;base64,[a-z0-9+/=]{32,}/i.test(text)) {
    issues.add('Replace embedded asset payloads with independently generated test input.')
  }
}

module.exports = { MAX_BLOB_BYTES, MAX_TOTAL_BYTES, checkPath, checkText }
