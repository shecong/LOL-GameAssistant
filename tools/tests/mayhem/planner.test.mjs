import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import test from 'node:test'
import { loadMayhem, mobile } from './load.mjs'

const { plan, createRanker, augments, augment, item, styles, heroPlan, gearRules, usableEffects } = await loadMayhem()
const roster = JSON.parse(readFileSync(new URL('../LOL-GameAssistant/Resources/cslol-champion-search.json', mobile), 'utf8'))
const champions = Object.entries(roster).filter(([key]) => !key.startsWith('Jade_')).map(([, row]) => row.championId)
const stock = (id, count = 1) => ({ id, count, name: item(id)?.name || '#' + id })
const playing = (championId, items = [], options = {}) => ({
  phase: 'playing', gold: 1500, mayhem: { championId, items, ...options }
})
const ids = build => build.items.map(i => i.id)

function checkSuggestions(result, label) {
  const counts = [0, 0, 0]
  const { suggestions, details } = result
  assert.ok(suggestions.length > 0, label)
  assert.equal(new Set(suggestions).size, suggestions.length, label)
  for (const id of suggestions) {
    assert.ok(++counts[augment(id).rarity] <= 4, label)
    assert.ok(details[id].suggest && !['conflict', 'caution'].includes(details[id].kind), label)
    assert.ok(details[id].reason && !details[id].reason.includes('undefined'), label)
  }
}

test('全英雄 × 全风格，选人和对局使用同一套基础路线、预选分级和风险过滤', () => {
  assert.equal(new Set(champions).size, 173)
  for (const championId of champions) {
    const game = playing(championId)
    const ranker = createRanker()
    for (const { id: style } of styles) {
      const result = plan({ game, style, ranker })
      const label = championId + '/' + style
      checkSuggestions(result, label)
      assert.ok(result.builds.length > 0, label)
      const draft = plan({ game: { ...game, phase: 'draft' }, style, ranker })
      assert.deepEqual(draft.builds.map(ids), result.builds.map(ids), label)
      assert.ok(draft.builds.every(b => !/金币已够|约差/.test(b.reason)), label)
      assert.deepEqual(draft.suggestions, result.suggestions, label)
    }
  }
})

test('全英雄 × 每张强化实际试配，检查装备限制、重复、空路线和缺失名称', t => {
  let checked = 0
  for (const championId of champions) {
    const game = playing(championId)
    const ranker = createRanker()
    const hero = heroPlan(championId)
    for (const { id } of augments) {
      const label = championId + '/' + id
      const { builds, notes } = plan({ game, preview: id, ranker })
      const taken = usableEffects([id], hero)
      const gear = gearRules({ championId, taken, traits: hero.traits })
      assert.ok(builds.length && builds.length <= 2, label)
      for (const build of builds) {
        assert.ok(build.title && build.reason && build.items.length && build.items.length <= 3, label)
        assert.ok(!build.reason.includes('undefined'), label)
        if (id === 1004) {
          assert.doesNotMatch(build.title, /大招|终极/, label)
          assert.ok(!ids(build).some(x => [2512, 3050, 3073, 3118, 6696].includes(x)), label)
        }
        const reserved = []
        for (const entry of build.items) {
          assert.equal(entry.name, item(entry.id)?.name, label)
          assert.ok(entry.name && !gear.blocked(entry.id, reserved), label + '/' + entry.id)
          reserved.push(entry.id)
        }
      }
      assert.ok(notes.every(n => n.ids.includes(id) && n.reason), label)
      checked++
    }
  }
  t.diagnostic(checked + ' 组独立试配')
})

test('每张强化的试配与正式记录结果一致，切换英雄和装备后缓存不串局', () => {
  const ranker = createRanker()
  for (const [index, { id }] of augments.entries()) {
    const game = playing(champions[index % champions.length], [stock(1058), stock(1001)])
    const picked = [1004, 1036].filter(p => p !== id)
    const input = { game, picked, cards: [0, id, 3000000], ranker }
    const preview = plan({ ...input, preview: id })
    const recorded = plan({ ...input, picked: [...picked, id] })
    assert.deepEqual(preview.builds, recorded.builds, String(id))
    assert.deepEqual(preview.notes, recorded.notes, String(id))
    assert.ok(!recorded.suggestions.includes(id))
    assert.ok(!recorded.offers.some(o => o.id === id), '已记录仍出现在候选 ' + id)
  }
})

test('真实卡位、未识别和未来编号保留，忽略和强制优先都不能绕过硬冲突', () => {
  const ranker = createRanker()
  const game = playing(1)
  const cards = [1088, 0, 1036, 999999]
  const priorities = { 1088: 'prefer', 999999: 'ignore' }
  const options = { game, cards, priorities, ranker }
  const result = plan({ ...options, picked: [1004] })
  assert.deepEqual(result.offers.map(o => o.position), [3, 4, 1, 2])
  assert.equal(result.details[1088].kind, 'conflict')
  assert.ok(!result.suggestions.includes(1088))
  assert.ok(!result.suggestions.includes(999999))
  assert.equal(plan(options).offers[0].id, 1088)
  game.mayhem.items = [stock(3118)]
  assert.equal(plan({ ...options, cards: [1004, 1036, 0] }).details[1004].kind, 'conflict')
  assert.equal(plan({ game, picked: [1004, 1088] }).notes[0].kind, 'conflict')
  assert.equal(plan({ game, picked: [1088, 1004] }).notes[0].kind, 'conflict')
})

test('跨版本路线、任务合成、配方抵扣、金币变化和桌面名称', () => {
  const ranker = createRanker()
  const routes = [{ core: [3089, 3157], starter: [1058], optional: [] }]
  const game = playing(99999, [stock(1058)], { routes, shop: [{ ...stock(3089), name: '桌面帽子' }] })
  const first = () => plan({ game, picked: [1156], ranker }).builds[0]
  assert.equal(first().items[0].name, '桌面帽子')
  assert.match(first().reason, /约差 800 金/)
  game.mayhem.items[0].count = 2
  assert.match(first().reason, /金币已够/)
  game.mayhem.items = [stock(3089), stock(2421)]
  assert.deepEqual(ids(first()), [3157])
  assert.match(first().reason, /约差 150 金/)
  game.mayhem.items = [stock(228002)]
  assert.equal(first(), undefined)
  game.mayhem.items = null
  assert.match(first().reason, /等待装备同步/)
  game.phase = 'draft'
  assert.match(first().reason, /无用大棒起步/)
})

test('禁用大招后，服务器短路线不应继续主推出装依赖大招的装备', () => {
  const game = playing(99999, [], { routes: [{ core: [3118, 6655], optional: [] }] })
  const result = plan({ game, picked: [1004], style: 'spell' })
  assert.deepEqual(ids(result.builds[0]), [6655])
})

test('逐条购买每位英雄路线的核心装备，模拟桌面推荐叠加和实战背包更新', t => {
  let count = 0
  for (const championId of champions) {
    const hero = heroPlan(championId)
    const ranker = createRanker()
    for (const { core, optional } of hero.routes) {
      for (let size = 1; size <= core.length; size++) {
        const held = core.slice(0, size)
        const game = playing(championId, held.map(id => stock(id)), {
          routes: [{ core, optional, starter: [] }], augmentIds: hero.favorites
        })
        const label = championId + '/' + held
        const result = plan({ game, ranker, picked: [hero.favorites[0]] })
        assert.ok(result.builds.length, label)
        for (const build of result.builds) {
          assert.ok(ids(build).every(id => !held.includes(id)), label)
          assert.equal(new Set(ids(build)).size, build.items.length, label)
        }
        assert.ok(!result.suggestions.includes(hero.favorites[0]), label)
        count++
      }
    }
  }
  t.diagnostic(count + ' 个装备购买阶段')
})

test('只对敌方已展示的装备调整出装，忽略己方同款装备，旧端无物品字段也可推荐', () => {
  const ranker = createRanker()
  const game = playing(99999, [], { routes: [{ core: [3031, 3036], optional: [] }] })
  const next = () => plan({ game, ranker }).builds[0]
  game.players = [{ ally: true, itemIds: [3075] }, { ally: false }]
  assert.equal(ids(next())[0], 3031)
  game.players[1].itemIds = [3075]
  assert.equal(ids(next())[0], 3036)
  assert.match(next().reason, /护甲/)
  game.players = null
  assert.equal(ids(next())[0], 3031)
})
