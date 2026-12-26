import { computed, reactive, readonly, shallowRef } from 'vue'
import * as gateway from '@/services/demoGateway.js'
import { duration, frameAt } from '@/services/demoMatch.js'
import { findSkin } from '@/data/catalog.js'
import { defaultSelection, validSelection } from '@/data/queues.js'
export { phases, manualPhases, deviceName, demoCode } from '@/services/demoGateway.js'

const key = 'sc.companion.demo.v1'
function restore() {
  let saved
  try { saved = uni.getStorageSync(key) } catch { /* 存储不可用时使用本次会话 */ }
  const defaults = gateway.initialSession()
  const session = saved?.session
  if (session && typeof session.paired === 'boolean' && typeof session.online === 'boolean'
      && Object.hasOwnProperty.call(gateway.phases, session.phase)) {
    defaults.paired = session.paired
    defaults.online = session.paired && session.online
    // 临时的匹配确认不能从本机存储重新激活。
    defaults.phase = defaults.online && Object.hasOwnProperty.call(gateway.manualPhases, session.phase)
      ? session.phase : 'lobby'
  }
  const preferred = {}
  for (const id of Object.values(saved?.preferred || {})) {
    const item = findSkin(id)
    if (item) preferred[item.hero] = id
  }
  return {
    session: defaults, preferred,
    lastMode: saved?.lastMode === '匹配' ? '匹配' : '排位',
    selection: validSelection(saved?.selection) ? {
      queue: saved.selection.queue, position: saved.selection.position, alternate: saved.selection.alternate
    } : { ...defaultSelection },
    skinId: gateway.canEquip(saved?.skinId) ? saved.skinId : gateway.initialSkin,
    favorites: Array.isArray(saved?.favorites)
      ? [...new Set(saved.favorites.filter(id => findSkin(id)))]
      : ['Ahri_27', 'Jinx_4', 'Yasuo_9']
  }
}

const state = reactive(restore())
export const companion = readonly(state)
const generation = shallowRef(0)
export const sessionKey = computed(() => 'demo-' + generation.value)
const frame = shallowRef(frameAt(0))
const playback = reactive({ paused: false, updatedAt: 0, events: frame.value.events })
export const liveFeed = readonly(playback)
export const current = computed(() => gateway.snapshot(state.session, frame.value.game, state.skinId, state.selection, state.lastMode))
export const activeHero = computed(() => current.value?.game?.me.hero || current.value?.draftHero || null)
export const equipped = computed(() => findSkin(current.value?.skinId))
export const status = computed(() => !state.session.paired ? '未绑定' : current.value ? '已连接' : '已离线')
export const favorites = computed(() => state.favorites.map(findSkin).filter(Boolean))
export const isOwned = id => current.value?.owned?.includes(id) === true

function persist() {
  try {
    uni.setStorageSync(key, JSON.parse(JSON.stringify(state)))
  } catch {
    uni.showToast({ icon: 'none', title: '本机存储不可用，仅本次有效' })
  }
}

export function configureQueue(selection) {
  if (!current.value?.demo || current.value.phase !== 'lobby' || !validSelection(selection)) return
  state.selection = { ...selection }
  persist()
}

export function simulate(action, value) {
  const before = state.session
  const next = gateway.transition(before, action, value)
  if (next.phase !== before.phase || next.paired !== before.paired || next.online !== before.online) {
    if (!(before.phase === 'draft' && next.phase === 'playing' && next.online)) {
      generation.value++
      state.skinId = gateway.initialSkin
    }
    if (next.phase === 'results') state.lastMode = state.selection.queue === '匹配' ? '匹配' : '排位'
    state.session = next
    frame.value = frameAt(0)
    playback.paused = false
    playback.updatedAt = 0
    playback.events = current.value?.game ? frame.value.events : []
    startedAt = Date.now()
    pausedAt = 0
    updateTimer()
  }
  persist()
}

// 仅首页和对局页轮询。其他页面只安排一次结算，回前台时按经过时间补齐快照。
let startedAt = Date.now()
let pausedAt = 0
let visible = false
let foreground = false
let timer = null
let finishTimer = null
function updateTimer() {
  clearInterval(timer)
  clearTimeout(finishTimer)
  timer = null
  finishTimer = null
  if (!foreground || !current.value?.demo || !current.value.game || playback.paused) return
  const remaining = startedAt + duration * 1000 - Date.now()
  if (remaining <= 0) {
    simulate('phase', 'results')
    return
  }
  finishTimer = setTimeout(updateTimer, remaining)
  if (visible) {
    refreshLive()
    if (current.value?.game) timer = setInterval(refreshLive, 1000)
  }
}

export function liveForeground(value) {
  foreground = value
  updateTimer()
}

export function setLiveVisible(value) {
  visible = value
  updateTimer()
}

export function refreshLive() {
  if (!current.value?.demo || !current.value.game) return
  const now = Date.now()
  const elapsed = ((playback.paused ? pausedAt : now) - startedAt) / 1000
  if (elapsed >= duration) {
    simulate('phase', 'results')
    return
  }
  frame.value = frameAt(elapsed)
  playback.events = frame.value.events
  playback.updatedAt = now
}

export function toggleLivePause() {
  if (!current.value?.demo || !current.value.game) return
  if (playback.paused) startedAt += Date.now() - pausedAt
  else pausedAt = Date.now()
  playback.paused = !playback.paused
  updateTimer()
}

export function equipSkin(id) {
  // 原画预览期间定时器已停止，提交前要排除已进入结算的旧对局。
  refreshLive()
  if (!current.value?.demo || !activeHero.value || !gateway.canEquip(id) ||
      findSkin(id)?.hero !== activeHero.value || !isOwned(id)) return false
  state.skinId = id
  persist()
  return true
}

export function toggleFavorite(id) {
  if (!findSkin(id)) return
  const index = state.favorites.indexOf(id)
  if (index === -1) state.favorites.unshift(id)
  else state.favorites.splice(index, 1)
  persist()
}

// 独立的本机偏好，不发送游戏命令，也不覆盖当前对局皮肤。
export function togglePreferred(id) {
  const item = findSkin(id)
  if (!item || !isOwned(id)) return
  if (state.preferred[item.hero] === id) delete state.preferred[item.hero]
  else state.preferred[item.hero] = id
  persist()
}
