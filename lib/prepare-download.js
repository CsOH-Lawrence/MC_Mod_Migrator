'use strict';
const fs = require('node:fs/promises');
const path = require('node:path');
const { createHash, randomUUID } = require('node:crypto');
const { pipeline } = require('node:stream/promises');
const { Transform } = require('node:stream');
const { parseJarMetadata, runtimes } = require('./mod-jar');
const { satisfies } = require('./versions');

function usable(mod, game, loader) {
  return !mod.unrecognized && (mod.loader === loader || (loader === 'quilt' && mod.loader === 'fabric')) &&
    mod.requires.filter(d => d.id === 'minecraft').every(d => satisfies(game, d));
}
async function prepareDownload(mod, candidate, context) {
  const { targetFolder, staging, existing, gameVersion, loader } = context;
  const { filename, hash, algorithm, url } = candidate;
  if (!/^[^\\/:*?"<>|\x00-\x1f]+\.jar$/i.test(filename) || filename.startsWith('.')) throw Error('下载文件名无效');
  if (!(algorithm === 'sha512' ? /^[a-f\d]{128}$/i : algorithm === 'sha1' ? /^[a-f\d]{40}$/i : /^(?!)$/).test(hash || '')) throw Error('缺少可验证的文件校验和');
  if (new URL(url).protocol !== 'https:') throw Error('下载地址必须使用 HTTPS');
  const same = existing.filter(m => m.id === mod.id || Object.hasOwn(m.provides || {}, mod.id) || m.file.toLowerCase() === filename.toLowerCase());
  if (same.length) {
    if (same.length === 1 && same[0].id === mod.id && usable(same[0], gameVersion, loader)) {
      const file = same[0];
      const digest = algorithm === 'sha512' ? file.hash : createHash(algorithm).update(await fs.readFile(path.join(targetFolder,file.file))).digest('hex');
      if (digest === hash.toLowerCase()) return { mod, parsed: file, candidate, reused: true };
    }
    throw Error('目标已有同 ID 或同名文件，请选择需要保留的版本');
  }
  const stageFile = path.join(staging, randomUUID() + '.jar');
  const response = await fetch(url, { signal: AbortSignal.timeout(180000) });
  if (!response.ok || !response.body) throw Error('下载失败 HTTP ' + response.status);
  const hashStream = createHash(algorithm);
  let length = 0;
  const verify = new Transform({ transform(chunk, encoding, callback) {
    length += chunk.length;
    if (length > 512 * 1024 * 1024) return callback(Error('下载文件过大'));
    hashStream.update(chunk); callback(null, chunk);
  }});
  const file = await fs.open(stageFile, 'wx');
  await pipeline(response.body, verify, file.createWriteStream());
  if (hashStream.digest('hex') !== hash.toLowerCase()) throw Error('下载文件校验失败');
  const parsed = parseJarMetadata(filename, await fs.readFile(stageFile), loader);
  if (parsed.id !== mod.id) throw Error('下载文件内部 ID 与来源不符');
  if (!usable(parsed, gameVersion, loader)) throw Error('下载文件的目标版本或加载器不匹配');
  return { mod, parsed, candidate, stageFile };
}

async function commitDownloads(prepared, context) {
  const { existing, gameVersion, loader, targetFolder } = context;
  const retained = existing.filter(m => usable(m, gameVersion, loader) && !prepared.some(p => p.reused && p.parsed.file === m.file));
  const blocked = new Map();
  const seen = new Map();
  for (const p of prepared) {
    const key = p.candidate.filename.toLowerCase();
    if (seen.has(key)) { blocked.set(seen.get(key), '多个模组指向同一文件'); blocked.set(p, '多个模组指向同一文件'); }
    seen.set(key, p);
  }
  let changed;
  do {
    changed = false;
    const available = new Map();
    for (const mod of [...retained, ...prepared.filter(p => !blocked.has(p)).map(p => p.parsed)]) {
      for (const [id, version] of Object.entries(mod.provides || {})) {
        if (!available.has(id)) available.set(id, []);
        available.get(id).push(version);
      }
    }
    for (const p of prepared.filter(p => !blocked.has(p))) {
      const missing = p.parsed.requires.find(d => !runtimes.has(d.id) && !available.get(d.id)?.some(v => satisfies(v,d)));
      if (missing) { blocked.set(p, '目标依赖缺失或版本不符 ' + missing.id + ' ' + JSON.stringify(missing.rule)); changed = true; }
    }
  } while (changed);
  const committed = [];
  try {
    for (const p of prepared.filter(p => !p.reused && !blocked.has(p))) {
      const destination = path.join(targetFolder, p.candidate.filename);
      // Atomic and exclusive, including when another app creates a file after
      // the target scan. Both paths are on the same volume.
      try { await fs.link(p.stageFile, destination); }
      catch (error) {
        // exFAT/external drives and restricted hosts may not allow hard links.
        if (!['EPERM', 'ENOTSUP', 'EOPNOTSUPP', 'ENOSYS', 'EXDEV'].includes(error.code)) throw error;
        await fs.copyFile(p.stageFile, destination, fs.constants.COPYFILE_EXCL);
      }
      committed.push(destination);
    }
  } catch (error) {
    for (const output of committed) await fs.unlink(output);
    throw error;
  }
  return blocked;
}
module.exports = { prepareDownload, commitDownloads };
