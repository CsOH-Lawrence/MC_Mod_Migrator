/* MC Mod Migrator — deliberately dependency-free local server. */
const http = require('http');
const fs = require('fs/promises');
const fssync = require('fs');
const path = require('path');
const { execFile } = require('child_process');
const { promisify } = require('util');
const { scanFolder } = require('./lib/mod-jar');
const { prepareDownload, commitDownloads } = require('./lib/prepare-download');

const execFileAsync = promisify(execFile);
const PORT = process.versions.electron ? 0 : 3728;
const jobs = new Map();
let nativeFolderPicker = null;
let logDirectory = path.join(__dirname, 'logs');

function json(res, status, data) {
  res.writeHead(status, { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store' });
  res.end(JSON.stringify(data));
}
async function body(req) {
  const parts = [];
  let length = 0;
  for await (const chunk of req) {
    length += chunk.length;
    if (length > 8 * 1024 * 1024) throw Error('提交的清单过大，请重新选择模组');
    parts.push(chunk);
  }
  return JSON.parse(Buffer.concat(parts).toString('utf8') || '{}');
}
function cleanString(value) { return String(value || '').replace(/[\r\n]/g, ' ').trim(); }
function normalize(value) { return cleanString(value).toLowerCase().replace(/[^a-z0-9]/g, ''); }
function isExactProject(project, mod) {
  const keys = [mod.id, mod.name].map(normalize).filter(Boolean);
  const values = [project.slug, project.title, project.name].map(normalize).filter(Boolean);
  return keys.some(key => values.includes(key));
}
async function listFilesRecursively(root, relative = '') {
  const entries = await fs.readdir(path.join(root, relative), { withFileTypes: true });
  const files = [];
  for (const entry of entries) {
    const child = path.join(relative, entry.name);
    if (entry.isDirectory()) files.push(...await listFilesRecursively(root, child));
    else if (entry.isFile()) files.push(child);
  }
  return files;
}
function configBelongsToMod(relativeFile, mod) {
  const id = normalize(mod.id);
  return id && relativeFile.split(path.sep).some(segment => normalize(path.parse(segment).name) === id);
}
async function hasSymlink(file) {
  for (let current = file; ; current = path.dirname(current)) {
    try { if ((await fs.lstat(current)).isSymbolicLink()) return true; } catch (error) { if (error.code !== 'ENOENT') throw error; }
    if (current === path.dirname(current)) return false;
  }
}
async function nextBackupPath(file) {
  for (let number = 0; number < 100; number++) {
    const suffix = number ? `.migrator-backup.${number}` : '.migrator-backup';
    const candidate = `${file}${suffix}`;
    if (!fssync.existsSync(candidate)) return candidate;
  }
  throw new Error(`无法为 ${path.basename(file)} 创建配置备份`);
}
async function migrateModConfigs(sourceModsFolder, targetModsFolder, migratedMods) {
  const sourceConfig = path.join(path.dirname(sourceModsFolder), 'config');
  const targetConfig = path.join(path.dirname(targetModsFolder), 'config');
  if (!fssync.existsSync(sourceConfig) || !migratedMods.length || await hasSymlink(sourceConfig) || await hasSymlink(targetConfig)) return { copied: [], backedUp: [], skipped: [] };
  const supported = new Set(['.json', '.toml', '.cfg', '.conf', '.properties', '.txt']);
  const files = (await listFilesRecursively(sourceConfig)).filter(file => supported.has(path.extname(file).toLowerCase()));
  const selected = files.filter(file => migratedMods.some(mod => configBelongsToMod(file, mod)));
  const outcome = { copied: [], backedUp: [], skipped: [] };
  for (const relativeFile of selected) {
    const source = path.join(sourceConfig, relativeFile);
    const target = path.join(targetConfig, relativeFile);
    if (await hasSymlink(target)) { outcome.skipped.push(relativeFile); continue; }
    const sourceBytes = await fs.readFile(source);
    if (fssync.existsSync(target)) {
      const targetBytes = await fs.readFile(target);
      if (sourceBytes.equals(targetBytes)) { outcome.skipped.push(relativeFile); continue; }
      const backup = await nextBackupPath(target);
      await fs.copyFile(target, backup, fssync.constants.COPYFILE_EXCL);
      outcome.backedUp.push(path.relative(targetConfig, backup));
    }
    await fs.mkdir(path.dirname(target), { recursive: true });
    await fs.writeFile(target, sourceBytes);
    outcome.copied.push(relativeFile);
  }
  return outcome;
}
async function chooseFolder() {
  if (nativeFolderPicker) return nativeFolderPicker();
  if (process.platform === 'win32') {
    // Shell.Application owns the picker through Explorer rather than the Node
    // child process, so it reliably surfaces above browsers and terminal hosts.
    const script = "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $shell=New-Object -ComObject Shell.Application; $folder=$shell.BrowseForFolder(0,'选择 Minecraft mods 文件夹',0x41,0); if($null -ne $folder){[Console]::Write($folder.Self.Path)}";
    const { stdout } = await execFileAsync('powershell.exe', ['-NoProfile', '-STA', '-Command', script], { windowsHide: false });
    return stdout.trim();
  }
  if (process.platform === 'darwin') {
    const script = 'POSIX path of (choose folder with prompt "选择 Minecraft mods 文件夹")';
    const { stdout } = await execFileAsync('osascript', ['-e', script]);
    return stdout.trim().replace(/\/$/, '');
  }
  throw new Error('当前系统暂不支持原生文件夹选择，请使用 Windows 或 macOS。');
}
async function modrinthCandidate(mod, gameVersion, loader) {
  const headers = { 'User-Agent': 'MC-Mod-Migrator (desktop)' };
  const request = url => fetch(url, { headers, signal: AbortSignal.timeout(30000) });
  const api = 'https://api.modrinth.com/v2/';
  const hashLookup = await request(api + 'version_file/' + mod.hash + '?algorithm=sha512');
  const hits = new Map();
  if (hashLookup.ok) {
    const { project_id } = await hashLookup.json();
    if (!project_id) throw Error('Modrinth 返回无效的项目 ID');
    hits.set(project_id, mod.name);
  } else {
    if (hashLookup.status !== 404) throw Error('Modrinth 文件查询失败 HTTP ' + hashLookup.status);
    const facets = JSON.stringify([['project_type:mod'], ['versions:' + gameVersion], ['categories:' + loader]]);
    for (const query of new Set([mod.id, mod.name])) {
      const response = await request(api + 'search?' + new URLSearchParams({ query, facets, limit: '20' }));
      if (!response.ok) throw Error('Modrinth 搜索失败 HTTP ' + response.status);
      for (const hit of (await response.json()).hits || []) if (isExactProject(hit, mod)) hits.set(hit.project_id, hit.title);
    }
  }
  for (const [id, title] of hits) {
    const params = new URLSearchParams({ loaders: JSON.stringify([loader]), game_versions: JSON.stringify([gameVersion]) });
    const response = await request(api + 'project/' + encodeURIComponent(id) + '/version?' + params);
    if (!response.ok) throw Error('Modrinth 版本查询失败 HTTP ' + response.status);
    const versions = (await response.json()).filter(v => v.loaders?.includes(loader) && v.game_versions?.includes(gameVersion))
      .sort((a,b) => Number(b.version_type === 'release') - Number(a.version_type === 'release') || b.date_published.localeCompare(a.date_published));
    for (const release of versions) {
      const jars = release.files.filter(f => /\.jar$/i.test(f.filename) && f.hashes?.sha512 && f.url);
      const file = jars.find(f => f.primary) || jars[0];
      if (file) return { source: 'Modrinth', project: title, version: release.version_number, url: file.url, filename: file.filename, algorithm: 'sha512', hash: file.hashes.sha512 };
    }
  }
  return null;
}
async function curseForgeCandidate(mod, gameVersion, loader, apiKey) {
  if (!apiKey) return null;
  const headers = { 'x-api-key': apiKey, 'User-Agent': 'MC-Mod-Migrator/0.1 (local utility)' };
  const searchUrl = `https://api.curseforge.com/v1/mods/search?${new URLSearchParams({ gameId: '432', searchFilter: mod.id || mod.name, pageSize: '10' })}`;
  const search = await fetch(searchUrl, { headers });
  if (!search.ok) throw new Error(`CurseForge 搜索失败（${search.status}，请检查 API Key）`);
  const key = normalize(mod.id || mod.name);
  const projects = (await search.json()).data || [];
  projects.sort((a, b) => Number(normalize(b.slug) === key || normalize(b.name) === key) - Number(normalize(a.slug) === key || normalize(a.name) === key));
  // CurseForge's API loader types: Forge=1, Fabric=4, Quilt=5, NeoForge=6.
  const loaderType = { forge: '1', fabric: '4', quilt: '5', neoforge: '6' }[loader];
  for (const project of projects.filter(project => isExactProject(project, mod)).slice(0, 6)) {
    const params = new URLSearchParams({ gameVersion, pageSize: '20' });
    if (loaderType) params.set('modLoaderType', loaderType);
    const files = await fetch(`https://api.curseforge.com/v1/mods/${project.id}/files?${params}`, { headers });
    if (!files.ok) continue;
    const releases = (await files.json()).data || [];
    const compatible = releases.filter(f => f.downloadUrl && f.gameVersions?.includes(gameVersion) && f.hashes?.some(h => h.algo === 1));
    const file = compatible.find(f => f.releaseType === 1) || compatible[0];
    if (file) return { source: 'CurseForge', project: project.name, version: file.displayName || String(file.id), url: file.downloadUrl, filename: file.fileName, hash: file.hashes.find(h => h.algo === 1).value, algorithm: 'sha1' };
  }
  return null;
}
function reportLinks(mod, gameVersion, loader) {
  const term = encodeURIComponent(`${mod.id || mod.name} ${gameVersion} ${loader}`);
  return { modrinth: `https://modrinth.com/mods?q=${term}`, curseforge: `https://www.curseforge.com/minecraft/search?search=${term}`, mcmod: `https://search.mcmod.cn/s?key=${term}` };
}
function createJob() { const id = Math.random().toString(36).slice(2); jobs.set(id, { id, status: 'running', current: '', completed: 0, total: 0, logs: [], results: [] }); return jobs.get(id); }
function log(job, type, message, mod) { job.logs.push({ type, message, mod: mod?.name || '', at: new Date().toISOString() }); }
async function saveJobLog(job) {
  await fs.mkdir(logDirectory, { recursive: true });
  const stamp = new Date().toISOString().replace(/[:.]/g, '-');
  const file = path.join(logDirectory, `migration-${stamp}.log`);
  const lines = ['MC Mod Migrator 迁移日志', `任务：${job.id}`, `状态：${job.status}`, '', ...job.logs.map(entry => `${entry.at}  ${entry.message}`)];
  await fs.writeFile(file, `${lines.join('\n')}\n`, 'utf8');
  job.logFile = file;
}
async function runMigration(job, settings) {
  const { sourceFolder, targetFolder, gameVersion, loader, excludedIds = [], selectedFiles, curseForgeApiKey = '', migrateConfigs = true } = settings;
  if (!['fabric','quilt','forge','neoforge'].includes(loader)) throw Error('请选择有效的加载器');
  if (await fs.realpath(sourceFolder) === await fs.realpath(targetFolder)) throw Error('来源和目标不能是同一个文件夹');
  const mods = await scanFolder(sourceFolder);
  const selected = Array.isArray(selectedFiles) ? new Set(selectedFiles) :
    Array.isArray(settings.mods) ? new Set(settings.mods.filter(m => !excludedIds.includes(m.id)).map(m => m.file)) : null;
  const candidates = mods.filter(m => !m.locked && (selected ? selected.has(m.file) : !excludedIds.includes(m.id)));
  const counts = new Map();
  for (const mod of candidates) counts.set(mod.id, (counts.get(mod.id) || 0) + 1);
  job.total = candidates.length * 2 + (migrateConfigs ? 1 : 0);
  const existing = await scanFolder(targetFolder, loader);
  const staging = await fs.mkdtemp(path.join(targetFolder, '.migrator-'));
  const context = { existing, staging, targetFolder, loader, gameVersion };
  const prepared = [], migratedMods = [];
  try {
    for (const mod of candidates) {
      job.current = '匹配 ' + mod.name;
      log(job, 'info', job.current, mod);
      try {
        if (counts.get(mod.id) > 1) throw Error('重复 ID，请仅勾选一个来源版本');
        const candidate = await modrinthCandidate(mod, gameVersion, loader) || await curseForgeCandidate(mod, gameVersion, loader, curseForgeApiKey);
        if (!candidate) throw Error('未找到已确认的 ' + gameVersion + ' / ' + loader + ' 版本');
        log(job, 'found', mod.name + ' → ' + candidate.project + ' ' + candidate.version, mod);
        job.current = '下载并校验 ' + mod.name;
        prepared.push(await prepareDownload(mod, candidate, context));
      } catch (error) {
        log(job, 'error', mod.name + ' · ' + error.message, mod);
        job.results.push({ mod, status: 'skipped', reason: error.message, links: reportLinks(mod, gameVersion, loader) });
        job.completed++;
      } finally { job.completed++; }
    }
    job.current = '检查目标依赖并写入文件';
    const blocked = await commitDownloads(prepared, context);
    for (const p of prepared) {
      const { mod, candidate } = p;
      if (blocked.has(p)) {
        log(job, 'missing', mod.name + ' · ' + blocked.get(p), mod);
        job.results.push({ mod, status: 'skipped', reason: blocked.get(p), links: reportLinks(mod, gameVersion, loader) });
      } else {
        log(job, 'success', (p.reused ? '已存在且校验一致 ' : '已迁移 ') + mod.name, mod);
        job.results.push({ mod, status: 'migrated', reused: !!p.reused, file: candidate.filename, source: candidate.source, version: candidate.version });
        migratedMods.push(mod);
      }
      job.completed++;
    }
  } finally {
    await fs.rm(staging, { recursive: true, force: true });
  }
  for (const mod of mods.filter(m => m.locked)) job.results.push({ mod, status: 'locked', reason: mod.unrecognized ? '内部元数据无法识别' : '按设置锁定' });
  for (const mod of mods.filter(m => !m.locked && !candidates.includes(m))) job.results.push({ mod, status: 'excluded', reason: '已由你排除' });
  if (migrateConfigs) {
    job.current = '迁移模组配置与快捷键';
    try {
      job.configs = await migrateModConfigs(sourceFolder, targetFolder, migratedMods);
      const { copied, backedUp, skipped } = job.configs;
      if (copied.length) log(job, 'success', `已迁移 ${copied.length} 个模组配置/快捷键文件`);
      if (backedUp.length) log(job, 'info', `已备份 ${backedUp.length} 个目标配置文件（*.migrator-backup）`);
      if (!copied.length && !skipped.length) log(job, 'info', '没有发现可安全匹配的模组配置文件');
    } catch (error) {
      job.configs = { copied: [], backedUp: [], skipped: [], error: error.message };
      log(job, 'error', `配置迁移失败：${error.message}`);
    }
    job.completed++;
  }
  job.current = ''; job.status = 'complete';
  try { await saveJobLog(job); } catch (error) { console.error('无法保存迁移日志：', error.message); }
}

const mime = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8' };
const server = http.createServer(async (req, res) => {
  try {
    const port = server.address().port;
    if (!['127.0.0.1:' + port, 'localhost:' + port].includes(req.headers.host)) return json(res, 403, { error: '仅允许本机界面访问' });
    if (req.headers.origin && req.headers.origin !== 'http://' + req.headers.host) return json(res, 403, { error: '仅允许本机界面访问' });
    if (req.method === 'POST' && !/^application\/json(?:;|$)/i.test(req.headers['content-type'] || '')) return json(res, 415, { error: '请求须为 JSON' });
    const port = server.address().port;
    if (![`127.0.0.1:${port}`, `localhost:${port}`].includes(req.headers.host)
        || (req.headers.origin && req.headers.origin !== `http://${req.headers.host}`)) {
      return json(res, 403, { error: '请求来源与本地迁移器不符' });
    }
    const url = new URL(req.url, `http://${req.headers.host}`);
    if (req.method === 'GET' && url.pathname === '/api/versions') return json(res, 200, await require('./lib/releases')());
    if (req.method === 'GET' && url.pathname === '/') return fs.readFile(path.join(__dirname, 'web', 'index.html')).then(data => { res.writeHead(200, { 'Content-Type': mime['.html'], 'Cache-Control': 'no-store' }); res.end(data); });
    if (req.method === 'GET' && url.pathname === '/background') return fs.readFile(path.join(__dirname, 'Background.jpg')).then(data => { res.writeHead(200, { 'Content-Type': 'image/jpeg', 'Cache-Control': 'no-store' }); res.end(data); });
    if (req.method === 'GET' && url.pathname.startsWith('/assets/')) { const file = path.join(__dirname, 'web', path.basename(url.pathname)); return fs.readFile(file).then(data => { res.writeHead(200, { 'Content-Type': mime[path.extname(file)] || 'text/plain', 'Cache-Control': 'no-store' }); res.end(data); }); }
    if (req.method === 'POST' && url.pathname === '/api/choose-folder') return json(res, 200, { folder: await chooseFolder() });
    if (req.method === 'POST' && url.pathname === '/api/scan') { const { folder } = await body(req); if (!folder || !fssync.existsSync(folder)) return json(res, 400, { error: '文件夹不存在' }); return json(res, 200, { mods: await scanFolder(folder) }); }
    if (req.method === 'POST' && url.pathname === '/api/migrate') { const data = await body(req); if (!data.targetFolder || !fssync.existsSync(data.targetFolder)) return json(res, 400, { error: '目标文件夹不存在' }); if (!cleanString(data.gameVersion) || !cleanString(data.loader)) return json(res, 400, { error: '请选择目标版本与加载器' }); const job = createJob(); runMigration(job, data).catch(async error => { job.status = 'error'; job.error = error.message; log(job, 'error', `迁移失败：${error.message}`); try { await saveJobLog(job); } catch (saveError) { console.error('无法保存迁移日志：', saveError.message); } }); return json(res, 202, { id: job.id }); }
    if (req.method === 'GET' && url.pathname.startsWith('/api/job/')) { const job = jobs.get(url.pathname.split('/').pop()); return job ? json(res, 200, job) : json(res, 404, { error: '任务不存在' }); }
    json(res, 404, { error: '未找到' });
  } catch (error) { json(res, 500, { error: error.message || '服务器错误' }); }
});
let ready;
function startServer() {
  if (!ready) ready = new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen(PORT, '127.0.0.1', () => {
      const address = 'http://127.0.0.1:' + server.address().port + '/';
      console.log('MC Mod Migrator: ' + address);
      resolve(address);
    });
  });
  return ready;
}
if (require.main === module) startServer().catch(error => { console.error(error.message); process.exitCode = 1; });

module.exports = {
  get ready() { return startServer(); },
  runMigration,
  setNativeFolderPicker(picker) { nativeFolderPicker = picker; },
  setLogDirectory(directory) { if (directory) logDirectory = directory; }
};
