const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const MY_SELECTION = '/lol-champ-select/v1/session/my-selection';

function makeWindow() {
  class FakeXhr {
    open(method, url) { this.method = method; this.url = url; }
    send(body) { this.constructor.delivered.push({ method: this.method, url: this.url, body }); }
  }
  FakeXhr.delivered = [];
  const win = {
    XMLHttpRequest: FakeXhr,
    fetch: (url, init) => {
      win.fetched.push({ url: String(url), method: init && init.method, body: init && init.body });
      return Promise.resolve({ ok: true, json: async () => ({}) });
    },
    fetched: [],
    frames: [],
  };
  return { win, FakeXhr };
}

function fixture() {
  const { win, FakeXhr } = makeWindow();
  const storage = new Map();
  const ctx = vm.createContext({
    window: win,
    document: { querySelectorAll: () => [], getElementById: () => null },
    localStorage: {
      setItem: (key, value) => storage.set(key, value),
      getItem: key => (storage.has(key) ? storage.get(key) : null),
      removeItem: key => storage.delete(key),
    },
    setTimeout, clearTimeout, setInterval: () => 0, clearInterval: () => {},
    AbortController, URL, fetch: win.fetch, Date,
  });
  vm.runInContext(fs.readFileSync(process.env.PENGU_PLUGIN_SOURCE || path.join(__dirname, '..', 'index.js'), 'utf8')
    .replaceAll('export function ', 'function '), ctx);
  vm.runInContext('active = true', ctx);
  return { ctx, win, FakeXhr, run: code => vm.runInContext(code, ctx) };
}

function clickSkin(f, skinId, chromaId = 0) {
  const xhr = new f.FakeXhr();
  xhr.open('PATCH', MY_SELECTION);
  xhr.send(JSON.stringify({ selectedSkinId: skinId, selectedChromaId: chromaId }));
}

test('captures the champion-select skin PATCH from XHR and fetch', () => {
  const f = fixture();
  f.run('installIntoWindow(window)');

  clickSkin(f, 103016);
  assert.equal(f.run('skinIntent').skinId, 103016);

  f.run(`window.fetch(${JSON.stringify(MY_SELECTION)}, { method: 'PATCH', body: '{"selectedSkinId":266007}' })`);
  assert.equal(f.run('skinIntent').skinId, 266007);
  assert.equal(f.run('intentMatches'), 2);
});

test('reinstalls when the client replaces the XHR wrapper', () => {
  const f = fixture();
  f.run('installIntoWindow(window)');
  clickSkin(f, 103016);

  // 客户端框架在引导后会重建 XHR 原型方法，旧的一次性 WeakSet 会失去钩子。
  const replacement = f.FakeXhr.prototype.send;
  f.FakeXhr.prototype.send = function (body) { return replacement.call(this, body); };
  assert.equal(f.run('installIntoWindow(window)'), 'ok');
  clickSkin(f, 103017);

  assert.equal(f.run('skinIntent').skinId, 103017);
  assert.equal(f.FakeXhr.delivered.length, 2);
});

test('hooks nested same-origin frames', () => {
  const f = fixture();
  const child = makeWindow();
  f.win.frames.push(child.win);
  f.run('scanIntentWindows(window, 0, "top", [])');

  const xhr = new child.FakeXhr();
  xhr.open('PATCH', MY_SELECTION);
  xhr.send(JSON.stringify({ selectedSkinId: 266030 }));

  assert.equal(f.run('skinIntent').skinId, 266030);
});

test('a repeated click of the same skin produces a fresh intent after the cooldown', () => {
  const f = fixture();
  f.run('installIntoWindow(window)');
  f.run('Date.now = () => 1000');
  clickSkin(f, 103016);
  const first = f.run('skinIntent.at');

  f.run('Date.now = () => 1100');
  clickSkin(f, 103016);
  assert.equal(f.run('skinIntent.at'), first);

  f.run('Date.now = () => 2000');
  clickSkin(f, 103016);
  assert.equal(f.run('skinIntent.at'), 2000);
});

test('ignores requests that carry no skin selection', () => {
  const f = fixture();
  f.run('installIntoWindow(window)');
  clickSkin(f, 0);
  assert.equal(f.run('skinIntent'), null);
  assert.equal(f.run('intentRejected'), 1);
});
