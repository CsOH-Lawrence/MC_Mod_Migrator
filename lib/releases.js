'use strict';
const bundled = require('./releases.json');
const url = 'https://piston-meta.mojang.com/mc/game/version_manifest_v2.json';
let cached = { versions: bundled, source: 'bundled' };
let refreshAfter = 0;
let loading;

async function refresh() {
  try {
    const response = await fetch(url, { signal: AbortSignal.timeout(6000) });
    if (!response.ok) throw new Error('Manifest HTTP ' + response.status);
    const manifest = await response.json();
    const versions = [...new Set(manifest.versions.filter(v => v.type === 'release' && /^\d+(?:\.\d+)+$/.test(v.id)).map(v => v.id))];
    if (!versions.length) throw new Error('Empty release manifest');
    cached = { versions, source: 'mojang' };
    refreshAfter = Date.now() + 3600000;
  } catch {
    refreshAfter = Date.now() + 60000;
  } finally {
    loading = null;
  }
  return cached;
}
module.exports = () => Date.now() < refreshAfter ? Promise.resolve(cached) : (loading ||= refresh());
