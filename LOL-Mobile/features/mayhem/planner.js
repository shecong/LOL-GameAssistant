import { augment, augments, item } from './catalog.js'
import { heroPlan } from './heroes.js'
import { buyId, gearRules, upgrades } from './gearRules.js'
import { affinity, effective, explain, usableEffects } from './affinity.js'

const labels = {
  auto: '随对局', hit: '攻击特效', kite: '走位拉扯', front: '对抗前排', crit: '暴击普攻',
  spell: '法术爆发', burn: '持续灼烧', pierce: '穿甲消耗', fight: '战士续航', tank: '前排承伤', heal: '治疗护盾'
}
export const styles = Object.entries(labels).map(([id, label]) => ({ id, label }))
const unique = ids => [...new Set(ids)]
const shared = (a, b) => a.some(x => b.includes(x))

// 同一行左右分别是强化和装备 ID。只标记明确的玩法关联，不用名称中的关键词猜效果。
const links = {
  hit: [[1022, 1029, 1036, 1051, 1054, 1058, 1074, 1079, 1087, 1129, 1181, 1225, 2010, 2016, 2126, 2148, 3016, 3052, 3058, 3085, 3131],
    [1042, 1043, 2510, 3006, 3085, 3091, 3115, 3124, 3153, 3302, 3748, 6672]],
  kite: [[1026, 1071, 1073, 1081, 1098, 1115, 1170, 1195, 1305, 1322, 1373, 2026, 2096, 2125, 3052],
    [2065, 3009, 3046, 3086, 3094, 3116, 3142, 4629, 6672]],
  front: [[1028, 1084, 1133, 1195, 2083], [3033, 3035, 3036, 3071, 3135, 3137, 3153, 3302, 6653, 6694, 8010]],
  crit: [[1047, 1048, 1077, 1080, 1092, 1118, 1328, 1336, 1356, 1415, 2009, 2010, 2024, 3018, 3123],
    [1018, 2512, 2523, 3031, 3032, 3033, 3036, 3039, 3046, 3085, 3086, 3094, 3095, 3508, 6673, 6675, 6676, 123430]],
  spell: [[1030, 1048, 1054, 1097, 1113, 1129, 1133, 1156, 1180, 1205, 1318, 1390, 2009, 2087, 3036, 3059, 3094, 3123, 3150],
    [1026, 1052, 1058, 3003, 3089, 3100, 3115, 3118, 3135, 3145, 3152, 3157, 3802, 4628, 4645, 4646, 6655]],
  burn: [[1036, 1045, 1092, 1319, 1361, 1406, 2102, 2128], [2503, 2508, 3068, 6653, 6660, 6664]],
  pierce: [[1007, 1084, 1206, 2083, 3063, 7006], [2020, 3134, 3142, 3179, 3814, 6676, 6694, 6695, 6696, 6698, 126697]],
  fight: [[1001, 1007, 1020, 1063, 1079, 1138, 1181, 1346, 2140, 2141, 2143, 2157, 3063, 3131, 3134],
    [2021, 2501, 3053, 3071, 3074, 3078, 3156, 3161, 3748, 6333, 6610, 6631, 6692]],
  tank: [[1001, 1013, 1018, 1020, 1041, 1056, 1064, 1149, 1152, 1181, 1319, 1327, 1353, 1361, 1375, 2102, 2139, 3049, 3262, 3263, 3264, 3265],
    [1011, 1028, 1031, 1057, 2502, 2504, 3065, 3068, 3075, 3083, 3084, 3110, 3119, 3143, 3742, 4401, 6660, 6662, 6664, 6665, 8020]],
  heal: [[1005, 1037, 1076, 1095, 1118, 1141, 1324, 1331, 1379, 1420, 2004, 2104, 2108, 2133, 2144, 3025, 3149, 3163],
    [2065, 3107, 3114, 3190, 3222, 3504, 6616, 6617, 6620, 6621, 124011]]
}

const tagsFor = (ids, side) => Object.keys(links).filter(k => shared(links[k][side], ids))
const forGear = ids => tagsFor(ids, 1)
const forRunes = ids => tagsFor(ids, 0)
const runeTags = new Map(augments.map(a => [a.id, forRunes([a.id])]))

// 按配方逐层抵扣，背包中的每个散件在一次合成中至多计入一次。
function price(id, held) {
  const available = held.map(id => id === 2421 ? 2420 : id === 2422 ? 1001 : id)
  const used = []
  function credit(part) {
    const index = available.indexOf(part)
    const data = item(part)
    if (!data) return 0
    if (index < 0) return data.parts.reduce((sum, p) => sum + credit(p), 0)
    used.push(part)
    available.splice(index, 1)
    return data.gold
  }
  const data = item(id)
  const saved = data ? data.parts.reduce((sum, p) => sum + credit(p), 0) : 0
  return { used, saved, cost: data ? data.gold - saved : null }
}


// 同一套排序用于预选、搜索、OCR 卡位。效果冲突、玩家忽略优先于其它加分，
// 真实出现的候选始终保留。缺少依据时同等候选沿用卡位顺序。
function rankAugments({ cards, picked, priorities, style, held, routes, common, name, hero, championId }) {
  const equipment = forGear(held)
  const direction = forGear(routes.slice(0, 2).flatMap(r => r.core))
  const chosen = forRunes(usableEffects(picked, hero))
  const rank = id => {
    const relation = affinity(id, hero, championId, picked)
    const risk = held.length && [1004, 1134, 1311, 1346, 2141, 3063].includes(id)
      ? gearRules({ championId, held, taken: [id], traits: hero.traits }).notes.find(n => n.kind !== 'synergy')
      : null
    const evaluation = risk && relation.kind !== 'conflict' ? risk : relation
    const { fit } = relation
    const pref = priorities[id]
    const flags = runeTags.get(id) || []
    const target = held.find(x => upgrades[id]?.includes(buyId(x)))
    const kind = evaluation.kind || (target ? 'synergy' : '')
    const matching = flags.includes(style)
    const same = flags.find(k => equipment.includes(k))
    const pair = flags.find(k => chosen.includes(k))
    const synergistic = kind === 'synergy'
    const favorite = hero.favorites.indexOf(id)
    const sample = common.indexOf(id)
    const reason = evaluation.reason || (target ? '可利用已有的' + (name(target) || '装备 #' + target)
      : matching ? '符合' + labels[style] + '偏好'
        : favorite >= 0 ? fit || '适合该英雄的常用玩法'
          : same ? '延续当前' + labels[same] + '路线'
            : pair ? '与已选强化同属' + labels[pair]
              : fit || (sample >= 0 ? '该英雄常见强化' : shared(direction, flags) ? '符合英雄出装方向' : '请结合技能效果判断'))
    const priority = { prefer: '优先', backup: '备选', ignore: '忽略' }[pref]
    const safe = kind !== 'conflict' && pref !== 'ignore'
    const order = [safe, kind !== 'conflict', kind !== 'caution', pref === 'prefer', pref === 'backup',
      synergistic, !!target, matching, favorite >= 0, !!same, !!pair, sample >= 0,
      shared(direction, flags), !!fit, -favorite, -sample]
    // 指定技能的适用英雄由游戏决定。仅凭流派标签不推断该英雄能抽到哪张专属卡。
    const needsSkill = augment(id).description.includes('指定技能')
    const suggest = safe && kind !== 'caution' && (priority || sample >= 0 || (id < 7000 && (!needsSkill || favorite >= 0) &&
      (favorite >= 0 || synergistic || target || matching || same || pair || shared(direction, flags))))
    return { id, kind, reason: (priority ? priority + ' · ' : '') + reason, order, suggest }
  }
  const compare = (a, b) => {
    for (let i = 0; i < a.order.length; i++) if (a.order[i] !== b.order[i]) return b.order[i] - a.order[i]
    return 0
  }
  const details = Object.fromEntries(augments.map(a => [a.id, rank(a.id)]))
  const offers = cards.map((id, i) => ({ ...(details[id] || rank(id)), position: i + 1 }))
    .filter(o => !picked.includes(o.id)).sort((a, b) => Number(!a.id) - Number(!b.id) || compare(a, b))
    .map(({ id, position, reason, kind }) => ({ id, position, reason, kind }))
  const byTier = [0, 0, 0]
  const suggestions = Object.values(details).filter(a => a.suggest && !picked.includes(a.id)).sort(compare)
    .filter(a => ++byTier[augment(a.id).rarity] <= 4).map(a => a.id)
  return { offers, suggestions, details }
}

function enemyPressure(players) {
  const worn = (players || []).filter(p => !p.ally).flatMap(p => p.itemIds || [])
  const threats = []
  // 只用对方已展示的装备，不能由此断定敌方实际属性或技能加点。
  if (worn.some(i => [3068, 3075, 3110, 3143, 6665].includes(i))) {
    threats.push({ ids: [3033, 3036, 3071, 3302, 6694], reason: '对面有护甲装，可补物穿' })
  }
  if (worn.some(i => [2504, 3065, 4401, 6664, 6665].includes(i))) {
    threats.push({ ids: [3135, 3137, 3302, 8010], reason: '对面有魔抗装，可补法穿' })
  }
  if (worn.some(i => [3083, 3084, 223084].includes(i))) {
    threats.push({ ids: [3153, 6653], reason: '对面有高生命装，可补百分比伤害' })
  }
  return threats
}

function buildRoutes({ game, routes, held, style, taken, name, gear }) {
  const mayhem = game.mayhem
  const occupied = gear.occupied
  const newest = taken[taken.length - 1]
  const equipped = forGear(held)
  const pressure = enemyPressure(game.players)
  const matched = taken.slice().reverse().map(id => ({ id, tags: runeTags.get(id) || [] }))
  const builds = []
  for (const route of routes) {
    // 禁用大招后，短路线不能再用大招装补位，也不能沿用原先的“大招爆发”标题。
    const core = route.core.filter(id => !gear.shouldSkip(id))
    const pool = unique([...core, ...route.optional])
    const profile = forGear(core)
    const candidates = unique([...pool, ...gear.extra(core, pool)]).filter(id => !gear.shouldSkip(id) && name(id))
      .map((id, index) => {
        const tags = forGear([id])
        const recipe = price(id, held)
        const special = matched.find(a => upgrades[a.id]?.includes(id))
        const synergy = matched.find(a => shared(a.tags, tags))
        const threat = pressure.find(p => p.ids.includes(id))
        const focus = tags.includes(style)
        const relevant = special || synergy
        const adjustment = gear.adjust(id)
        const reason = special && adjustment.score >= 0 ? '搭配' + augment(special.id).name : adjustment.reason || (
          threat ? threat.reason
            : synergy ? augment(synergy.id).name + '契合' + labels[tags.find(k => synergy.tags.includes(k))]
              : focus ? '符合' + labels[style] + '偏好'
                : route.local ? '按英雄基础玩法规划' : '参考该英雄常用出装顺序')
        // 核心顺序为基线。任务、已有配件、强化和玩家偏好可将后续装备提前。
        let rank = core.includes(id) ? 4 - index : 0
        rank += adjustment.score
        if (special) rank += 12
        if (synergy) rank += synergy.id === newest ? 5 : 2
        if (focus) rank += 5
        if (threat) rank += 3
        if (recipe.saved) rank += recipe.saved >= 700 ? 3 : 1
        if (recipe.cost && game.gold >= recipe.cost && recipe.saved) rank++
        return { id, rank, recipe, reason, relevant }
      }).sort((a, b) => b.rank - a.rank)
    const items = []
    const reserved = occupied.slice()
    let first
    for (const candidate of candidates) {
      const id = candidate.id
      if (gear.blocked(id, reserved)) continue
      if (!first) first = candidate
      items.push({ id, name: name(id) })
      reserved.push(id)
      if (items.length === 3) break
    }
    if (!first) continue
    const { used, cost } = first.recipe
    let reason = first.reason
    if (game.phase === 'draft' && route.starter?.length && route.starter.every(id => name(id) && !gear.shouldSkip(id))) {
      reason += '，可从' + unique(route.starter).map(name).join('、') + '起步'
    } else if (game.phase === 'playing') {
      if (!mayhem.items) reason += '，等待装备同步'
      else {
        if (used.length) reason += '，可用' + name(used[0]) + '合成'
        if (cost && Number.isFinite(game.gold)) {
          reason += game.gold >= cost ? '，按参考价金币已够' : '，约差 ' + (cost - game.gold) + ' 金'
        }
      }
    }
    const direction = profile.includes(style) ? style : profile.find(k => first.relevant?.tags.includes(k)) ||
      profile.find(k => core.filter(id => links[k][1].includes(id)).length >= 2)
    const title = (core.length === route.core.length && route.title) || ('英雄路线' + (direction ? ' · ' + labels[direction] : ''))
    const rank = first.rank + core.filter(id => occupied.includes(id)).length * 5 +
      (profile.includes(style) ? 4 : 0) + (shared(equipped, profile) ? 2 : 0) +
      matched.filter(a => shared(a.tags, profile)).length * 2 + (route.local ? 0 : 3)
    builds.push({ title, items, reason, rank })
  }
  // 尽量展示不同的下一件。两套方案共享首件时仍可比较后续分支。
  builds.sort((a, b) => b.rank - a.rank)
  if (!builds.length) return []
  const best = builds[0]
  const alternative = builds.find(b => b.items[0].id !== best.items[0].id) ||
    builds.find(b => b.items.some((x, i) => best.items[i] && x.id !== best.items[i].id))
  return [best, alternative].filter(Boolean).map(({ title, items, reason }) => ({ title, items, reason }))
}

// 只缓存当前面板的一次候选排序。时钟、比分和金币的更新不需要遍历整张强化表。
export function createRanker() {
  let key, result
  return input => {
    const { championId, priorities, style, cards, picked, held, routes, common, name } = input
    const next = JSON.stringify([championId, priorities, style, cards, picked, held, held.map(name), routes, common])
    if (next !== key) {
      result = rankAugments(input)
      key = next
    }
    return result
  }
}

export function plan({ game, style = 'auto', priorities = {}, picked = [], preview = 0, cards = [],
  ranker = rankAugments }) {
  const state = game?.mayhem
  if (!state) return { offers: [], suggestions: [], builds: [], details: {}, notes: [] }
  const championId = state.championId
  const hero = heroPlan(championId)
  const held = (state.items || []).flatMap(x => Array(Math.min(6, x.count || 1)).fill(x.id))
  const names = new Map([...(state.shop || []), ...(state.items || [])].map(i => [i.id, i.name]))
  const name = id => names.get(id) || item(id)?.name
  const ids = preview && !picked.includes(preview) ? [...picked, preview] : picked
  const taken = usableEffects(ids, hero)
  const gear = gearRules({ championId, held, taken, traits: hero.traits })
  const routes = [...(state.routes || []), ...hero.routes].map(route => ({
    ...route, core: unique(route.core.map(buyId)), optional: unique((route.optional || []).map(buyId))
  }))
  const ranking = ranker({ cards, picked: effective(picked), priorities, style, held, routes,
    common: state.augmentIds || [], name, hero, championId })
  return {
    ...ranking,
    // 随机结果不参与联动，但已记录的卡片仍不可重复选择。
    offers: ranking.offers.filter(card => !picked.includes(card.id)),
    suggestions: ranking.suggestions.filter(id => !picked.includes(id)),
    notes: explain(ids, hero, championId, gear.notes),
    builds: buildRoutes({ game, routes, held, style, taken, name, gear })
  }
}
