const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const SKINS = [
  { id: 80000, name: '不屈之枪 潘森', unlocked: true },
  { id: 80012, name: '狼神英灵 潘森', unlocked: false },
];

function fixture({ name = '狼神英灵 潘森', splash = '', skins = SKINS } = {}) {
  const calls = [];
  const ctx = vm.createContext({
    window: { setTimeout, clearTimeout, setInterval: () => 0, clearInterval: () => {} },
    document: {
      querySelector: (selector) => (selector === '.champion-skin-name' && name ? { textContent: name } : null),
      querySelectorAll: (selector) => {
        if (selector === '.champion-skin-name' && name) return [{ textContent: name }];
        if (selector.includes('champion-preview') && splash) return [{ src: splash }];
        return [];
      },
      getElementById: () => null,
      body: { classList: { add() {}, remove() {}, toggle() {} } },
    },
    localStorage: { getItem: () => null, setItem() {}, removeItem() {} },
    fetch: async (url, init) => {
      calls.push({ url: String(url), init });
      return { ok: true, json: async () => skins };
    },
    AbortController, URL, Date, setTimeout, clearTimeout,
  });
  vm.runInContext(fs.readFileSync(process.env.PENGU_PLUGIN_SOURCE || path.join(__dirname, '..', 'index.js'), 'utf8')
    .replaceAll('export function ', 'function '), ctx);
  vm.runInContext('active = true', ctx);
  return { ctx, calls, run: (code) => vm.runInContext(code, ctx) };
}

test('resolves the viewed skin from the carousel name', async () => {
  const f = fixture();
  const skin = await f.run('resolveViewedSkin()');
  assert.equal(skin.id, 80012);
  assert.equal(skin.unlocked, false);
});

test('matches names regardless of spacing differences', async () => {
  const f = fixture({ name: '狼神英灵潘森' });
  const skin = await f.run('resolveViewedSkin()');
  assert.equal(skin.id, 80012);
});

test('falls back to the splash URL when the name is unavailable', async () => {
  const f = fixture({ name: '', splash: 'https://127.0.0.1:4011/lol-game-data/assets/v1/champion-splashes/80/80012.jpg' });
  const skin = await f.run('resolveViewedSkin()');
  assert.equal(skin.id, 80012);
});

test('selects the skin through the my-selection endpoint', async () => {
  const f = fixture();
  await f.run('selectChampionSkin(window, 80012)');
  const patch = f.calls.find((call) => call.init && call.init.method === 'PATCH');
  assert.ok(patch, 'expected a PATCH call');
  assert.match(patch.url, /\/lol-champ-select\/v1\/session\/my-selection$/);
  assert.deepEqual(JSON.parse(patch.init.body), { selectedSkinId: 80012 });
});

test('chroma selection carries selectedChromaId', async () => {
  const f = fixture();
  await f.run('selectChampionSkin(window, 80012, 8001201)');
  const patch = f.calls.find((call) => call.init && call.init.method === 'PATCH');
  assert.ok(patch, 'expected a PATCH call');
  assert.deepEqual(JSON.parse(patch.init.body), { selectedSkinId: 80012, selectedChromaId: 8001201 });
});

test('carousel rewrite follows the managed unlock switch', () => {
  const f = fixture();
  const sample = JSON.stringify([{ id: 80012, unlocked: false }]);
  const call = `patchCarouselJson(${JSON.stringify(sample)})`;
  assert.equal(JSON.parse(f.run(call))[0].unlocked, true);
  f.run('managedConfig = { unlockLockedSkins: false }');
  assert.equal(JSON.parse(f.run(call))[0].unlocked, false);
  f.run('managedConfig = null');
});
