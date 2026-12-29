import { test } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { loadMayhem } from './load.mjs'

const { heroPlan, gearRules, affinity, augments, buyId, item, upgrades } = await loadMayhem()
const read = path => JSON.parse(readFileSync(new URL(path, import.meta.url), 'utf8'))
const champions = read('../../../LOL-GameAssistant/Resources/cslol-champion-search.json')
const roster = Object.entries(champions).filter(([name]) => !name.startsWith('Jade_'))
const shop = read('../../../LOL-Mobile/features/mayhem/items.json')
const known = new Set(augments.map(a => a.id))
const manaGear = [2503, 2522, 2526, 3003, 3004, 3110, 3118, 3119, 6655, 6657]
const rules = (held = [], taken = [], championId = 0) =>
  gearRules({ held, taken, championId, traits: heroPlan(championId).traits })

test('逐个核对桌面英雄的特征、强化偏好、核心与备选装备', () => {
  assert.ok(roster.length >= 173)
  assert.equal(new Set(roster.map(([, c]) => c.championId)).size, roster.length)
  for (const [name, { championId }] of roster) {
    const hero = heroPlan(championId)
    const { traits, favorites, routes } = hero
    assert.notEqual(traits.includes('melee'), traits.includes('ranged'), name)
    assert.equal(new Set(traits).size, traits.length, name)
    assert.equal(new Set(favorites).size, 5, name)
    assert.equal(favorites.length, 5, name)
    for (const id of favorites) {
      assert.ok(known.has(id), name + ' 强化 ' + id)
      const fit = affinity(id, hero, championId, [])
      assert.ok(!['conflict', 'caution'].includes(fit.kind), name + ' 强化 ' + id + ' ' + fit.reason)
    }
    assert.ok(routes.length >= 2, name)
    assert.equal(new Set(routes.map(r => r.title)).size, routes.length, name)
    assert.equal(new Set(routes.map(r => r.core.join(','))).size, routes.length, name)
    const gear = rules([], [], championId)
    for (const { core, optional, title } of routes) {
      assert.equal(core.length, 3, name + ' ' + title)
      const reserved = []
      for (const id of [...core, ...optional]) {
        const where = name + ' ' + title + ' ' + id
        assert.ok(item(id)?.name && item(id).gold > 0, where)
        assert.equal(buyId(id), id, where)
        assert.equal(gear.blocked(id, reserved), false, where)
        if (!traits.includes('mana')) assert.ok(!manaGear.includes(id), where)
        reserved.push(id)
      }
    }
  }
})

test('新英雄或老版本缺少英雄编号时不套用已有英雄配置', () => {
  for (const id of [0, undefined, null, '1', 1.5, 999999, 'constructor']) {
    assert.deepEqual(heroPlan(id), { traits: [], favorites: [], routes: [] })
  }
})

test('本地装备表的每个配方都能从所持配件合成，所有任务引用有效', () => {
  assert.equal(new Set(shop.map(([id]) => id)).size, shop.length)
  const base = rules()
  for (const [id, name, , parts] of shop) {
    if (base.blocked(id)) continue
    assert.ok(rules([id]).blocked(id), name)
    for (const part of parts || []) {
      assert.ok(item(part), name + ' 缺少配件 ' + part)
      assert.equal(rules([part]).blocked(id), false, name + ' 被配件阻断 ' + part)
    }
  }
  for (const [rune, targets] of Object.entries(upgrades)) {
    assert.ok(known.has(Number(rune)), rune)
    for (const target of targets) {
      assert.ok(item(target)?.name, rune + ' 目标 ' + target)
      assert.equal(base.blocked(target), false, rune + ' 目标 ' + target)
    }
  }
  assert.equal(rules([2421]).blocked(3157), false)
  assert.equal(rules([2422]).blocked(3111), false)
})

test('同组限购双向生效，界弓同时占用物穿和法穿，耀光只能升级一次', () => {
  for (const group of [
    [3006, 3008, 3009, 3020, 3047, 3111, 3158], [3156, 3053, 6673, 2525, 3003],
    [3003, 3004, 3119, 2526], [3033, 3036, 3071, 3302, 6694], [3135, 3137, 3302, 8010],
    [3102, 3814], [3074, 3748, 6698, 6631], [3068, 6664], [2051, 3112, 3177, 3184],
    [3078, 3100, 3508, 6662, 2510]
  ]) {
    for (const owned of group) {
      const gear = rules([owned], [1996])
      for (const other of group) assert.ok(gear.blocked(other), owned + ' → ' + other)
    }
  }
  assert.equal(rules([3036]).blocked(3135), false)
  assert.equal(rules([3057], [1996]).blocked(3100), false)
  assert.deepEqual(rules([3100], [1996]).extra([3031], []), [])
})

test('泪系进阶只释放法力流限购，成品不可直购，炽天使仍占救主灵刃', () => {
  for (const [result, base] of [[2530, 2526], [3040, 3003], [3042, 3004], [3121, 3119]]) {
    assert.equal(buyId(result), base)
    assert.ok(rules().blocked(result), item(result).name)
    assert.ok(rules([base]).blocked(3070))
    const after = rules([result])
    assert.ok(after.blocked(base))
    assert.equal(after.blocked(3070), false)
    assert.equal(after.blocked(3156), result === 3040)
  }
})

test('国服统计与乱斗物品编号双向去重', () => {
  for (const [alias, id] of [[3430, 123430], [4011, 124011], [6697, 126697], [223084, 3084]]) {
    assert.equal(buyId(alias), id)
    assert.ok(rules([alias]).blocked(id))
    assert.ok(rules([id]).blocked(alias), String(alias))
  }
  assert.deepEqual(rules([223084], [1152]).extra([], []), [])
})

for (const [rune, result, materials] of [
  [1156, 228002, [3089, 3157]], [1361, 223069, [3068, 6664]], [2141, 226668, [3748, 3074, 6698]]
]) {
  test('合成任务 ' + rune + ' 仅放行缺失材料，任务结算后不再推荐重购', () => {
    assert.deepEqual(upgrades[rune], materials)
    for (let mask = 0; mask < 2 ** materials.length; mask++) {
      const held = materials.filter((_, i) => mask & (1 << i))
      const missing = materials.filter(id => !held.includes(id))
      const gear = rules(held, [rune])
      assert.deepEqual(gear.extra([], []), missing)
      const reserved = [...gear.occupied]
      for (const id of missing) {
        assert.equal(gear.blocked(id, reserved), false)
        reserved.push(id)
        assert.ok(gear.blocked(id, reserved))
      }
    }
    for (const taken of [[], [rune]]) {
      const done = rules([result], taken)
      for (const id of materials) assert.ok(done.blocked(id))
      assert.deepEqual(done.extra([], []), [])
    }
    assert.ok(rules().blocked(result))
  })
}

test('挺进破坏者不计入九头蛇任务，持有时不同时给出互相矛盾的建议', () => {
  assert.ok(rules([3077], [2141]).blocked(6631))
  const gear = rules([6631], [2141])
  assert.deepEqual(gear.extra([], []), [])
  assert.deepEqual(gear.notes.map(n => n.kind), ['caution'])
})

test('射程和鞋子限制区分英雄特性、形态与任务', () => {
  assert.ok(rules([], [], 86).blocked(3085))
  for (const id of [22, 10, 126]) {
    assert.equal(rules([], [], id).blocked(3085), false)
    assert.ok(rules([], [1134], id).blocked(3085))
  }
  assert.equal(rules([], [], 69).blocked(3020), false)
  for (const id of [1001, 3006, 3008, 3009, 3020, 3047, 3111, 3158]) assert.ok(rules([], [1343]).blocked(id))
})

test('提莫、图奇、赛娜和妮蔻可以离开潜行触发暗影疾奔，普通位移要求仍保持', () => {
  for (const id of [17, 29, 235, 518]) {
    const hero = heroPlan(id)
    assert.ok(affinity(1073, hero, id, []).fit)
    assert.equal(affinity(1019, hero, id, []).kind, 'caution')
  }
})

test('禁用大招时跳过依赖大招的装备，仍可识别已购装备并解释冲突', () => {
  for (const id of [2512, 3050, 3073, 3118, 6696]) {
    const gear = rules([], [1004])
    assert.equal(gear.blocked(id), false)
    assert.equal(gear.shouldSkip(id), true)
    assert.equal(rules().shouldSkip(id), false)
    assert.ok(rules([id], [1004]).notes.some(n => n.kind === 'conflict'))
  }
  assert.equal(rules([], [1004]).shouldSkip(3089), false)
})

test('明确的不利条件优先于一般增益，保留可购买性和装备提示', () => {
  for (const [id, bonus, drawback] of [[3083, 1181, 1346], [3084, 1181, 3063], [2522, 1056, 1311]]) {
    assert.ok(rules([], [bonus]).adjust(id).score > 0)
    const gear = rules([], [bonus, drawback])
    assert.ok(gear.adjust(id).score < 0)
    assert.equal(gear.blocked(id), false)
    assert.equal(gear.shouldSkip(id), false)
    assert.ok(rules([id], [drawback]).notes.some(n => n.kind === 'caution'))
  }
  assert.ok(rules([], [1181], 555).adjust(3084).score < 0)
  assert.ok(rules([], [], 86).adjust(3003).score < 0)
  assert.ok(rules([], [3059], 86).adjust(3003).score > 0)
})

test('旧赛季叠加强化只对相应旧版装备放宽重复购买', () => {
  for (const [rune, oldId, currentId] of [
    [7002, 773071, 3071], [7011, 773027, 6657], [7008, 771054, 1054], [7008, 771055, 1055], [7008, 771056, 1056]
  ]) {
    assert.ok(rules([oldId]).blocked(oldId))
    assert.equal(rules([oldId], [rune]).blocked(oldId), false)
    assert.ok(rules([currentId], [rune]).blocked(currentId))
  }
})
