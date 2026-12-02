// Read-only offline audit: node scripts/check-node-fixtures.js <fixture repo root>
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { scanFolder } = require('../lib/mod-jar');
const { prepareDownload, commitDownloads } = require('../lib/prepare-download');
const { satisfies } = require('../lib/versions');

(async () => {
  const root = path.resolve(process.argv[2] || '.'), audit = path.join(root, 'dist/fixture-audit');
  const temp = await fs.mkdtemp(path.join(os.tmpdir(),'mc-mod-preflight-'));
  try {
    for (const [group, count, loader, gameVersion] of [['mods1',40,'fabric','26.2'], ['mods2',170,'neoforge','1.21.1']]) {
      const source = await scanFolder(path.join(root, 'Test/Mod_Resource', group));
      const expected = JSON.parse(await fs.readFile(path.join(audit,'after-fix/scan',group+'-scan.json'),'utf8'));
      assert.equal(source.length,count);
      for (const row of expected) {
        const m = source.find(x=>x.file===row.mod.File);
        assert.deepEqual([m.id,m.loader,m.hash,m.unrecognized], [row.mod.Id,row.mod.Loader,row.mod.Hash,false],m.file);
      }
      const duplicates = [...new Set(source.filter(m=>m.duplicate).map(m=>m.id))];
      console.log(group + ': ' + count + ' identities, loaders and SHA-512 hashes match Windows. Duplicate IDs: ' + duplicates.join(', '));
      const available = new Map();
      for (const m of source) for (const [id, version] of Object.entries(m.provides)) {
        if (!available.has(id)) available.set(id, []);
        available.get(id).push(version);
      }
      const unmet = source.flatMap(m=>m.requires.filter(d=>m.deps.includes(d.id) && !available.get(d.id)?.some(v=>satisfies(v,d))).map(d=>[m.id,d]));
      assert.deepEqual(unmet,[]);
      const saved = path.join(audit,'downloads-'+loader);
      const checks = JSON.parse(await fs.readFile(path.join(saved,'download-checks.json'),'utf8'));
      const prepared = [];
      for (const record of checks.results) {
        const bytes = await fs.readFile(path.join(saved,path.win32.basename(record.file)));
        const id = ({ elementa:'resourcify',betterbiomeblend:'betterbiomereblend' })[record.id] || record.id;
        const candidate = { filename:record.candidate.File, hash:record.candidate.Hash, url:record.candidate.Url, algorithm:'sha512' };
        global.fetch = async url => { assert.equal(url, candidate.url); return new Response(bytes); };
        const item = await prepareDownload(source.find(m=>m.id===id), candidate, { existing:[], loader, gameVersion, staging:temp, targetFolder:temp });
        prepared.push(item);
      }
      // Same-version NeoForge folder supplies existing libraries. For 26.2
      // Fabric deliberately start empty to catch missing target dependencies.
      const existing = loader === 'neoforge' ? source.filter(m=>!prepared.some(p=>p.mod.id===m.id)) : [];
      const blocks = await commitDownloads(prepared,{existing,loader,gameVersion,targetFolder:temp});
      console.log(loader + ': cached packages verified: ' + prepared.map(p=>p.parsed.id).join(', ') + '. Dependency blocks: ' + [...blocks].map(([p,reason])=>p.mod.id+' '+reason).join(', '));
      assert.equal(prepared.length,4);
    }
  } finally { await fs.rm(temp,{recursive:true,force:true}); }
})().catch(error=>{ console.error(error); process.exitCode=1; });
