import { augment } from './catalog.js'
import { interactions, lockSources } from './interactions.js'

// 小范围、可解释的触发条件。英雄标签描述原生技能，不替玩家推断随机结果或具体强化槽位。
const manaUsers = [1056, 1311, 2016, 3051]
const needs = [
  [[1019, 1027, 1063], ['dash'], '位移可触发', '需要可用的冲刺、闪烁或传送手段'],
  [[1073], ['dash', 'stealth'], '位移或潜行可触发', '需要冲刺、闪烁、传送或离开潜行状态'],
  [[1315], ['dash'], '位移可触发', '需要冲刺或闪烁，单纯传送不够'],
  [[2097], ['dash'], '位移可触发', '需要指定技能能够冲刺'],
  [[2078], ['immobilize'], '需指定技能可击退', '需要指定技能能击退目标，普通减速或定身不够'],
  [[1018, 1136, 1149, 1323, 1327, 1375, 2077], ['immobilize'], '控制可触发', '需要定身或缚地，普通减速不够'],
  [[1141, 2004, 2104, 2133, 3149, 3163], ['heal', 'shield'], '可保护队友', '需要能给队友治疗或护盾'],
  [[2108], ['heal'], '可治疗队友', '依赖对队友的治疗'],
  [[3025], ['shield'], '可给队友套盾', '需要为队友施加护盾'],
  [[1104], ['pet'], '强化召唤物', '先确认有受益的召唤物'],
  [[1204], ['stack'], '加快技能叠层', '需要能永久叠层的技能'],
  [[1214], ['spin'], '强化旋转技能', '需要被判定为旋转的技能'],
  [manaUsers, ['mana'], '利用法力资源', '英雄不使用法力，核对实际触发条件']
]
const byId = new Map(needs.flatMap(([ids, ...rule]) => ids.map(id => [id, rule])))
const ultimate = new Set([1011, 1088, 1112, 1194, 1211, 1344, 1349, 1413, 2118, 2134, 3055, 3118])
const noUltHit = new Set([4, 11, 12, 13, 15, 16, 23, 26, 27, 40, 43, 44, 60, 67, 76, 98, 121, 126, 145, 203, 429, 432])
const random = new Set([1237, 1238, 1243])
const severity = { conflict: 0, caution: 1, synergy: 2 }
const compareNotes = (a, b) => severity[a.kind] - severity[b.kind]

export function effective(ids) {
  // 潘朵拉替换此前的效果。保留原始记录供撤销，不把原强化继续计入装备与联动。
  return ids.slice(ids.lastIndexOf(12317) + 1).filter(id => !random.has(id))
}

function usable(active, notes, hero) {
  const disabled = notes.filter(n => n.kind === 'conflict').map(n => n.ids[1])
  const noMana = hero?.traits?.length && !hero.traits.includes('mana')
  return active.filter(id => !disabled.includes(id) && !(noMana && manaUsers.includes(id)))
}

export function usableEffects(ids, hero) {
  const active = effective(ids)
  return usable(active, interactions(active), hero)
}

// 部分强化可以自己补齐队友治疗、位移或控制等触发来源；指定英雄技能仍需单独判断。
const grants = {
  heal: [1339, 1420, 1424, 3039], shield: [1331, 1420],
  immobilize: lockSources, dash: [1310, 2064, 3079], stealth: [1326],
  pet: [2031, 7001]
}
const nativeOnly = [1019, 2077, 2078, 2133, 3149]
function condition(id, hero, championId, active) {
  const source = trait => hero.traits.includes(trait) || grants[trait]?.some(other => active.includes(other))
  const has = trait => {
    if (nativeOnly.includes(id)) return hero.traits.includes(trait)
    if (trait === 'dash') {
      if (id === 2097) return hero.traits.includes('dash') || active.includes(2064)
      if (id !== 1315 && active.includes(1331)) return true
    }
    // 灵魄炸弹需要先由独立来源充能，不能靠自己的治疗或护盾启动。
    if ((trait === 'heal' || trait === 'shield') && active.includes(2104) && id !== 2104) {
      return source('heal') || source('shield')
    }
    return source(trait)
  }
  const caution = reason => ({ kind: 'caution', ids: [id], reason })
  if (id === 12317) return caution('所有强化将重新随机。按实际结果补录，原有记录仅供撤销。')
  if (random.has(id)) return caution('结果随机，先按实际获得的强化补录，再比较搭配。')
  if (!hero.traits.length) return null
  if (ultimate.has(id) && (has('noUlt') || [60, 76, 126].includes(championId))) {
    return caution('这个英雄的大招机制特殊，需确认能否触发。')
  }
  if (id === 1194 && noUltHit.has(championId)) return caution('需要大招本身造成伤害，普通攻击增益不一定生效。')
  if (id === 1134 && has('melee') && !has('transform')) return caution('英雄本身是近战，未必能获得牺牲射程的收益。')
  const rule = byId.get(id)
  if (rule && !rule[0].some(has)) return caution(rule[2])
  return null
}

export function explain(ids, hero, championId, gearNotes = []) {
  const active = effective(ids)
  const relevant = ids.slice(Math.max(0, ids.lastIndexOf(12317)))
  const notes = interactions(active)
  const available = usable(active, notes, hero)
  const checks = relevant.map(id => condition(id, hero, championId, available)).filter(Boolean)
  let applicable = notes
  if (checks.length && notes.some(n => n.kind === 'synergy')) {
    // 触发条件不满足的强化仍保留提示，重新匹配其余项以免三段联动遮住有效的双项。
    const valid = available.filter(id => !checks.some(n => n.ids.includes(id)))
    const warnings = notes.filter(n => n.kind !== 'synergy')
    applicable = warnings.concat(interactions(valid).filter(n => n.kind === 'synergy'))
  }
  // 一起抱抱只会重施英雄技能，其他强化补上的治疗或护盾不能随之复制。
  if (hero.traits.length && active.includes(3149)) {
    applicable = applicable.filter(n => {
      if (n.kind !== 'synergy' || !n.ids.includes(3149)) return true
      if (n.ids.includes(2108)) return hero.traits.includes('heal')
      if (n.ids.includes(3025) || n.ids.includes(2144)) return hero.traits.includes('shield')
      return true
    })
  }
  return [...applicable, ...gearNotes, ...checks].sort(compareNotes)
}

// 只给本次新增的强化打标签。已有组合的矛盾不能让后续所有候选一起降级。
export function affinity(id, hero, championId, picked) {
  const note = picked.length ? explain([...picked, id], hero, championId).find(n => n.ids.includes(id))
    : condition(id, hero, championId, picked)
  const partners = note?.ids.filter(x => x !== id).map(x => augment(x).name)
  const rule = byId.get(id)
  const fit = rule && rule[0].some(trait => hero.traits.includes(trait)) ? rule[1] : ''
  return {
    kind: note?.kind || '', fit,
    reason: note ? (partners.length ? '与' + partners.join('、') + '搭配时，' : '') + note.reason : ''
  }
}
