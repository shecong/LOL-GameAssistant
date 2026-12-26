import { positions as queueRoles } from './queues.js'

// 本机编辑器收录 Data Dragon 16.24.1 的三套符文系。每系的第一行是基石。
export const styles = [
  { id: 8100, name: '主宰', color: '#ff8392', rows: [
    [8112, 8128, 9923], [8126, 8139, 8143], [8137, 8140, 8141], [8135, 8105, 8106]
  ] },
  { id: 8200, name: '巫术', color: '#b6acff', rows: [
    [8214, 8229, 8230, 8992], [8224, 8226, 8275], [8210, 8234, 8233], [8237, 8232, 8236]
  ] },
  { id: 8300, name: '启迪', color: '#77d8ff', rows: [
    [8351, 8360, 8369], [8306, 8304, 8321], [8313, 8352, 8345], [8347, 8410, 8316]
  ] }
]
export const runeStyle = id => styles.find(style => style.id === id)
export const runeNames = {
  8112: '电刑', 8128: '黑暗收割', 9923: '丛刃',
  8126: '恶意中伤', 8139: '血之滋味', 8143: '猛然冲击',
  8137: '第六感', 8140: '可怖纪念品', 8141: '深入守卫',
  8135: '寻宝猎人', 8105: '无情猎手', 8106: '终极猎人',
  8214: '召唤：艾黎', 8229: '奥术彗星', 8230: '风暴掠袭者的狂涌', 8992: '冥火之触',
  8224: '公理秘术', 8226: '法力流系带', 8275: '灵光披风',
  8210: '超然', 8234: '迅捷', 8233: '绝对专注',
  8237: '焦灼', 8232: '水上行走', 8236: '风暴聚集',
  8351: '冰川增幅', 8360: '启封的秘籍', 8369: '先攻',
  8306: '海克斯科技闪现罗网', 8304: '神奇之鞋', 8321: '返现',
  8313: '三重补药', 8352: '时间扭曲补药', 8345: '饼干配送',
  8347: '星界洞悉', 8410: '行近速率', 8316: '多面手'
}
export const shardRows = [[5008, 5005, 5007], [5008, 5010, 5001], [5011, 5013, 5001]]
export const shardNames = {
  5008: '适应之力', 5005: '攻击速度', 5007: '技能急速', 5010: '移动速度',
  5001: '成长生命值', 5011: '生命值', 5013: '韧性与减速抗性'
}
export const spellNames = { 4: '闪现', 14: '引燃', 12: '传送', 21: '屏障', 11: '惩戒' }
export const itemNames = {
  6655: '卢登的回声', 3118: '残疫', 3020: '法师之靴', 3111: '水银之靴',
  4645: '影焰', 3157: '中娅沙漏', 3089: '灭世者的死亡之帽', 3135: '虚空之杖'
}
export const positions = queueRoles.map(role => role.name)
export const itemOptions = index => index === 0 ? [6655, 3118] : index === 1 ? [3020, 3111] : [4645, 3157, 3089, 3135]
export const spellOptions = position => position === '打野' ? [4, 11] : [4, 14, 12, 21]

const examples = [
  { id: 'burst', name: '电刑爆发', primary: 8100, secondary: 8200,
    runes: [8112, 8139, 8137, 8106, 8226, 8210], shards: [5005, 5008, 5001],
    spells: [4, 14], items: [6655, 3020, 4645, 3089, 3157, 3135] },
  { id: 'poke', name: '彗星消耗', primary: 8200, secondary: 8300,
    runes: [8229, 8226, 8210, 8237, 8345, 8347], shards: [5008, 5008, 5011],
    spells: [4, 12], items: [3118, 3020, 3157, 4645, 3135, 3089] },
  { id: 'control', name: '冰川控制', primary: 8300, secondary: 8100,
    runes: [8351, 8304, 8345, 8347, 8126, 8106], shards: [5007, 5010, 5001],
    spells: [4, 21], items: [3118, 3111, 3157, 3135, 3089, 4645] }
]

export function examplesFor(position) {
  return examples.map(example => ({
    ...example, hero: 'Ahri', position,
    spells: position === '打野' ? [4, 11] : example.spells
  }))
}

export function copyPlan(plan) {
  const { id, name, hero, position, primary, secondary, runes, shards, spells, items } = plan
  return { id, name, hero, position, primary, secondary,
    runes: [...runes], shards: [...shards], spells: [...spells], items: [...items] }
}

// 副系不允许选基石或同一行的两个符文。编辑与读档共用相同的槽位限制。
export function perkOptions(plan, index) {
  if (index < 4) return runeStyle(plan.primary).rows[index]
  const other = plan.runes[index === 4 ? 5 : 4]
  return runeStyle(plan.secondary).rows.slice(1).filter(row => !row.includes(other)).flat()
}

export function isValidPlan(plan) {
  if (plan?.hero !== 'Ahri' || !positions.includes(plan.position) ||
      !runeStyle(plan.primary) || !runeStyle(plan.secondary) || plan.primary === plan.secondary) return false
  const slots = (list, size, options) => Array.isArray(list) && list.length === size &&
    Array.from(list).every((id, index) => options(index).includes(id))
  return slots(plan.runes, 6, index => perkOptions(plan, index)) &&
    slots(plan.shards, 3, index => shardRows[index]) &&
    slots(plan.spells, 2, () => spellOptions(plan.position)) && plan.spells[0] !== plan.spells[1] &&
    slots(plan.items, 6, itemOptions) && new Set(plan.items).size === 6
}

export function differences(before, after) {
  const labels = [
    ['主系', plan => runeStyle(plan.primary).name],
    ['副系', plan => runeStyle(plan.secondary).name],
    ...['基石', '主系一', '主系二', '主系三', '副系一', '副系二'].map((name, i) =>
      [name, plan => runeNames[plan.runes[i]]]),
    ...['进攻', '灵活', '防御'].map((name, i) => [name, plan => shardNames[plan.shards[i]]]),
    ...['技能 D', '技能 F'].map((name, i) => [name, plan => spellNames[plan.spells[i]]]),
    ...after.items.map((_, i) => ['装备 ' + (i + 1), plan => itemNames[plan.items[i]]])
  ]
  return labels.map(([label, read]) => ({ label, from: read(before), to: read(after) }))
    .filter(change => change.from !== change.to)
}
