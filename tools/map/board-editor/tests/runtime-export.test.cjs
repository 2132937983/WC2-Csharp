const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { webcrypto } = require('node:crypto');
const app = fs.readFileSync(path.join(__dirname, '..', 'app.js'), 'utf8');
const code = app.slice(app.indexOf('function buildMeshBinary('), app.indexOf('\ncanvas.addEventListener("pointerdown"', app.indexOf('function buildMeshBinary(')));

function fixture() {
  const files = new Map(), writes = [];
  const directory = (prefix = '') => ({
    getDirectoryHandle: async name => directory(prefix + name + '/'),
    getFileHandle: async (name, options) => {
      const key = prefix + name;
      if (!files.has(key) && !options?.create) throw Object.assign(new Error('missing'), { name: 'NotFoundError' });
      return { getFile: async () => files.get(key), createWritable: async () => ({
        write: async blob => { files.set(key, blob); writes.push(key); }, close: async () => {},
      }) };
    },
  });
  const button = {}, messages = [];
  const context = vm.createContext({ Blob, ArrayBuffer, DataView, Uint8Array, Map, crypto: webcrypto,
    showDirectoryPicker: async () => directory(),
    fetch: async () => ({ ok: true, blob: async () => new Blob([
      '<svg xmlns="http://www.w3.org/2000/svg" width="100" height="80"><rect width="50" height="80" fill="blue"/><rect x="50" width="50" height="80" fill="red"/></svg>',
    ], { type: 'image/svg+xml' }) }),
    document: { querySelector: () => button },
    state: { project: { name: 'Fixture', workArea: { x: 75.125, y: 10, width: 50.25, height: 40, wrapX: true },
      source: { width: 100, height: 80 }, cells: [{}], regions: [{}] }, background: { src: 'base.svg' } },
    ui: { validationText: {}, generationProgress: {} }, exportPackageId: () => 'fixture',
    buildExportAreas: async () => [{ id: 0, sourceRegionId: 12, domainKind: 'sea',
      geometry: [[[[0, 0], [50.25, 0], [50.25, 40], [0, 40], [0, 0]]]] }],
    geometryBackend: { triangulateAreas: async () => [1, 2, 0, 0, 50.25, 0, 50.25, 40, 0, 0, 50.25, 40, 0, 40] },
    escapeXml: value => String(value).replaceAll('&', '&amp;').replaceAll('"', '&quot;'),
    showTaskComplete: (text, title) => messages.push({ text, title }),
  });
  vm.runInContext(code, context);
  return { context, files, writes, messages, button };
}

test('runtime export preserves precise crop, references shared SVG and publishes document last', async () => {
  const { context, files, writes, button } = fixture();
  await context.exportBoard();
  const map = JSON.parse(await files.get('generated/fixture/map.document.json').text());
  assert.equal(map.format, 'wc2-map-document');
  assert.equal(map.crop.x, 75.125);
  assert.equal(map.crop.width, 50.25);
  assert.equal(map.repeatX, false);
  assert.equal(map.source.repeatX, true);
  assert.equal(map.source.uri, '../bases/base.svg');
  for (const resource of [map.geometry, map.mesh]) {
    const blob = files.get('generated/fixture/' + resource.uri);
    assert(blob.size > 0);
    assert.equal(resource.sha256, undefined);
  }
  assert.equal(writes.at(-1), 'generated/fixture/map.document.json');
  assert(![...files.keys()].some(key => /\.png$|\.raw$/.test(key)));
  assert.equal(button.disabled, false);
  assert.equal(context.state.generating, false);
  if (process.env.MAP_EXPORT_FIXTURE) for (const [file, blob] of files) {
    const target = path.join(process.env.MAP_EXPORT_FIXTURE, file);
    fs.mkdirSync(path.dirname(target), { recursive: true });
    fs.writeFileSync(target, Buffer.from(await blob.arrayBuffer()));
  }
});
test('type, economy and link attribute tables remain separate named resources',async()=>{
  const {context,files}=fixture();
  context.boardAttributeUI={resourcesForExport:async()=>({
    regionTypes:{format:'wc2-region-types',entries:[{areaId:0,sourceRegionId:12,type:'port'}]},
    regionEconomy:{format:'wc2-region-economy',entries:[{areaId:0,sourceRegionId:12,baseTax:4,baseIndustry:2}]},
    linkAttributes:{format:'wc2-link-attributes',topologyEdges:[],remoteLinks:[]},
  })};
  await context.exportBoard();
  const map=JSON.parse(await files.get('generated/fixture/map.document.json').text());
  for(const kind of ['regionTypes','regionEconomy','linkAttributes']) {
    const ref=map[kind],blob=files.get('generated/fixture/'+ref.uri);
    assert.equal(ref.uri, `${kind}.json`);assert.equal(ref.sha256,undefined);
    assert.equal(JSON.parse(await blob.text()).format,context.boardAttributeUI?({regionTypes:'wc2-region-types',regionEconomy:'wc2-region-economy',linkAttributes:'wc2-link-attributes'})[kind]:null);
  }
  assert.notEqual(map.regionTypes.uri,map.regionEconomy.uri);
  assert(!JSON.parse(await files.get('generated/fixture/'+map.geometry.uri).text()).features[0].properties.baseIndustry);
});
test('generated presentation points are exported as a separate named table',async()=>{
  const {context,files}=fixture();
  vm.runInContext(fs.readFileSync(path.join(__dirname,'../board-presentation.js'),'utf8'),context);
  await context.exportBoard();const map=JSON.parse(await files.get('generated/fixture/map.document.json').text());
  const blob=files.get('generated/fixture/'+map.regionPresentation.uri),table=JSON.parse(await blob.text());
  assert.equal(map.regionPresentation.uri,'regionPresentation.json');assert.equal(map.regionPresentation.sha256,undefined);
  assert.equal(table.format,'wc2-region-presentation');assert.equal(table.entries[0].sourceRegionId,12);
  assert.equal(table.geometryRevision,map.revision);
  const geometry=JSON.parse(await files.get('generated/fixture/'+map.geometry.uri).text());
  assert.equal(geometry.features[0].properties.renderPoints,undefined);
});
test('authored point edits survive export and stale geometry points never overwrite a valid package',async()=>{
  const {context,files,writes,messages}=fixture();
  vm.runInContext(fs.readFileSync(path.join(__dirname,'../board-presentation.js'),'utf8'),context);
  await context.exportBoard();let map=JSON.parse(await files.get('generated/fixture/map.document.json').text());
  const point=JSON.parse(await files.get('generated/fixture/'+map.regionPresentation.uri).text());point.entries[0].army=[4,4];
  context.boardPresentationUI={resourceForExport:async()=>point};
  await context.exportBoard();map=JSON.parse(await files.get('generated/fixture/map.document.json').text());
  const exported=JSON.parse(await files.get('generated/fixture/'+map.regionPresentation.uri).text());
  assert.deepEqual(exported.entries[0].army,[4,4]);
  const before=writes.length;point.geometryRevision='stale';await context.exportBoard();
  assert.equal(writes.length,before);assert.match(messages.at(-1).text,/不匹配/);
});

test('reexport reuses base and overwrites named resources without accumulating revisions', async () => {
  const { context, files, writes } = fixture();
  await context.exportBoard();
  const first = JSON.parse(await files.get('generated/fixture/map.document.json').text());
  context.state.project.workArea.width = 100;
  await context.exportBoard();
  const second = JSON.parse(await files.get('generated/fixture/map.document.json').text());
  assert.equal(second.repeatX, true);
  assert.equal(first.geometry.uri, second.geometry.uri);
  assert.notEqual(first.revision,second.revision);
  assert(![...files.keys()].some(key=>/[a-f0-9]{64}/.test(key)));
  assert(files.has('generated/fixture/' + first.geometry.uri));
  assert.equal(writes.filter(key => key.startsWith('generated/bases/')).length, 1);
});

test('invalid mesh is rejected before any runtime package is written', async () => {
  const { context, files, messages, button } = fixture();
  context.geometryBackend.triangulateAreas = async () => [1, 0];
  await context.exportBoard();
  assert.equal(files.size, 0);
  assert.match(messages.at(-1).text, /为空或损坏/);
  assert.equal(button.disabled, false);
});

test('a separate link resource has a stable name and is referenced without embedding it into geometry',async()=>{
  const {context,files}=fixture();
  const graph={format:'wc2-region-links-workspace',version:1,topologyId:'a'.repeat(64),
    regions:[{areaId:0,sourceRegionId:12}],autoEdges:[],overrides:{}};
  context.state.project.hexWorkspace={atoms:[{}]};
  context.boardLinkUI={basis:async()=>graph,graphForExport:async()=>graph};
  vm.runInContext(fs.readFileSync(path.join(__dirname,'..','board-links.js'),'utf8'),context);
  await context.exportBoard();
  const map=JSON.parse(await files.get('generated/fixture/map.document.json').text());
  assert.equal(map.topologyId,graph.topologyId);assert.equal(map.links.uri,'links.json');
  const blob=files.get('generated/fixture/'+map.links.uri),links=JSON.parse(await blob.text());
  assert.equal(links.format,'wc2-region-links');assert.equal(links.topologyId,map.topologyId);
  assert.equal(map.links.sha256,undefined);
  const geometry=JSON.parse(await files.get('generated/fixture/'+map.geometry.uri).text());
  assert.equal(geometry.metadata.topologyId,map.topologyId);assert.equal(geometry.links,undefined);
});

test('stale links are rejected before publishing an unrelated map revision',async()=>{
  const {context,files,messages}=fixture();context.state.project.hexWorkspace={atoms:[{}]};
  context.boardLinkUI={basis:async()=>({topologyId:'new'}),graphForExport:async()=>({topologyId:'old'})};
  await context.exportBoard();assert.equal(files.size,0);assert.match(messages.at(-1).text,/不匹配/);
});
