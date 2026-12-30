const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

test('Loader manifest, runtime and local test package identify the same plugin release', () => {
  const read = name => fs.readFileSync(path.join(__dirname, '..', name), 'utf8');
  const manifest = read('pengu.yml');
  const id = /^id:\s*([\w-]+)\s*$/m.exec(manifest)?.[1];
  const version = /^version:\s*(\d+\.\d+\.\d+)\s*$/m.exec(manifest)?.[1];
  assert.equal(id, 'lol-game-assistant-visuals');
  assert.ok(version);
  assert.equal(/^const VERSION = ['"]([^'"]+)['"];/m.exec(read('index.js'))?.[1], version);
  const lock = JSON.parse(read('package-lock.json'));
  for (const pkg of [JSON.parse(read('package.json')), lock, lock.packages['']]) {
    assert.equal(pkg.name, id);
    assert.equal(pkg.version, version);
  }
});
