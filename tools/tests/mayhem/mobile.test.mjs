import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { createRequire, registerHooks } from 'node:module'
import { fileURLToPath, pathToFileURL } from 'node:url'
import test from 'node:test'
import { loadMayhem, mobile, mayhem } from './load.mjs'

// 使用 uni-app 工具链的真实 Vue 响应式实现，只替换设备存储和网络传输。
const require = createRequire(import.meta.url)
const vue = require.resolve('vue', { paths: [
  process.env.MAYHEM_VUE_ROOT, fileURLToPath(mobile), fileURLToPath(new URL('../.artifacts/mobile-uni-cli/', mobile))
].filter(Boolean) })
const { parse, compileScript } = createRequire(vue)('vue/compiler-sfc')
const { renderToString } = createRequire(vue)('vue/server-renderer')
registerHooks({
  resolve(specifier, context, next) {
    if (specifier === 'vue') return next(pathToFileURL(vue).href, context)
    if (specifier.startsWith('@/')) return next(new URL(specifier.slice(2), mobile).href, context)
    return next(specifier, context)
  },
  load(url, context, next) {
    if (!url.startsWith(mobile.href) || !url.endsWith('.vue')) return next(url, context)
    const filename = fileURLToPath(url)
    const { descriptor, errors } = parse(readFileSync(filename, 'utf8'), { filename })
    assert.deepEqual(errors, [])
    const { content } = compileScript(descriptor, {
      id: 'relay', inlineTemplate: true,
      templateOptions: { compilerOptions: { isCustomElement: tag => /^[a-z]/.test(tag) } }
    })
    return { format: 'module', shortCircuit: true, source: content }
  }
})
const { effectScope, h, nextTick } = require(vue)
const { hasMayhem, clearRound, readRound } = await loadMayhem()
const matchKey = 'c'.repeat(32)
const binding = 'sc.companion.binding.v1'
const round = 'sc.companion.mayhem.round.v1'
const pref = 'sc.companion.mayhem.hero.v1.110'
const server = 'https://server.invalid'
const storage = new Map([[binding, { token: 'a'.repeat(64), server, name: '已绑定电脑' }]])
let wire
let writing = true
globalThis.window = { location: { origin: server, protocol: 'https:' } }
globalThis.uni = {
  getStorageSync: key => structuredClone(storage.get(key)),
  setStorageSync(key, data) {
    if (!writing) throw new Error('存储空间已满')
    storage.set(key, structuredClone(data))
  },
  removeStorageSync: key => storage.delete(key),
  connectSocket({ url }) {
    wire = {
      url, sent: [],
      onOpen(callback) { this.open = callback },
      onMessage(callback) { this.message = callback },
      onError(callback) { this.error = callback },
      onClose(callback) { this.closed = callback },
      send({ data }) { this.sent.push(JSON.parse(data.slice(0, -1))) },
      close() {},
      receive(message) { this.message({ data: JSON.stringify(message) + '\x1e' }) },
      event(target, value) { this.receive({ type: 1, target, arguments: [value] }) }
    }
    return wire
  }
}
const { snapshot, relay, relayForeground, phaseName } = await import(new URL('stores/relay.js', mobile))
const { useMayhem } = await import(new URL('useMayhem.js', mayhem))
const game = (overrides = {}) => ({
  clientOnline: true, phase: 'playing', players: [], gold: 2000,
  mayhem: { championId: 110, matchKey, items: [], shop: [], routes: [], augmentIds: [], ...overrides }
})
const offer = (cards, remainingSeconds = 10) => ({ cards, remainingSeconds })
const send = async frame => { wire.event('Snapshot', frame); await nextTick() }

function connect() {
  relayForeground(true)
  assert.equal(wire.url, 'wss://server.invalid/hubs/companion')
  wire.open()
  assert.deepEqual(wire.sent[0], { protocol: 'json', version: 1 })
  wire.receive({})
  const hello = wire.sent[1]
  assert.equal(hello.target, 'HelloMobile')
  assert.deepEqual(hello.arguments, ['a'.repeat(64)])
  wire.receive({ type: 3, invocationId: hello.invocationId, result: true })
  wire.event('PeerChanged', { bound: true, online: true })
  assert.equal(relay.online, true)
}

function panel(t) {
  assert.ok(hasMayhem(snapshot.value))
  const scope = effectScope()
  t.after(() => scope.stop())
  return scope.run(() => useMayhem())
}

test.beforeEach(() => {
  clearRound()
  storage.delete(pref)
  connect()
})
test.afterEach(() => {
  writing = true
  relayForeground(false)
})

test('旧版绑定、普通对局与缺字段快照回退，保留原始记分板并可在同一连接升级', async () => {
  const legacy = { clientOnline: true, phase: 'playing', allyKills: 3, players: [{ ally: true, champion: '维鲁斯' }] }
  for (const value of [legacy, { ...legacy, mayhem: null }, { ...legacy, mayhem: { championId: 110 } }]) {
    await send(value)
    assert.equal(hasMayhem(snapshot.value), false)
    assert.equal(phaseName.value, '对局中')
    assert.equal(snapshot.value.allyKills, 3)
  }
  await send(game({ items: null, futureField: 1 }))
  assert.ok(hasMayhem(snapshot.value))
  await send(legacy)
  assert.equal(hasMayhem(snapshot.value), false)
  assert.equal(wire.sent.length, 2)
})

test('渲染同一设备的旧记分板、海克斯面板和不完整扩展，原有对局数据始终可见', async () => {
  const { default: RelayView } = await import(new URL('features/relay/RelayView.vue', mobile))
  const base = { clientOnline: true, phase: 'playing', champion: '维鲁斯', gameSeconds: 185,
    players: [{ ally: true, self: true, champion: '维鲁斯' }, { ally: false, champion: '安妮' }] }
  for (const mayhem of [undefined, game({ offer: offer([1029, 1036, 0]) }).mayhem,
    { shop: '未知格式' }, null]) {
    await send({ ...base, mayhem })
    const html = await renderToString(h(RelayView))
    assert.match(html, /维鲁斯/)
    assert.match(html, /安妮/)
    assert.match(html, /03:05/)
    if (mayhem?.offer) {
      assert.match(html, /海克斯大乱斗/)
      assert.match(html, /本轮候选/)
      assert.match(html, /显示双方装备/)
    } else {
      assert.match(html, /实时对局/)
      assert.doesNotMatch(html, /本轮候选|显示双方装备/)
    }
  }
})

test('手机端与中继使用相同的三至四卡规则，未识别卡位可重复，已知卡位不可重复', () => {
  for (const cards of [[0, 1100, 1120], [0, 0, 999999, 1099], [1001, 1002, 1003, 1004]]) {
    assert.ok(hasMayhem(game({ offer: offer(cards, 15) })))
  }
  for (const cards of [[1001, 1002], [0, 0, 0], [1001, 0, 0], [1001, 1001, 1002], [999, 1001, 1002],
    [0, 1001, 1002, 1003, 0], [1.2, 1001, 1002], [1001, 1002, 10000001]]) {
    assert.equal(hasMayhem(game({ offer: offer(cards) })), false, JSON.stringify(cards))
  }
  for (const seconds of [0, 16, 0.5]) assert.ok(!hasMayhem(game({ offer: offer([0, 1100, 1120], seconds) })))
  assert.ok(!hasMayhem({ ...game({ offer: offer([0, 1100, 1120]) }), phase: 'draft' }))
})

test('旧英雄偏好按流派恢复，试配不写入实选，切阶段、OCR 和重抽清理旧候选', async t => {
  storage.set(pref, { style: 'hit', profiles: { hit: { 1029: 'prefer', 1036: 'invalid' }, auto: { 1036: 'backup' } } })
  await send({ ...game(), phase: 'draft' })
  const m = panel(t)
  assert.equal(m.style, 'hit')
  assert.deepEqual({ ...m.priorities }, { 1029: 'prefer' })
  m.setStyle('auto')
  assert.equal(m.priorities[1036], 'backup')
  m.setPriority(1036, 'ignore')
  assert.equal(storage.get(pref).profiles.hit[1029], 'prefer')
  m.select(1029, true)
  assert.equal(m.canConfirm, false)
  m.pin()
  assert.deepEqual(m.trial, [1029])
  await send(game())
  assert.deepEqual(m.trial, [])
  assert.equal(storage.has(round), false)
  m.select(1030, true)
  await send(game({ offer: offer([1029, 1036, 0]) }))
  assert.equal(m.preview, 0, '本轮真实卡片出现时，旧预选不可直接确认')
  m.select(1029)
  await send(game({ offer: offer([1029, 1036, 0], 8) }))
  assert.equal(m.preview, 1029)
  await send(game({ offer: offer([1030, 1054, 0]) }))
  assert.equal(m.canConfirm, false)
  m.confirm()
  assert.deepEqual(m.picked, [])
  m.select(1081, true, true)
  m.confirm()
  assert.equal(m.recorded, 1081)
  await send(game({ offer: offer([1030, 1054, 1081]) }))
  assert.equal(m.recorded, 1081, '同轮 OCR 补齐未知卡位后保留补录')
  assert.deepEqual(m.picked, [1081])
  assert.equal(m.offers.length, 0)
  assert.equal(wire.sent.length, 2)
})

test('旧轮次误识别为新轮次的一张卡时，只去重该项，保留其他卡位', async t => {
  const first = game({ offer: offer([1029, 1036, 1081]) })
  await send(first)
  const m = panel(t)
  m.select(1029)
  m.confirm()
  await send(first)
  assert.equal(m.recorded, 1029)
  await send(game())
  await send(game({ offer: offer([1030, 1029, 1054]) }))
  assert.equal(m.recorded, 0)
  assert.deepEqual(m.offers.map(o => o.position).sort(), [1, 3])
  m.select(1054)
  m.confirm()
  assert.deepEqual(m.picked, [1029, 1054])
})

test('后台时钟停顿不能确认过期候选，断线不串局，结算清除记录并保留偏好', async t => {
  const now = Date.now()
  const frame = game({ offer: offer([1029, 1036, 0], 4) })
  await send(frame)
  const m = panel(t)
  m.select(1029)
  const clock = t.mock.method(Date, 'now', () => now + 6000)
  m.confirm()
  assert.deepEqual(m.picked, [])
  clock.mock.restore()
  await send(frame)
  m.select(1029)
  m.confirm()
  m.setStyle('hit')
  relayForeground(false)
  await nextTick()
  assert.ok(m.stale)
  connect()
  await send(game())
  assert.deepEqual(panel(t).picked, [1029])
  assert.deepEqual(readRound(matchKey, 1), [])
  await send(game({ matchKey: 'd'.repeat(32) }))
  assert.ok(m.stale)
  assert.deepEqual(panel(t).picked, [])
  await send({ clientOnline: true, phase: 'results' })
  assert.ok(!storage.has(round))
  assert.equal(storage.get(pref).style, 'hit')
})

test('旧版潘朵拉连续记录可恢复，撤销和重新补录互不污染，写入失败时内存保留', async t => {
  const picks = [1004, 1030, 12317].map(id => ({ id, offer: '' }))
  storage.set(round, { match: matchKey, champion: 110, picks, time: Date.now() })
  await send(game())
  const m = panel(t)
  assert.deepEqual(m.picked, [12317])
  m.remove(12317)
  assert.deepEqual(m.picked, [1004, 1030])
  m.select(12317, true)
  m.confirm()
  m.select(1088, true)
  m.confirm()
  assert.deepEqual(m.picked, [12317, 1088])
  assert.ok(!m.notes.some(n => n.ids.includes(1004)))
  m.remove(12317)
  assert.deepEqual(m.picked, [1088])
  writing = false
  m.select(1030, true)
  m.confirm()
  assert.match(m.warning, /内存/)
  assert.deepEqual(panel(t).picked, [1088, 1030])
  assert.equal(wire.sent.length, 2)
})
