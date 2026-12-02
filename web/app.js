'use strict';
const $ = selector => document.querySelector(selector);
const loaderNames = { fabric: 'Fabric', forge: 'Forge', neoforge: 'NeoForge', quilt: 'Quilt' };
let mods = [], scannedPath = '', scanEpoch = 0, pendingPicker = false, running = false;

async function api(url, body, signal) {
  const options = body === undefined ? { signal } : {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body), signal
  };
  const response = await fetch(url, options);
  const data = await response.json();
  if (!response.ok) throw Error(data.error || '请求失败（' + response.status + '）');
  return data;
}
function element(tag, className, text) {
  const node = document.createElement(tag);
  if (className) node.className = className;
  if (text != null) node.textContent = text;
  return node;
}
function feedback(message) {
  $('#setupFeedback').textContent = message;
  $('#setupFeedback').hidden = !message;
}

// Keep focus on the combobox. The list uses aria-activedescendant for keyboard
// navigation, while an editable version can be committed without any list match.
function combobox(root, choices, editable) {
  const control = root.querySelector('[role=combobox]');
  const list = root.querySelector('[role=listbox]');
  let active = -1, filtered = [], opened = false, filterText = '';
  function close() {
    opened = false;
    root.classList.remove('open');
    control.setAttribute('aria-expanded', 'false');
    control.removeAttribute('aria-activedescendant');
    list.inert = true;
  }
  function highlight(index, scroll = true) {
    if (active >= 0) list.children[active]?.classList.remove('active');
    active = index;
    const option = index >= 0 ? list.children[index] : null;
    if (!option) { control.removeAttribute('aria-activedescendant'); return; }
    option.classList.add('active');
    control.setAttribute('aria-activedescendant', option.id);
    if (scroll) {
      if (option.offsetTop < list.scrollTop) list.scrollTop = option.offsetTop;
      else if (option.offsetTop + option.offsetHeight > list.scrollTop + list.clientHeight)
        list.scrollTop = option.offsetTop + option.offsetHeight - list.clientHeight;
    }
  }
  function draw() {
    filtered = choices.filter(choice => choice.label.toLowerCase().includes(filterText.toLowerCase()));
    active = -1; list.replaceChildren();
    const rows = document.createDocumentFragment();
    filtered.forEach((choice, index) => {
      const option = element('div', '', choice.label);
      option.id = list.id + '-' + index;
      option.dataset.index = index;
      option.setAttribute('role', 'option');
      option.setAttribute('aria-selected', String(control.value === choice.value));
      rows.append(option);
    });
    if (!filtered.length) rows.append(element('div', 'no-match', choices.length ? '没有匹配的正式版，可直接使用输入的版本号。' : '版本清单暂未载入，可直接输入版本号。'));
    list.append(rows); list.scrollTop = 0;
    highlight(filtered.findIndex(choice => choice.value === control.value));
  }
  function open(filter = '') {
    if (control.disabled) return;
    filterText = filter;
    opened = true; root.classList.add('open');
    control.setAttribute('aria-expanded', 'true'); list.inert = false;
    draw();
  }
  function choose(index) {
    const choice = filtered[index];
    if (!choice) return;
    control.value = choice.value;
    if (!editable) control.querySelector('span').textContent = choice.label;
    close(); updateAction(); control.focus();
  }
  const toggle = root.querySelector('.toggle') || control;
  toggle.addEventListener('click', () => {
    control.focus(); if (opened) close(); else open();
  });
  if (editable) control.addEventListener('input', () => { open(control.value.trim()); updateAction(); });
  list.addEventListener('pointerdown', e => e.preventDefault());
  list.addEventListener('click', e => {
    const option = e.target.closest('[role=option]');
    if (option) choose(Number(option.dataset.index));
  });
  control.addEventListener('keydown', e => {
    if (e.isComposing) return;
    if (e.key === 'Escape' && opened) { e.preventDefault(); close(); return; }
    if (e.key === 'Tab') { close(); return; }
    if (e.key === 'Enter' && opened) {
      e.preventDefault(); if (active >= 0) choose(active); else close(); return;
    }
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
    e.preventDefault(); if (!opened) open();
    if (!filtered.length) return;
    const next = active < 0 ? (e.key === 'ArrowDown' ? 0 : filtered.length - 1) : active + (e.key === 'ArrowDown' ? 1 : -1);
    highlight(Math.min(filtered.length - 1, Math.max(0, next)));
  });
  root.addEventListener('focusout', e => { if (!root.contains(e.relatedTarget)) close(); });
  document.addEventListener('pointerdown', e => { if (!root.contains(e.target)) close(); });
  return { setChoices(newChoices) { choices = newChoices; if (opened) draw(); }, close };
}
const versionCombo = combobox($('#versionCombo'), [], true);
const loaderCombo = combobox($('#loaderCombo'), Object.entries(loaderNames).map(([value, label]) => ({ value, label })), false);
async function syncVersions() {
  try {
    const { versions } = await api('/api/versions');
    const values = [...new Set(versions.filter(value => typeof value === 'string' && value.length))];
    versionCombo.setChoices(values.map(value => ({ value, label: value })));
  } catch { $('#version').title = '暂时无法取得正式版列表，可直接输入目标版本。'; }
}
syncVersions();

function selectedFiles() {
  return [...document.querySelectorAll('#list input:checked')].map(input => input.dataset.file);
}
function updateAction() {
  const selected = selectedFiles();
  $('#migrate').disabled = running || pendingPicker || !scannedPath || scannedPath !== $('#sourcePath').value.trim()
    || !$('#targetPath').value.trim() || !$('#version').value.trim() || !$('#loader').value || !selected.length;
  if (mods.length) $('#selection').textContent = '已选 ' + selected.length + ' / ' + mods.length + ' 个文件';
}
function clearList(message) {
  mods = []; scannedPath = '';
  $('#list').replaceChildren(element('div', 'empty', message));
  $('#count').textContent = '0'; $('#selection').textContent = '选择来源文件夹后会自动读取模组。';
  updateAction();
}
function render() {
  $('#count').textContent = String(mods.length);
  const fragment = document.createDocumentFragment();
  const counts = new Map();
  for (const mod of mods) counts.set(mod.id, (counts.get(mod.id) || 0) + 1);
  for (const mod of mods) {
    const row = $('#modRow').content.firstElementChild.cloneNode(true);
    const input = row.querySelector('input');
    const duplicate = mod.duplicate || counts.get(mod.id) > 1;
    input.dataset.file = mod.file; input.dataset.id = mod.id;
    input.disabled = mod.locked || mod.unrecognized;
    input.checked = !input.disabled && !duplicate;
    input.setAttribute('aria-label', '迁移 ' + mod.name + ' ' + (mod.version || ''));
    row.querySelector('strong').textContent = mod.name;
    row.querySelector('small').textContent = [mod.id, mod.version, mod.file].filter(Boolean).join('  ·  ');
    row.title = mod.file;
    row.querySelector('.tag').textContent = loaderNames[mod.loader] || mod.loader || '未知';
    row.querySelector('.row-status').textContent = mod.unrecognized ? '未识别' : mod.locked ? '已锁定' : duplicate ? '重复 ID · 选一项' : '';
    if (duplicate) input.addEventListener('change', () => {
      if (input.checked) for (const other of $('#list').querySelectorAll('input:checked')) {
        if (other !== input && other.dataset.id === input.dataset.id) other.checked = false;
      }
    });
    fragment.append(row);
  }
  if (!mods.length) fragment.append(element('div', 'empty', '这个文件夹中没有 .jar 模组。'));
  $('#list').replaceChildren(fragment); updateAction();
}
async function scan() {
  const folder = $('#sourcePath').value.trim();
  const epoch = ++scanEpoch;
  clearList(folder ? '正在读取 JAR 元数据…' : '等待选择来源文件夹');
  if (!folder) return;
  try {
    const data = await api('/api/scan', { folder });
    if (epoch !== scanEpoch) return;
    mods = data.mods; scannedPath = folder; render();
  } catch (error) {
    if (epoch === scanEpoch) clearList('读取失败：' + error.message);
  }
}
async function pick(kind, button) {
  if (running || pendingPicker) return;
  pendingPicker = true; feedback('');
  const buttons = [...document.querySelectorAll('[data-choose]')];
  buttons.forEach(b => { b.disabled = true; }); button.textContent = '选择中…'; updateAction();
  try {
    const { folder } = await api('/api/choose-folder', {});
    if (folder) {
      $('#' + kind + 'Path').value = folder;
      if (kind === 'source') await scan();
    }
  } catch (error) { feedback('无法打开文件夹选择器。' + error.message + '，也可以粘贴完整路径。'); }
  finally {
    pendingPicker = false; buttons.forEach(b => { b.disabled = false; }); button.textContent = '浏览…'; updateAction();
  }
}
for (const button of document.querySelectorAll('[data-choose]')) button.onclick = () => pick(button.dataset.choose, button);
$('#sourcePath').addEventListener('input', () => { scanEpoch++; clearList('编辑完成后按回车读取。'); });
$('#sourcePath').addEventListener('change', scan);
$('#targetPath').addEventListener('input', updateAction);
document.querySelectorAll('.folder-path').forEach(input => input.onkeydown = e => { if (e.key === 'Enter') input.blur(); });
$('#list').addEventListener('change', updateAction);

function setRunning(value) {
  running = value;
  versionCombo.close(); loaderCombo.close();
  for (const control of document.querySelectorAll('.setup input,.setup button,.advanced input')) control.disabled = value;
  $('#list').inert = value;
  updateAction();
}
let printed = 0;
function showProgress(completed, total) {
  const pct = total ? Math.max(0, Math.min(100, Math.round(completed / total * 100))) : 0;
  $('#bar').style.width = pct + '%'; $('#percent').textContent = pct + '%';
  $('#progress').setAttribute('aria-valuenow', String(pct));
}
function appendLogs(logs) {
  const log = $('#log'), follow = log.scrollHeight - log.clientHeight - log.scrollTop < 24;
  const fragment = document.createDocumentFragment();
  for (const entry of logs.slice(printed)) {
    const row = element('div', ['error', 'missing', 'success'].includes(entry.type) ? entry.type : '');
    if (entry.at) row.append(element('time', '', new Date(entry.at).toLocaleTimeString()));
    row.append(document.createTextNode(entry.message)); fragment.append(row);
  }
  log.append(fragment); printed = logs.length;
  if (follow) log.scrollTop = log.scrollHeight;
}
function showResults(job) {
  const results = job.results || [];
  const migrated = results.filter(row => row.status === 'migrated' && !row.reused).length;
  const reused = results.filter(row => row.reused || row.status === 'existing' || row.status === 'reused').length;
  const missing = results.filter(row => row.status === 'skipped' || row.status === 'error');
  $('#current').textContent = '迁移完成 · 已迁移 ' + migrated + ' 个' + (reused ? ' · 已存在 ' + reused + ' 个' : '') + ' · 跳过或失败 ' + missing.length + ' 个';
  const target = $('#results'); target.replaceChildren();
  if (job.configs) target.append(element('div', 'result', job.configs.error ? '配置迁移失败：' + job.configs.error :
    '配置与快捷键 · 已迁移 ' + job.configs.copied.length + ' 个，已备份 ' + job.configs.backedUp.length + ' 个'));
  for (const item of missing) {
    const line = element('div', 'result', item.mod.name + ' — ' + (item.reason || '未迁移'));
    for (const [key, label] of Object.entries({ modrinth: 'Modrinth', curseforge: 'CurseForge', mcmod: 'MCMOD' })) {
      try {
        const url = new URL(item.links?.[key]);
        if (!['modrinth.com', 'www.curseforge.com', 'search.mcmod.cn'].includes(url.hostname) || url.protocol !== 'https:') continue;
        const link = element('a', '', label); link.href = url.href; link.target = '_blank'; link.rel = 'noopener noreferrer'; line.append(link);
      } catch { /* No search link for this result. */ }
    }
    target.append(line);
  }
}
async function poll(id) {
  try {
    const job = await api('/api/job/' + encodeURIComponent(id));
    appendLogs(job.logs); showProgress(job.completed, job.total);
    if (job.status !== 'error' && job.status !== 'complete') {
      $('#current').textContent = job.current || '正在匹配目标版本…';
      setTimeout(() => poll(id), 700); return;
    }
    if (job.logFile) { $('#logFile').textContent = '日志已保存到 ' + job.logFile; $('#logFile').hidden = false; }
    if (job.status === 'error') $('#current').textContent = '迁移失败：' + job.error;
    else showResults(job);
    setRunning(false);
  } catch (error) {
    $('#current').textContent = '进度读取中断：' + error.message + '。';
    const retry = element('button', '', '重新查看进度');
    retry.onclick = () => { retry.remove(); poll(id); };
    $('#current').append(retry);
  }
}
$('#migrate').onclick = async () => {
  if ($('#migrate').disabled) return;
  const files = selectedFiles();
  const payload = { sourceFolder: scannedPath, targetFolder: $('#targetPath').value.trim(), gameVersion: $('#version').value.trim(),
    loader: $('#loader').value, selectedFiles: files,
    curseForgeApiKey: $('#curseKey').value, migrateConfigs: $('#configs').checked };
  setRunning(true); feedback('');
  $('#current').textContent = '正在创建迁移任务…'; $('#logFile').hidden = true;
  $('#log').replaceChildren(); $('#results').replaceChildren(); printed = 0; showProgress(0, 0);
  for (const id of ['#log', '#progress', '#percent']) $(id).hidden = false;
  $('#activity').scrollIntoView({ behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth', block: 'start' });
  try { const job = await api('/api/migrate', payload); await poll(job.id); }
  catch (error) { $('#current').textContent = '无法开始迁移：' + error.message; setRunning(false); }
};
