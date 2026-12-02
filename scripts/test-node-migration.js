// node --test scripts/test-node-migration.js
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const os = require('node:os');
const path = require('node:path');
const { createHash } = require('node:crypto');
const { parseJarMetadata } = require('../lib/mod-jar');
const { satisfies } = require('../lib/versions');
const backend = require('../server');
const hash = b => createHash('sha512').update(b).digest('hex');

// Stored ZIP entries; generate all inputs in test-owned directories.
function jar(entries) {
  let offset = 0; const locals = [], central = [];
  for (const [file, contents] of Object.entries(entries)) {
    const name = Buffer.from(file), data = Buffer.from(contents), header = Buffer.alloc(30), index = Buffer.alloc(46);
    header.writeUInt32LE(0x04034b50); header.writeUInt32LE(data.length,18); header.writeUInt32LE(data.length,22); header.writeUInt16LE(name.length,26);
    index.writeUInt32LE(0x02014b50); index.writeUInt32LE(data.length,20); index.writeUInt32LE(data.length,24); index.writeUInt16LE(name.length,28); index.writeUInt32LE(offset,42);
    locals.push(header,name,data); central.push(index,name); offset += header.length + name.length + data.length;
  }
  const end = Buffer.alloc(22), directory = Buffer.concat(central);
  end.writeUInt32LE(0x06054b50); end.writeUInt16LE(Object.keys(entries).length,8); end.writeUInt16LE(Object.keys(entries).length,10); end.writeUInt32LE(directory.length,12); end.writeUInt32LE(offset,16);
  return Buffer.concat([...locals,directory,end]);
}
function fabric(id, version, depends = {}) { return jar({ 'fabric.mod.json': JSON.stringify({ id, version, name: id, depends }) }); }
test('Commented NeoForge descriptors, shaded metadata and JarJar wrappers', () => {
  const nested = jar({
    'fabric.mod.json': '{"id":"shaded_lib","version":"1","name":"Wrong Library"}',
    'META-INF/MANIFEST.MF': 'Manifest-Version: 1.0\r\nImplementation-Version: 1.2.\r\n 3+mc1\r\n\r\n',
    'META-INF/neoforge.mods.toml': '[[mods]] # mandatory\nmodId="real_mod"\nversion="${file.jarVersion}"\ndisplayName="Readable # name"\ndescription="""\n[[mods]]\nmodId="fake_mod"\n"""\n[[dependencies."real_mod"]] # comment\nmodId="example"\ntype="required"\nversionRange="[1.2,)"'
  });
  const wrapped = jar({ 'child.jar': nested, 'META-INF/jarjar/metadata.json': '{"jars":[{"path":"child.jar"}]}' });
  const m = parseJarMetadata('鏈烘\uE000.jar', wrapped);
  assert.equal(m.id,'real_mod'); assert.equal(m.name,'Readable # name'); assert.equal(m.version,'1.2.3+mc1');
  assert.deepEqual(m.deps,['example']); assert.equal(m.loader,'neoforge');
  assert.equal(parseJarMetadata('dual.jar',nested,'fabric').id,'shaded_lib');
});
test('Fabric and Maven dependency ranges keep exact game patches distinct', () => {
  for (const [version, rule, expected] of [['26.2','~26.2-',true],['26.1','26.1.1',false],['1.2+build','>=1.2',true],['0.29.6','>=0.29.5- <0.30.0-',true],['0.5.1','>=0.5.11',false],['1.2-beta','1.2.x',true]]) assert.equal(satisfies(version,{rule,syntax:'fabric'}),expected);
  assert.equal(satisfies('1.2.11a',{rule:'[1.2.4a,)',syntax:'maven'}),true);
  assert.equal(satisfies('1.21.2',{rule:'[1.21.1,1.21.2)',syntax:'maven'}),false);
});
test('Migration commits verified downloads, reuses exact matches and protects conflicts', async t => {
  const temp = await fs.mkdtemp(path.join(os.tmpdir(),'mc-mod-migrator-test-')); t.after(() => fs.rm(temp,{recursive:true,force:true}));
  const sourceFolder = path.join(temp,'before','mods'), targetFolder = path.join(temp,'after','mods');
  await fs.mkdir(sourceFolder,{recursive:true}); await fs.mkdir(targetFolder,{recursive:true});
  backend.setLogDirectory(path.join(temp,'logs'));
  const sourceA = fabric('example','1'), sourceB = fabric('addon','1');
  const newA = fabric('example','2.0+mc26.2',{minecraft:'~26.2-'}), newB = fabric('addon','2',{ absent:'>=1' });
  await fs.writeFile(path.join(sourceFolder,'乱码\uE000.jar'),sourceA);
  await fs.writeFile(path.join(sourceFolder,'addon.jar'),sourceB);
  const projects = { [hash(sourceA)]:'example', [hash(sourceB)]:'addon' }, files = { example:newA, addon:newB };
  let invalidHash = false;
  t.mock.method(globalThis,'fetch',async url => {
    const u = new URL(url);
    if (u.pathname.startsWith('/v2/version_file/')) return Response.json({project_id:projects[u.pathname.split('/').pop()]});
    if (u.pathname.startsWith('/v2/project/')) {
      const key = u.pathname.split('/')[3];
      return Response.json([{loaders:['fabric'],game_versions:['26.2'],version_type:'release',version_number:'2', files:[{primary:true,filename:key+'.jar',hashes:{sha512:invalidHash?'0'.repeat(128):hash(files[key])},url:'https://cdn.example/'+key}]}]);
    }
    if (u.host === 'cdn.example') return new Response(files[u.pathname.slice(1)]);
    throw Error('Unexpected request '+url);
  });
  async function migrate() {
    const job = {id:'test', completed:0, results:[], logs:[]};
    await backend.runMigration(job,{sourceFolder,targetFolder,loader:'fabric',gameVersion:'26.2',migrateConfigs:false});
    assert.equal(job.completed, job.total);
    return job.results;
  }
  let results = await migrate();
  assert.equal(results.find(r=>r.mod.id==='example').status,'migrated');
  assert.match(results.find(r=>r.mod.id==='addon').reason,/absent/);
  assert.deepEqual(await fs.readdir(targetFolder),['example.jar']);
  assert.deepEqual(await fs.readFile(path.join(targetFolder,'example.jar')),newA);
  results = await migrate();
  assert.equal(results.find(r=>r.mod.id==='example').reused,true);
  const old = fabric('example','1.1'); await fs.writeFile(path.join(targetFolder,'example.jar'),old);
  results = await migrate();
  assert.equal(results.find(r=>r.mod.id==='example').status,'skipped');
  assert.deepEqual(await fs.readFile(path.join(targetFolder,'example.jar')),old);
  await fs.unlink(path.join(targetFolder,'example.jar')); invalidHash = true;
  results = await migrate();
  assert.match(results.find(r=>r.mod.id==='example').reason,/校验失败/);
  assert.deepEqual(await fs.readdir(targetFolder),[]);
});
