import test from 'node:test'
import assert from 'node:assert/strict'
import { loadMayhem } from './load.mjs'

const { augments, interactions, affinity, explain, effective, usableEffects, heroPlan, plan } = await loadMayhem()
const all = augments.map(a => a.id)
const ultimates = [1011, 1088, 1112, 1194, 1211, 1344, 1349, 1413, 2118, 2134, 3055, 3118]
const conflicts = [...ultimates.map(id => [1004, id]), [1346, 1064]]
const chains = [
  [1030, 1098, 1081], [1030, 1098, 1026], [1047, 2024, 1098],
  [3036, 1056, 2102], [3036, 1056, 1181], [1029, 1036, 1045],
  [1036, 1045, 1406], [1018, 1327, 1324], [1019, 1315, 1314], [1156, 1318, 1002]
]
const kind = (championId, candidate, picked = []) =>
  affinity(candidate, heroPlan(championId), championId, picked).kind
const positive = notes => notes.filter(n => n.kind === 'synergy').map(n => n.ids)

test('全量强化两两双向核对，候选和预览使用相同的规则', t => {
  assert.equal(new Set(all).size, all.length)
  assert.ok(all.length >= 292)
  const counts = { conflict: 0, caution: 0, synergy: 0, none: 0 }
  for (const [i, a] of all.entries()) {
    assert.deepEqual(interactions([a, a]), [])
    for (const b of all.slice(i + 1)) {
      const pair = [a, b]
      const notes = interactions(pair)
      assert.deepEqual(interactions([b, a]), notes, String(pair))
      assert.ok(notes.length <= 1, String(pair))
      const rule = notes[0]
      if (rule) {
        assert.deepEqual(new Set(rule.ids), new Set(pair))
        assert.ok(['conflict', 'caution', 'synergy'].includes(rule.kind))
        assert.ok(rule.reason.trim())
      }
      counts[rule?.kind || 'none']++
      // 未知英雄不附加英雄限制。潘朵拉会重置此前记录，单独验证其先后顺序。
      if (!pair.includes(12317)) {
        assert.deepEqual(explain(pair, heroPlan(0), 0).filter(n => n.ids.length > 1), notes)
        for (const [old, next] of [pair, [b, a]]) {
          assert.equal(kind(0, next, [old]), rule?.kind || kind(0, next), String(pair))
        }
      }
    }
  }
  assert.equal(counts.conflict, conflicts.length)
  t.diagnostic(JSON.stringify(counts))
})

test('所有硬冲突均优先于偏好，加入任一第三项也不会复活禁用效果', () => {
  for (const [blocker, target] of conflicts) {
    assert.deepEqual(interactions([target, blocker]).map(n => [n.kind, ...n.ids]), [['conflict', blocker, target]])
    const ranking = plan({ game: { mayhem: { championId: 99 } }, picked: [blocker],
      cards: [target, 1047], priorities: { [target]: 'prefer' } })
    assert.equal(ranking.offers[0].id, 1047)
    assert.equal(ranking.details[target].kind, 'conflict')
    assert.ok(!ranking.suggestions.includes(target))
    for (const third of all) {
      if ([blocker, target, 12317].includes(third)) continue
      const ids = [target, third, blocker]
      const notes = interactions(ids)
      assert.equal(notes[0].kind, 'conflict', String(ids))
      assert.ok(!positive(notes).flat().includes(target), String(ids))
      assert.ok(!usableEffects(ids).includes(target), String(ids))
    }
  }
  assert.equal(kind(99, 1047, [1004, 1088]), '')
})

test('十组三段联动按六种顺序完整触发，覆盖的双项不重复提示', () => {
  for (const ids of chains) {
    assert.ok(ids.every(id => all.includes(id)))
    for (const last of ids) {
      const [a, b] = ids.filter(id => id !== last)
      for (const pair of [[a, b], [b, a]]) {
        assert.ok(interactions(pair).every(n => n.ids.length < 3))
        assert.deepEqual(positive(interactions([...pair, last])), [ids])
        assert.equal(kind(0, last, pair), 'synergy')
      }
    }
  }
  assert.deepEqual(positive(interactions([1036, 1045, 1406, 1029])), [chains[5], chains[6]])
})

test('区分技能暴击、普攻次数、位移、召唤师槽和任务合成', () => {
  for (const pair of [[1048, 3123], [1051, 1087], [3016, 2010], [1205, 1206], [2018, 3018],
    [3063, 2102], [2118, 1349], [3079, 1329], [1134, 1115], [1195, 1074], [1204, 1152]]) {
    assert.equal(interactions(pair)[0]?.kind, 'caution', String(pair))
  }
  for (const pair of [[1047, 1080], [2010, 1058], [1045, 1406], [1319, 1361], [2140, 2141],
    [1392, 2080], [1092, 2102], [1015, 1077], [1326, 1073], [1401, 1018]]) {
    assert.equal(interactions(pair)[0]?.kind, 'synergy', String(pair))
  }
  for (const pair of [[1034, 1314], [1301, 1314], [1004, 1421], [1346, 1141], [1044, 1018]]) {
    assert.deepEqual(interactions(pair), [], String(pair))
  }
})

test('属性转换或生命回复被禁用后，去掉失效的联动，保留其他收益', () => {
  assert.deepEqual(positive(interactions([1346, 1060, 1015, 1077])), [[1015, 1077]])
  assert.deepEqual(positive(interactions([1346, 1060, 1311])), [[1060, 1311]])
  assert.deepEqual(positive(interactions([1206, 1030, 1098, 1026])), [[1098, 1026]])
  assert.deepEqual(positive(interactions([1206, 1097, 1129])), [[1097, 1206]])
  assert.deepEqual(positive(interactions([3063, 1013, 2102])), [[3063, 1013]])
  assert.ok(!positive(interactions([3063, 3036, 1056, 1181])).flat().includes(1181))
  assert.deepEqual(positive(interactions([2018, 1022, 1051])), [[1022, 2018]])
  assert.deepEqual(positive(interactions([2018, 3018, 1022])), [])
})

test('无蓝、无伤害大招、变形和近战英雄不获得不成立的正向推荐', () => {
  for (const id of [1056, 1311, 2016, 3051]) {
    assert.equal(kind(36, id), 'caution')
    assert.notEqual(kind(13, id), 'caution')
    assert.deepEqual(usableEffects([id], heroPlan(36), 36), [])
  }
  assert.equal(kind(36, 2102, [3036, 1056]), '')
  assert.deepEqual(positive(explain([3036, 1056, 2102], heroPlan(36), 36)), [])
  assert.equal(kind(13, 2102, [3036, 1056]), 'synergy')
  assert.equal(kind(16, 1088, [1194]), '')
  assert.equal(kind(99, 1088, [1194]), 'synergy')
  assert.equal(kind(36, 1134), 'caution')
  assert.notEqual(kind(10, 1134), 'caution')
  for (const id of ultimates) {
    assert.equal(kind(77, id), 'caution')
    assert.equal(kind(126, id), 'caution')
  }
})

test('可用的外来效果能补齐触发条件，无法代替指定英雄技能或通过无效效果自触发', () => {
  assert.equal(kind(36, 1018, [1004, 1413]), 'caution')
  assert.equal(kind(36, 1018, [1004, 1413, 1329]), 'synergy')
  assert.equal(kind(36, 2077, [1329]), 'caution')
  assert.equal(kind(36, 2078, [1329]), 'caution')
  assert.equal(kind(36, 1073, [1326]), 'synergy')
  assert.equal(kind(36, 1315, [1331]), 'caution')
  assert.equal(kind(36, 1315, [2064]), 'synergy')
  assert.equal(kind(36, 1019, [2064]), 'caution')
  assert.equal(kind(36, 2097, [3079]), 'caution')
  assert.equal(kind(36, 2097, [2064]), 'synergy')
  assert.deepEqual(positive(explain([1019, 1315, 1314, 2064], heroPlan(36), 36)),
    [[1314, 1315], [2064, 1315]])
  assert.equal(kind(36, 2108, [2104]), 'caution')
  assert.equal(kind(36, 2108, [1331, 2104]), 'synergy')
  assert.equal(kind(36, 3025, [1339, 2104]), 'synergy')
  assert.equal(kind(36, 3149, [1420]), 'caution')
  assert.equal(kind(36, 2108, [1420]), 'synergy')
  assert.equal(kind(36, 1214), 'caution')
  assert.notEqual(kind(55, 1214), 'caution')
  assert.equal(kind(36, 1104), 'caution')
  assert.equal(kind(36, 1104, [2031]), 'synergy')
  assert.notEqual(kind(1, 1104), 'caution')
  assert.equal(kind(36, 1204), 'caution')
  assert.notEqual(kind(45, 1204), 'caution')
})

test('重施指定技能只扩散原生治疗或护盾，不扩散其他强化提供的效果', () => {
  assert.deepEqual(positive(explain([1331, 3149, 3025], heroPlan(16), 16)), [[1331, 3025]])
  assert.deepEqual(positive(explain([1339, 3149, 2108], heroPlan(117), 117)), [[1339, 2108]])
  assert.equal(kind(16, 2108, [3149]), 'synergy')
  assert.equal(kind(117, 3025, [3149]), 'synergy')
})

test('潘朵拉只保留最后一次重抽后的实际结果，随机卡和未知旧编号安全降级', () => {
  const history = [1004, 12317, 1346, 12317, 1237, 1238, 1243, 1088]
  assert.deepEqual(effective(history), [1088])
  assert.equal(kind(99, 1064, history), '')
  assert.equal(kind(99, 1194, history), 'synergy')
  assert.equal(kind(99, 12317, [1004, 1088]), 'caution')
  assert.ok(explain(history, heroPlan(99), 99).every(n => n.kind === 'caution'))
  assert.equal(kind(0, 999999, [1011]), '')
  assert.deepEqual(interactions([999999, 1036, 1045]), interactions([1036, 1045]))
})
