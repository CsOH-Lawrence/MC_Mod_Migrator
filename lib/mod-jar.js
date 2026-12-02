'use strict';
const { inflateRawSync } = require('node:zlib');
const { createHash } = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');

const runtimes = new Set(['minecraft', 'java', 'fabricloader', 'fabric-loader', 'forge', 'neoforge', 'quilt_loader', 'quilt-loader']);
const formats = { neoforge: 'META-INF/neoforge.mods.toml', forge: 'META-INF/mods.toml', quilt: 'quilt.mod.json', fabric: 'fabric.mod.json' };
const MiB = 1024 * 1024;

function openZip(buffer) {
  let pos = buffer.length - 22;
  while (pos >= Math.max(0, buffer.length - 65557)) {
    if (buffer.readUInt32LE(pos) === 0x06054b50 && pos + 22 + buffer.readUInt16LE(pos + 20) === buffer.length) break;
    pos--;
  }
  if (pos < Math.max(0, buffer.length - 65557)) throw Error('无效的 JAR 目录');
  const count = buffer.readUInt16LE(pos + 10);
  const entries = new Map();
  let at = buffer.readUInt32LE(pos + 16);
  for (let i = 0; i < count; i++) {
    if (at + 46 > pos || buffer.readUInt32LE(at) !== 0x02014b50) throw Error('JAR 目录不完整');
    const nameSize = buffer.readUInt16LE(at + 28);
    const name = buffer.toString('utf8', at + 46, at + 46 + nameSize);
    entries.set(name, { method: buffer.readUInt16LE(at + 10), length: buffer.readUInt32LE(at + 24), packed: buffer.readUInt32LE(at + 20), header: buffer.readUInt32LE(at + 42) });
    at += 46 + nameSize + buffer.readUInt16LE(at + 30) + buffer.readUInt16LE(at + 32);
  }
  function read(name, limit = 4 * MiB) {
    const entry = entries.get(name);
    if (!entry) return null;
    const { header, length, packed, method } = entry;
    if (length > limit || buffer.readUInt32LE(header) !== 0x04034b50) throw Error('JAR 条目无效或过大');
    const start = header + 30 + buffer.readUInt16LE(header + 26) + buffer.readUInt16LE(header + 28);
    if (start + packed > buffer.length) throw Error('JAR 条目不完整');
    const compressed = buffer.subarray(start, start + packed);
    const result = method === 0 ? compressed : method === 8 ? inflateRawSync(compressed, { maxOutputLength: Math.max(1, length) }) : null;
    if (!result || result.length !== length) throw Error('不支持的 JAR 压缩格式或长度错误');
    return result;
  }
  return { has: name => entries.has(name), read, text: name => read(name)?.toString('utf8').replace(/^\uFEFF/, '') || '' };
}

// Keep quoted # characters and consume multiline TOML strings as a single
// value. In particular descriptions can contain lines resembling mod headers.
function tomlSections(text) {
  const sections = [];
  let section = { name: '', values: Object.create(null) };
  let multiline = '', collectionDepth = 0;
  for (const raw of text.split(/\r?\n/)) {
    let line = '';
    for (let i = 0; i < raw.length;) {
      if (multiline) {
        if (raw.startsWith(multiline, i)) { i += 3; multiline = ''; }
        else if (multiline === '"""' && raw[i] === '\\') i += 2;
        else i++;
        continue;
      }
      const char = raw[i];
      if (char === '#') break;
      if (char === '"' || char === "'") {
        if (raw.startsWith(char.repeat(3), i)) {
          multiline = char.repeat(3); i += 3; line += '""'; continue;
        }
        const start = i++;
        while (i < raw.length) {
          if (char === '"' && raw[i] === '\\') { i += 2; continue; }
          if (raw[i++] === char) break;
        }
        line += raw.slice(start, i);
      } else { line += char; i++; }
    }
    line = line.trim();
    if (!line) continue;
    if (!collectionDepth && line.startsWith('[')) {
      const header = line.match(/^\[\[(.+?)\]\]$|^\[(.+?)\]$/);
      if (!header) throw Error('无效的 TOML 表头');
      section = { name: (header[1] || header[2]).replace(/\s*\.\s*/g, '.').replace(/["']/g, ''), array: !!header[1], values: Object.create(null) };
      sections.push(section); continue;
    }
    const assignment = !collectionDepth && line.match(/^([\w.-]+)\s*=\s*(.*)$/);
    const value = assignment ? assignment[2] : line;
    if (collectionDepth || /^[\[{]/.test(value)) {
      const structural = value.replace(/"(?:\\.|[^"\\])*"|'[^']*'/g, '');
      collectionDepth += (structural.match(/[[{]/g) || []).length - (structural.match(/[\]}]/g) || []).length;
      continue;
    }
    if (!assignment) continue;
    let decoded = value;
    if (value.startsWith('"')) decoded = JSON.parse(value);
    else if (value.startsWith("'") && value.endsWith("'")) decoded = value.slice(1, -1);
    section.values[assignment[1]] = decoded;
  }
  if (multiline || collectionDepth) throw Error('未闭合的 TOML 值');
  return sections;
}

function metadata(buffer, preferredLoader, depth, budget) {
  const zip = openZip(buffer);
  const order = [...new Set([preferredLoader, ...(preferredLoader === 'quilt' ? ['fabric'] : []), 'neoforge', 'forge', 'quilt', 'fabric'])];
  const loader = order.find(key => formats[key] && zip.has(formats[key]));
  let id = '', name = '', version = '';
  const provides = Object.create(null), requires = [];
  const paths = [];
  if (loader === 'forge' || loader === 'neoforge') {
    const sections = tomlSections(zip.text(formats[loader]));
    const manifest = zip.text('META-INF/MANIFEST.MF').replace(/\r?\n /g, '').split(/\r?\n\r?\n/)[0];
    const properties = Object.assign(Object.create(null), ...sections.filter(s => s.name === 'properties').map(s => s.values));
    properties.jarVersion = manifest.match(/^Implementation-Version:\s*([^\r\n]+)/mi)?.[1].trim() || properties.jarVersion;
    const resolve = value => (value || '').replace(/\$\{file\.([^}]+)\}/g, (token, key) => properties[key] || token);
    for (const { values: m } of sections.filter(s => s.array && s.name === 'mods')) {
      if (!m.modId) continue;
      provides[m.modId] = resolve(m.version);
      if (!id) { id = m.modId; name = m.displayName || id; version = provides[id]; }
    }
    for (const { name: owner, values: dep } of sections.filter(s => s.array && s.name.startsWith('dependencies.'))) {
      if (Object.hasOwn(provides, owner.slice(13)) && dep.modId && dep.mandatory !== 'false' && (!dep.type || dep.type === 'required')) {
        requires.push({ id: dep.modId, rule: resolve(dep.versionRange), syntax: 'maven' });
      }
    }
  } else if (loader === 'fabric' || loader === 'quilt') {
    const root = JSON.parse(zip.text(formats[loader]));
    const m = loader === 'fabric' ? root : root.quilt_loader;
    id = m.id; version = m.version || ''; name = m.name || m.metadata?.name || id;
    for (const p of m.provides || []) provides[typeof p === 'string' ? p : p.id] = p.version || version;
    if (loader === 'fabric') {
      for (const [key, rule] of Object.entries(m.depends || {})) requires.push({ id: key, rule, syntax: 'fabric' });
      for (const jar of m.jars || []) paths.push(jar.file);
    } else {
      for (const d of m.depends || []) {
        if (d.optional) continue;
        if (d.unless || (!d.id && typeof d !== 'string')) throw Error('暂不支持此 Quilt 条件依赖');
        requires.push({ id: d.id || d, rule: d.versions || '*', syntax: 'fabric' });
      }
      paths.push(...(m.jars || []));
    }
  } else if (zip.has('mcmod.info')) {
    const legacy = JSON.parse(zip.text('mcmod.info'));
    const m = (Array.isArray(legacy) ? legacy : legacy.modList)?.[0];
    if (m?.modid) { id = m.modid; name = m.name || id; version = m.version || ''; }
  }
  if (id) provides[id] = version;
  if ((!loader || loader === 'forge' || loader === 'neoforge') && zip.has('META-INF/jarjar/metadata.json')) {
    for (const jar of JSON.parse(zip.text('META-INF/jarjar/metadata.json')).jars || []) paths.push(jar.path);
  }
  const children = [];
  for (const inner of new Set(paths)) {
    if (depth >= 8 || ++budget.count > 1024) throw Error('内嵌 JAR 数量或层级超限');
    const childBuffer = zip.read(inner, Math.min(64 * MiB, budget.remaining));
    if (!childBuffer) throw Error('缺少元数据声明的内嵌 JAR');
    budget.remaining -= childBuffer.length;
    const child = metadata(childBuffer, preferredLoader || loader, depth + 1, budget);
    if (!child.id) continue;
    children.push(child);
    for (const [key, v] of Object.entries(child.provides)) if (!Object.hasOwn(provides, key)) provides[key] = v;
    requires.push(...child.requires);
  }
  if (!id && children.length && children.every(c => c.id === children[0].id)) return { ...children[0], provides, requires };
  return { id, name, version, loader: loader || (id ? 'forge' : 'unknown'), provides, requires };
}

function parseJarMetadata(file, buffer, preferredLoader) {
  const mod = metadata(buffer, preferredLoader, 0, { count: 0, remaining: 256 * MiB });
  return { ...mod, name: mod.name || file, unrecognized: !mod.id, deps: [...new Set(mod.requires.map(d => d.id).filter(id => !runtimes.has(id)))] };
}
async function scanFolder(folder, preferredLoader) {
  const mods = [];
  for (const entry of await fs.readdir(folder, { withFileTypes: true })) {
    if (!entry.isFile() || !/\.jar$/i.test(entry.name)) continue;
    try {
      const buffer = await fs.readFile(path.join(folder, entry.name));
      const mod = parseJarMetadata(entry.name, buffer, preferredLoader);
      mods.push({ ...mod, file: entry.name, hash: createHash('sha512').update(buffer).digest('hex'), size: buffer.length, locked: mod.unrecognized || runtimes.has(mod.id) || mod.id === 'fabric-api' });
    } catch (error) {
      mods.push({ id: '', name: entry.name, file: entry.name, version: '', loader: 'unknown', deps: [], unrecognized: true, locked: true, error: error.message });
    }
  }
  const counts = new Map();
  for (const mod of mods) counts.set(mod.id, (counts.get(mod.id) || 0) + 1);
  for (const mod of mods) mod.duplicate = !!mod.id && counts.get(mod.id) > 1;
  return mods.sort((a, b) => a.name.localeCompare(b.name, 'zh-CN'));
}
module.exports = { parseJarMetadata, scanFolder, runtimes };
