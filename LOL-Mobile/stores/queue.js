import { computed, ref, watch } from 'vue'
import { companion, current, simulate, configureQueue } from './companion.js'
import { queues, positions } from '@/data/queues.js'

// 本机演示，确认时间从找到对局时起算。页面或应用重新可见时不会延长接受窗口。
const searchMs = 8000
export const readySeconds = 15
const acceptMs = readySeconds * 1000
const now = ref(Date.now())
const foundAt = ref(0)
const outcome = ref('')
let timer = null
let foreground = false
export const phase = computed(() => current.value?.phase)
export const searching = computed(() => phase.value === 'searching')
export const ready = computed(() => phase.value === 'ready')
export const queueNote = computed(() => phase.value === 'lobby' ? outcome.value : '')
export const elapsed = computed(() => Math.max(0, Math.floor((now.value - foundAt.value + searchMs) / 1000)))
export const progress = computed(() => Math.min(100, Math.max(0, 100 * (now.value - foundAt.value + searchMs) / searchMs)))
export const remaining = computed(() => Math.max(0, Math.ceil((foundAt.value + acceptMs - now.value) / 1000)))
export const clock = computed(() => {
  const pad = n => String(n).padStart(2, '0')
  return pad(Math.floor(elapsed.value / 60)) + ':' + pad(elapsed.value % 60)
})

function toLobby(message) {
  outcome.value = message
  simulate('phase', 'lobby')
}

function syncTime() {
  now.value = Date.now()
  if (!searching.value && !ready.value) return
  if (now.value >= foundAt.value + acceptMs) {
    toLobby('确认已超时，已返回演示大厅')
  } else if (searching.value && now.value >= foundAt.value) {
    simulate('phase', 'ready')
  }
}

function updateTicker() {
  clearInterval(timer)
  timer = null
  if (foreground && (searching.value || ready.value)) timer = setInterval(syncTime, 250)
}

watch(phase, (next, previous) => {
  if (next === 'searching') {
    outcome.value = ''
    now.value = Date.now()
    foundAt.value = now.value + searchMs
  } else if (next !== 'lobby' || !['searching', 'ready'].includes(previous)) {
    outcome.value = ''
  }
  updateTicker()
}, { flush: 'sync' })

export function queueForeground(value) {
  foreground = value
  if (value) syncTime()
  updateTicker()
}

export function chooseMode(queue) {
  if (phase.value === 'lobby' && queues.some(q => q.name === queue)) {
    configureQueue({ ...companion.selection, queue })
  }
}

export function choosePosition(slot, name) {
  if (phase.value !== 'lobby' || !['position','alternate'].includes(slot)
      || !positions.some(p => p.name === name)) return
  const other = slot === 'position' ? 'alternate' : 'position'
  const next = { ...companion.selection }
  if (next[other] === name) next[other] = next[slot]
  next[slot] = name
  configureQueue(next)
}

export function startSearch() {
  if (phase.value === 'lobby' && current.value?.demo) simulate('phase', 'searching')
}
export function cancelSearch() {
  syncTime()
  if (searching.value) toLobby('已取消匹配')
}
export function answerReady(accept) {
  syncTime()
  if (!ready.value) return false
  if (accept) simulate('phase', 'draft')
  else toLobby('已拒绝本次匹配')
  return true
}
export function enterMatch() {
  if (phase.value === 'draft' && current.value?.demo) simulate('phase', 'playing')
}
export function returnToLobby() {
  if (!current.value?.demo || !['draft','playing','results'].includes(phase.value)) return
  if (phase.value === 'results') return toLobby('')
  const original = companion.session
  uni.showModal({
    title: '返回演示大厅？',
    content: '本局的预选皮肤和临时符文将清除。已保存的个人方案和收藏会保留。',
    confirmText: '返回大厅',
    success: res => {
      if (res.confirm && original === companion.session) toLobby('')
    }
  })
}
