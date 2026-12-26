// 仅模拟设备状态。未来的云端实现负责认证、重连、快照与命令回执。
import { live, profile, history, owned } from '@/data/demo.js'
import { findSkin } from '@/data/catalog.js'

export const manualPhases = { lobby: '大厅', draft: '选人', playing: '对局', results: '结算' }
export const phases = { ...manualPhases, searching: '匹配中', ready: '待确认' }
export const demoCode = '261808'
export const deviceName = '我的游戏电脑'

export function initialSession() {
  return { paired: true, online: true, phase: 'lobby' }
}

// 先校验状态转换，再替换整个快照，避免订阅者短暂读到半更新的数据。
export function transition(session, action, value) {
  if (action === 'unbind') return { paired: false, online: false, phase: 'lobby' }
  if (action === 'pair' && !session.paired && value === demoCode) return initialSession()
  if (!session.paired) return session
  if (action === 'connect') return { ...session, online: true }
  if (action === 'disconnect') return { ...session, online: false, phase: 'lobby' }
  if (action === 'phase' && session.online && value !== session.phase && Object.hasOwnProperty.call(phases, value)) {
    if (value === 'searching' && session.phase !== 'lobby') return session
    if (value === 'ready' && session.phase !== 'searching') return session
    return { ...session, phase: value }
  }
  return session
}

// 样例英雄固定为阿狸。切换分路时调换队友席位，保证双方各位置各一人。
function lineup(frame, selection, skinId) {
  const allies = frame.allies.slice()
  const me = { ...frame.me, role: selection.position }
  const from = allies.findIndex(p => p.hero === me.hero)
  const to = allies.findIndex(p => p.role === selection.position)
  if (from >= 0 && to >= 0) {
    allies[from] = { ...allies[to], role: frame.me.role }
    allies[to] = me
  }
  return { ...frame, allies, me, skinId, queue: selection.queue }
}

const unranked = [{ ...history[0], mode: '匹配' }, ...history.slice(1)]
export function snapshot(session, frame, skinId, selection, lastMode) {
  if (!session.paired || !session.online) return null
  const hasHero = session.phase === 'draft' || session.phase === 'playing'
  const matches = lastMode === '匹配' ? unranked : history
  return {
    demo: true, phase: session.phase, profile, history: matches, owned, ...selection,
    game: session.phase === 'playing' ? lineup(frame, selection, skinId) : null,
    skinId: hasHero ? skinId : null,
    draftHero: session.phase === 'draft' ? live.me.hero : null,
    result: session.phase === 'results' ? matches[0] : null
  }
}

export const initialSkin = live.skinId
export function canEquip(id) {
  return findSkin(id)?.hero === live.me.hero && owned.includes(id)
}
