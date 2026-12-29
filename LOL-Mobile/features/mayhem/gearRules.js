import { item } from './catalog.js'

// 海克斯使用部分独立物品编号。统计中的泪系成品也要换成商店里能买到的前身。
const aram = { 3430: 123430, 4011: 124011, 6697: 126697, 223084: 3084 }
const evolved = { 2530: 2526, 3040: 3003, 3042: 3004, 3121: 3119 }
export const buyId = id => evolved[id] || aram[id] || id

const quests = [
  { rune: 1156, result: 228002, needs: [3089, 3157] },
  { rune: 1361, result: 223069, needs: [3068, 6664] },
  { rune: 2141, result: 226668, needs: [3748, 3074, 6698] }
]
const spellblades = [3078, 3100, 3508, 6662, 2510]
const immolate = [3068, 6664]
const hydras = [3748, 3074, 6698, 6631]
const shoes = [1001, 1111, 2422, 3006, 3008, 3009, 3020, 3047, 3111, 3117, 3158]
const ultGear = [2512, 3050, 3073, 3118, 6696]
const attackEffects = [3091, 3115, 3124, 3153, 3302, 3748, 6672]
const mana = [2503, 2522, 2526, 3003, 3004, 3110, 3118, 3119, 6655, 6657]
const ap = [2503, 2510, 2522, 3003, 3089, 3100, 3115, 3118, 3135, 3137, 3157, 4633, 4645, 4646, 6653, 6655, 6657]
const durable = [2502, 2504, 2525, 3053, 3065, 3068, 3075, 3083, 3084, 3110, 3119, 3143, 4401, 6662, 6664, 6665]
const crit = [2512, 2523, 3031, 3032, 3033, 3036, 3039, 3046, 3085, 3094, 3095, 3508, 6673, 6675, 6676, 123430]
const onAttack = [1029, 1225, 2010, 2148, 3086]
const intersects = (ids, values) => ids.some(id => values.includes(id))

// 数组为升级或任务直接点名的可购买目标。装备和强化的编号空间独立。
export const upgrades = {
  1152: [3084], 1318: [3157], 1319: immolate, 1320: [6676], 1336: [3031],
  1379: [124011], 1996: spellblades, 2140: [3074], 2143: [6610], 2157: [6333], 3150: [4646],
  ...Object.fromEntries(quests.map(q => [q.rune, q.needs]))
}

// 16.24 的同组限购。原料不应阻断自己的合成路线。界弓同时占用物穿、法穿两组。
// https://wiki.leagueoflegends.com/en-us/Item_group
const groups = [
  shoes, [3155, 3156, 3053, 6673, 2525, 3003, 3040], [3003, 3004, 3119, 2526, 3070],
  [3035, 3033, 3036, 3071, 3302, 6694], [4630, 3135, 3137, 3302, 8010],
  [3057, ...spellblades], [4632, 3102, 3814], [3077, ...hydras], [6660, ...immolate],
  [2051, 3112, 3177, 3184], [1054, 1055, 1056, 1086, 1120],
  [2420, 2421, 3157], [3140, 3139], [4003, 4004], [3803, 6657]
]
const byGroup = new Map()
for (const group of groups) {
  for (const id of group) byGroup.set(id, [...(byGroup.get(id) || []), group])
}
const unavailable = new Set([
  1111, 2001, 2007, 2010, 2151, 2152, 220008, 2421, 2422, 3002, 3011, 3117,
  4635, 4636, 4637, 6693, 6701, 8001, ...Object.keys(evolved).map(Number), ...quests.map(q => q.result)
])
const material = id => id === 2421 ? 2420 : id === 2422 ? 1001 : id
// 旧赛季的物品编号不能映射到现行同名装备。仅在电脑明确报告旧物品时启用相关分支。
const repeatable = { 773071: 7002, 773027: 7011, 771054: 7008, 771055: 7008, 771056: 7008 }

// 只调整相对顺序，不把属性转换或触发条件误作商店禁购。
// 每组为「任一强化、适配装备、额外优先级、简短理由」。
const effects = [
  [[1002], [2065, 2522, 3107, 3139, 3146, 3152, 3157, 3190, 3222, 6631], 3, '装备急速缩短主动冷却'],
  [[1004], ultGear, -9, '大招已禁用，终极相关效果难触发'],
  [[1015, 1138, 2132, 3131], [3065, 3072, 3074, 3153, 6610], 2, '利用自身回复能力续航'],
  [[1026, 1081, 1195], [3009, 3046, 3094, 3142, 4629, 4646], 3, '移速有助于拉开身位'],
  [onAttack, attackEffects, 4, '增加可施加的攻击特效'],
  [[1030, 1097, 1129, 1180, 1390], [3089, 3115, 4645], 3, '利用较高法强放大强化收益'],
  [[1037, 1076, 1095, 1141, 2004, 2104, 2108, 3163], [3107, 6617, 6620, 124011], 3, '补充对队友的治疗或护盾'],
  [[1044], [3116, 6662], 3, '提供持续可用的减速手段'],
  [[1045, 1092, 1406, 2102, 2128], [2503, 6653, 3068, 6664], 4, '补充持续灼烧来源'],
  [[1047, 1048, 1077, 1092, 1118, 2010, 3123], [3031, 123430], 3, '延续暴击相关收益'],
  [[1056, 1311, 2016, 3051], mana, 3, '用法力储备支持强化'],
  [[1054, 1129, 2009], [2510, 3087, 3115, 3124], 4, '兼顾法强和普攻频率'],
  [[1064, 1344, 1353, 1375, 2102], [3065, 3084, 3083], 2, '用生命装提升前排承伤能力'],
  [[1071, 1115, 1170, 3052], [2523, 3094], 3, '适合保持距离普攻'],
  [[1088, 1349, 1413, 2134, 3055, 3118], ultGear, 2, '围绕终极技能安排装备'],
  [[1098, 3060], [2503, 3003, 3071, 3110, 3158, 3508, 4628, 4629], 3, '利用技能急速的额外收益'],
  [[1134], [2523, 3094], -5, '近战形态不易保持远距离输出'],
  [[1181, 2102], [3083, 3084, 3748], 4, '最大生命值提升附加伤害'],
  [[1205], [3089, 3146, 3124], 3, '攻击力转法强，侧重法强收益'],
  [[1206], [3072, 3146, 3124], 3, '法强转攻击力，侧重攻击收益'],
  [[1206], [3089, 3100], -4, '法强已转化，核对实际法强收益'],
  [[1311], [2522], -4, '两种额外耗蓝效果都需要法力储备'],
  [[1314], [2504, 3003, 3053, 3072, 3119, 3156, 3190, 6673, 6692], 2, '装备护盾有助于触发适应之力'],
  [[1324], [2524, 3050, 3190, 6665], 4, '额外双抗也能提供治疗和护盾强度'],
  [[1346], [3083], -8, '生命回复被禁用，狂徒续航受限'],
  [[1379], [3504, 6616, 6621], 3, '治疗和护盾强度也提升花晓之剑的攻速'],
  [[2018], [3006, 3046, 3085, 3124, 3153, 6672], -4, '攻速转为急速，不能按原普攻频率估算'],
  [[2127], [2503, 3068, 3115, 3153, 4646, 6653, 6655, 6664], 3, '装备额外伤害受益于大师铸就'],
  [[3018], [3031, 3032, 3046], 3, '攻速部分转化为暴伤，适合暴击路线'],
  [[3048, 3049, 3078], spellblades, 4, '施法后接普攻可同时利用咒刃'],
  [[3049, 3265], [3068, 3075, 3110, 3143, 6662], 3, '提高额外护甲收益'],
  [[3058], attackEffects, 3, '攻击力转为攻速，补攻击特效'],
  [[3059], [2503, 3003, 6655, 6657], 3, '装备法力转为法强'],
  [[3063], [2501, 3039, 3083, 3084, 4633], -6, '额外生命转为穿甲，生命加成收益受限'],
  [[3094], [3116, 3152, 4633, 6653, 6657], 3, '额外生命值可再提供法强'],
  [[3264], [2504, 3065, 3091, 3156, 4401, 6664, 8020], 3, '提高额外魔抗收益']
]

export function gearRules({ championId, taken = [], held = [], traits = [] }) {
  const has = id => taken.includes(id)
  const trait = name => traits.includes(name)
  const owned = held.map(id => aram[id] || id)
  const beforeEvolution = new Set(owned.map(id => evolved[id]).filter(Boolean))
  const combined = quests.filter(q => owned.includes(q.result))
  const occupied = [...new Set([...held, ...owned.map(buyId), ...combined.flatMap(q => q.needs)])]
  const notes = []
  const note = (kind, id, reason) => notes.push({ kind, ids: [id], reason })
  const names = ids => ids.map(id => item(id)?.name || '#' + id).join('、')
  const melee = has(1134) || (trait('melee') && !trait('transform'))
  const noMana = traits.length > 0 && !trait('mana')
  const pending = rune => has(rune) && !combined.some(q => q.rune === rune)

  for (const q of quests) {
    if (!has(q.rune)) continue
    const missing = q.needs.filter(id => !occupied.includes(id))
    if (q.rune === 2141 && missing.length && owned.includes(6631)) {
      note('caution', 2141, '挺进破坏者不计入三件九头蛇任务，持有时无法购买其余同组装备。')
      continue
    }
    note('synergy', q.rune, !pending(q.rune) ? '已持有' + names([q.result]) + '，无需重购任务材料。'
      : missing.length ? '集齐装备可合成' + names([q.result]) + '，待补' + names(missing) + '。'
        : '任务装备已齐，请核对游戏内合成状态。')
  }
  if (has(1152)) note('synergy', 1152, (occupied.includes(3084) ? '已有心之钢' : '先准备心之钢') + '，任务还需叠到 300 层。')
  if (has(1343)) note('synergy', 1343, '任务提供并更换鞋子，无需额外购买。')
  if (has(1996) && !intersects(occupied, spellblades)) note('synergy', 1996, '耀光可按流派升级，只需选择一件咒刃成装。')
  if (has(3081)) note('caution', 3081, '只有第一件传说装受益，请核对实际购买顺序。')
  if (has(1337)) note('caution', 1337, '传说装只是前提，另需满足敌方传送门条件。')
  if (has(1004) && intersects(owned, ultGear)) note('conflict', 1004, '已购装备依赖大招，禁用后对应效果无法触发。')
  if (has(1134) && owned.includes(3085)) note('conflict', 1134, '变成近战后，飓风的额外弩箭无法按远程方式触发。')
  if (has(1346) && owned.includes(3083)) note('caution', 1346, '生命回复被禁用，狂徒的回复收益受限。')
  if (has(1311) && owned.includes(2522)) note('caution', 1311, '实现器开启期间也额外耗蓝，留意剩余法力。')
  if (has(1318) && owned.includes(228002)) note('synergy', 1318, '升级中娅的凝滞移动也适用于沃格勒特的巫师帽。')
  if (has(3063) && intersects(owned, [3084, 3083, 2501, 4633])) note('caution', 3063, '额外生命转为穿甲，已购装备的生命联动可能减弱。')
  for (const rune of [7002, 7008, 7011]) {
    if (!has(rune)) continue
    if (owned.some(id => repeatable[id] === rune)) note('synergy', rune, '已持有对应旧版装备，可以继续购买叠加。')
    else note('caution', rune, '这项叠加规则使用旧版装备，请核对本局商店。')
  }

  // 只在任务进行时放开明确要求的成品组合。挺进破坏者不属于任务清单。
  const questHydras = upgrades[2141]
  function blocked(id, reserved = occupied) {
    id = aram[id] || id
    if (unavailable.has(id)) return true
    if (reserved.includes(id)) return !has(repeatable[id])
    if (id === 3085 && melee) return true
    // 26.1 更新已移除卡西奥佩娅的禁鞋限制。任务赠鞋时才不用再买。
    // https://www.leagueoflegends.com/en-us/news/game-updates/patch-26-1-notes/
    if (shoes.includes(id) && has(1343)) return true
    if (id === 6631 && pending(2141)) return true
    // 泪系自动进阶后不再占用法力流组。进阶前身仅用于去重，炽天使仍占救主灵刃。
    const parts = item(id)?.parts || []
    return (byGroup.get(id) || []).some(group => group.some(other => {
      if (!reserved.includes(other) || beforeEvolution.has(other) || parts.includes(material(other))) return false
      if (pending(1361) && immolate.includes(id) && immolate.includes(other)) return false
      if (pending(2141) && questHydras.includes(id) && questHydras.includes(other)) return false
      return true
    }))
  }

  const direct = [...new Set(taken.flatMap(id => upgrades[id] || []))]
  function extra(core, pool) {
    const mage = intersects(core, ap)
    const front = intersects(core, durable)
    const add = direct.filter(id => !spellblades.includes(id) && !immolate.includes(id))
    add.push(...owned.filter(id => has(repeatable[id])))
    if (has(1361) || has(1319)) add.push(...immolate)
    if (has(1996) && !intersects(pool, spellblades)) {
      add.push(mage ? trait('attack') ? 2510 : 3100 : front ? 6662 : intersects(core, crit) ? 3508 : 3078)
    }
    if (mage && intersects(taken, [1048, 1092, 1118, 3123])) add.push(123430)
    if (mage && intersects(taken, [1045, 1406, 2128])) add.push(6653)
    if (mage && intersects(taken, onAttack)) add.push(3115)
    if (front && trait('attack') && has(1181)) add.push(3748)
    if (front && trait('mana') && has(1056)) add.push(3119)
    if (has(1324) && (trait('heal') || trait('shield'))) add.push(3190)
    return [...new Set(add)].filter(id => !pool.includes(id) && !blocked(id))
  }

  const adjustments = new Map()
  function adjustGroup(ids, score, reason) {
    for (const id of ids) {
      const previous = adjustments.get(id)
      // 每件装备保留最重要的一条解释，避免重复标签叠加盖过任务或明确的不利条件。
      if (!previous || (score < 0 ? score < previous.score : previous.score > 0 && score > previous.score)) {
        adjustments.set(id, { score, reason })
      }
    }
  }
  for (const [runes, items, score, reason] of effects) {
    if (intersects(taken, runes)) adjustGroup(items, score, reason)
  }
  if (noMana && !has(3059)) adjustGroup([2522, 2526, 3003, 3004, 3119, 6657], -6, '英雄不使用法力，法力收益受限')
  if (championId === 555) adjustGroup([2501, 3039, 3083, 3084, 4633], -6, '派克不能直接累积额外生命值')
  if (trait('noUlt')) adjustGroup(ultGear, -5, '确认英雄的特殊大招机制能触发装备')
  // 仍然能购买，但大招已禁用时，即使没有其他候选也不主动推荐。
  const shouldSkip = id => has(1004) && ultGear.includes(id)
  return { occupied, extra, blocked, shouldSkip, adjust: id => adjustments.get(id) || { score: 0, reason: '' }, notes }
}
