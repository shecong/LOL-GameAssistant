// 只接受完整、具名的海克斯扩展。旧服务端缺字段时仍由普通记分板渲染。
export const isAugment = id => Number.isInteger(id) && id >= 1000 && id <= 10000000
const itemId = id => Number.isInteger(id) && id > 0 && id <= 10000000
const list = (values, max, valid) => Array.isArray(values) && values.length <= max && values.every(valid)
const item = v => itemId(v?.id) && typeof v.name === 'string' && v.name.length <= 48 &&
  Number.isInteger(v.count) && v.count > 0 && v.count <= 999
const route = r => list(r?.starter, 5, itemId) && list(r.core, 3, itemId) && list(r.optional, 6, itemId)

function validCards(cards) {
  if (!list(cards, 4, id => id === 0 || isAugment(id)) || cards.length < 3) return false
  const known = cards.filter(Boolean)
  return known.length >= 2 && known.length === new Set(known).size
}

export function hasMayhem(game) {
  const m = game?.mayhem
  if (!m || !['draft', 'playing'].includes(game.phase) || !game.clientOnline ||
      typeof m.matchKey !== 'string' || !/^[a-f0-9]{32}$/.test(m.matchKey) ||
      !(m.championId === 0 || itemId(m.championId))) return false
  const offer = m.offer
  if (offer != null && (game.phase !== 'playing' || !Number.isInteger(offer.remainingSeconds) ||
      offer.remainingSeconds < 1 || offer.remainingSeconds > 15 ||
      !validCards(offer.cards))) return false
  return (m.items == null || list(m.items, 8, item)) && list(m.shop, 36, item) &&
    list(m.routes, 6, route) && list(m.augmentIds, 64, isAugment) &&
    (game.players == null || list(game.players, 16, p => !!p && (p.itemIds == null || list(p.itemIds, 8, itemId))))
}

// 仅保留一局的本机记录。短暂离线、切后台和刷新网页可恢复，解绑或结算清除。
const sessionKey = 'sc.companion.mayhem.round.v1'
let currentRound
const cleanPicks = picks => Array.isArray(picks)
  ? picks.filter(p => isAugment(p?.id) && typeof p.offer === 'string' && p.offer.length <= 40)
    .slice(0, 6).map(({ id, offer }) => ({ id, offer })) : []

// 旧版把重抽前后的选择连续存储。旧选择只作撤销备份，不占用新记录的位置。
function currentPicks(picks) {
  const valid = cleanPicks(picks)
  const box = valid.findIndex(p => p.id === 12317)
  if (box < 0) return valid
  const before = box ? valid.slice(0, box) : cleanPicks(picks.find(p => p?.id === 12317)?.before)
  return [{ ...valid[box], before }, ...valid.slice(box + 1)]
}

export function readRound(match, champion) {
  if (!currentRound) {
    try { currentRound = uni.getStorageSync(sessionKey) } catch { /* 本机存储受限 */ }
  }
  const data = currentRound
  if (!data || data.match !== match || data.champion !== champion || !Array.isArray(data.picks) ||
      !Number.isFinite(data.time) || Math.abs(Date.now() - data.time) > 7200000) return []
  return currentPicks(data.picks)
}

export function saveRound(match, champion, picks) {
  currentRound = { match, champion, picks: currentPicks(picks), time: Date.now() }
  uni.setStorageSync(sessionKey, currentRound)
}

export function clearRound() {
  currentRound = null
  try { uni.removeStorageSync(sessionKey) } catch { /* 下一局仍需随机局标识和英雄完全匹配 */ }
}
