import { computed, readonly, ref, reactive, shallowRef } from 'vue'
import { openCompanionSocket, serverBase } from '@/services/companionSocket.js'
import { clearRound } from '@/features/mayhem/session.js'
import {
  clearControls, invalidateControls, receiveControls, receiveResult, updateControls, sendControl,
  currentCommand, dismissReceipt, phaseActions, controlState, controlBlocked
} from './controls.js'

// 真实设备只走本仓库，和演示的账号、库存、计时及本地存储完全分开。
export const demoMode = ref(false)
const key = 'sc.companion.binding.v1'
const validToken = value => typeof value === 'string' && /^[a-f0-9]{64}$/i.test(value)
const validName = name => typeof name === 'string' ? name.trim().slice(0, 32) : ''
let origin = ''
let insecurePage = false
let preview = false
// #ifdef APP-PLUS
origin = 'https://159.75.148.241'
// #endif
// #ifdef H5
origin = serverBase(window.location.origin)
insecurePage = window.location.protocol === 'http:' && !origin
preview = window.location.protocol === 'file:'
// #endif
export const pageHint = insecurePage
  ? '请从 HTTPS 网页进入以绑定电脑。当前网页只能体验演示模式。'
  : preview ? '当前是离线预览。请在 App 或服务器上的 /companion/ 网页中绑定电脑。' : ''
export const allowPairing = !insecurePage && !preview

function readBinding() {
  if (!allowPairing) return null
  try {
    const saved = uni.getStorageSync(key)
    const server = serverBase(saved?.server)
    if (server && validToken(saved.token)) return { server, token: saved.token, name: validName(saved.name) }
  } catch { /* 无法读取时等待用户主动配对 */ }
  return null
}

// 凭据不暴露在响应式对象中，绑定期间服务器地址不可更改。
let binding = readBinding()
const state = reactive({
  server: binding?.server || origin,
  bound: !!binding, name: binding?.name || '', online: false,
  stage: 'idle', notice: '', storageWarning: '',
  verifyCode: '', expiresIn: 0, age: 0, stale: false
})
export const relay = readonly(state)
const frame = shallowRef(null)
export const snapshot = readonly(frame)
const phases = {
  disconnected: '等待游戏客户端', idle: '客户端空闲', lobby: '游戏大厅',
  searching: '正在匹配', ready: '等待确认', draft: '选择英雄',
  playing: '对局中', results: '对局结算', unknown: '等待游戏状态'
}
export const phaseName = computed(() => phases[frame.value?.phase] || phases.unknown)
export const busyPairing = computed(() => !state.bound && ['connecting', 'pending', 'cancelling'].includes(state.stage))

let foreground = false
let paused = false
let socket = null
let tick = null
let retry = null
let failures = 0
let expiresAt = 0
let lastFrame = 0

// 返回前台时定时器可能尚未追上墙钟。记录本轮候选前再次核对快照时间。
export function snapshotAge() {
  return lastFrame ? Math.max(0, Math.floor((Date.now() - lastFrame) / 1000)) : Infinity
}

function clearLive() {
  clearControls()
  frame.value = null
  state.online = false
  state.age = 0
  state.stale = false
  lastFrame = 0
}

function stop(stage, notice = '') {
  clearTimeout(retry)
  clearInterval(tick)
  retry = tick = null
  const old = socket
  socket = null
  old?.close()
  clearLive()
  state.stage = stage
  state.verifyCode = ''
  state.expiresIn = 0
  state.notice = notice
}

function clearBinding(message) {
  stop('idle', message)
  clearRound()
  dismissReceipt()
  state.storageWarning = ''
  try {
    // 避免清除其他标签页刚刚建立的新绑定。
    if (uni.getStorageSync(key)?.token === binding?.token) uni.removeStorageSync(key)
  } catch {
    state.storageWarning = '无法清理本机存储，请在设备设置中清除应用数据。'
  }
  binding = null
  state.bound = false
  state.name = ''
  paused = false
  failures = 0
}

function persistBinding() {
  try {
    uni.setStorageSync(key, binding)
    state.storageWarning = ''
  } catch {
    state.storageWarning = '设备凭据无法保存在本机，关闭前请解除绑定。'
  }
}

function interrupted() {
  if (!binding) {
    stop('idle', busyPairing.value && state.stage !== 'connecting'
      ? '配对连接已中断，请检查电脑端状态并重新申请。'
      : '连接失败，请核对中转地址、证书和服务器状态。')
    return
  }
  const wait = Math.min(30, 2 ** Math.min(5, failures++))
  const notice = state.stage === 'revoking'
    ? '尚未收到解绑结果，重新连接后将核对绑定状态。'
    : '连接中断，正在自动重连。'
  stop('retrying', notice)
  if (foreground && !paused) retry = setTimeout(() => connect(), wait * 1000)
}

function updateClock() {
  const now = Date.now()
  updateControls(now, lastFrame)
  if (state.stage === 'pending') {
    state.expiresIn = Math.max(0, Math.ceil((expiresAt - now) / 1000))
    if (!state.expiresIn) cancelPair(true)
  } else if (state.online && lastFrame) {
    state.age = Math.max(0, Math.floor((now - lastFrame) / 1000))
    if (state.age >= 12) {
      frame.value = null
      state.stale = true
    }
  }
}

function receive(event, value) {
  switch (event) {
    case 'PairPending':
      if (binding || state.stage !== 'connecting') return
      if (!/^\d{4}$/.test(value?.verifyCode) || !Number.isInteger(value?.expiresIn) || value.expiresIn < 1) {
        stop('idle', '核对信息无效，请重新申请。')
        return
      }
      state.stage = 'pending'
      state.verifyCode = value.verifyCode
      state.expiresIn = Math.min(60, value.expiresIn)
      expiresAt = Date.now() + state.expiresIn * 1000
      break
    case 'PairClosed':
      if (!binding) stop('idle', typeof value === 'string' && value.length <= 80 ? value : '配对已结束，请重新申请。')
      break
    case 'Paired':
      if (binding || !['pending', 'cancelling'].includes(state.stage) || !validToken(value)) return
      clearRound()
      binding = { server: state.server, token: value, name: '' }
      state.bound = true
      state.stage = 'linked'
      state.verifyCode = ''
      state.expiresIn = 0
      persistBinding()
      break
    case 'PeerChanged': {
      if (!binding || typeof value?.bound !== 'boolean' || typeof value.online !== 'boolean') return
      if (!value.bound) {
        clearBinding('已解除绑定。')
        return
      }
      failures = 0
      if (state.stage !== 'revoking') state.stage = 'linked'
      state.notice = ''
      const name = validName(value.name)
      if (name && binding.name !== name) {
        binding.name = state.name = name
        persistBinding()
      }
      if (!value.online || !state.online) clearLive()
      state.online = value.online
      break
    }
    case 'Snapshot':
      if (!binding || !state.online || state.stage !== 'linked' || typeof value?.clientOnline !== 'boolean') return
      if (frame.value?.phase !== value.phase) invalidateControls('等待电脑同步当前阶段的操作…')
      if (value.phase === 'results' && frame.value?.phase !== 'results') clearRound()
      frame.value = value
      state.age = 0
      state.stale = false
      lastFrame = Date.now()
      break
    case 'Controls':
      if (binding && state.online && state.stage === 'linked' && frame.value && Date.now() - lastFrame < 10000) {
        receiveControls(value)
      }
      break
    case 'ControlFinished':
      if (binding && state.online && state.stage === 'linked') receiveResult(value)
      break
    case 'Replaced':
      paused = true
      stop('paused', '连接已转移到其他窗口，可手动重新连接。')
      break
  }
}

function connect(pair) {
  if (!foreground || paused || (!binding && !pair)) return
  stop('connecting')
  const server = binding?.server || state.server
  try {
    const current = openCompanionSocket(server, {
      async connected() {
        if (socket !== current) return
        try {
          // 每次重连必须重新认证，永远不自动重放申请、取消或解绑指令。
          const request = pair
            ? current.invoke('RequestPair', pair.code, pair.name)
            : current.invoke('HelloMobile', binding.token)
          if (pair) pair.code = ''
          const ok = await request
          if (socket !== current || ok === true) return
          if (pair) stop('idle', '配对码无效、已过期或请求过于频繁，请稍后重新申请。')
          else if (ok === false) clearBinding('设备授权已失效，请在电脑上重新生成配对码。')
          else interrupted()
        } catch {
          if (socket === current) interrupted()
        }
      },
      event(name, value) {
        if (socket === current) receive(name, value)
      },
      disconnected() {
        if (socket === current) interrupted()
      }
    })
    socket = current
    tick = setInterval(updateClock, 1000)
  } catch { interrupted() }
}

export function relayForeground(active) {
  if (foreground === active) return
  foreground = active
  if (!foreground) {
    if (paused) return
    if (busyPairing.value) stop('idle', '配对已中断，请在电脑上核对状态后重试。')
    else if (binding) stop('idle')
  } else if (binding && !paused) connect()
}

export function requestPair(address, code, name) {
  if (binding || busyPairing.value) return
  if (!allowPairing) {
    state.notice = pageHint
    return
  }
  const server = serverBase(address)
  if (!server) {
    state.notice = '请输入有效的 HTTPS 服务器地址，不含账号、查询参数和锚点。'
    return
  }
  if (!/^\d{8}$/.test(code) || !validName(name)) {
    state.notice = '请填写手机名称和电脑上显示的 8 位配对码。'
    return
  }
  state.server = server
  paused = false
  connect({ code, name: validName(name) })
}

export async function cancelPair(expired = false) {
  if (!busyPairing.value || state.stage === 'cancelling') return
  const current = socket
  if (current && state.stage === 'pending') {
    state.stage = 'cancelling'
    try { await current.invoke('CancelPair') } catch { /* 本地结束本次申请 */ }
  }
  if (current === socket && !binding) stop('idle', expired ? '配对申请已过期，请重新生成配对码。' : '已取消配对。')
}

export function pauseRelay() {
  if (!binding || state.stage === 'revoking') return
  paused = true
  stop('paused', '已暂停同步，保留设备绑定。')
}

export function reconnectRelay() {
  if (!binding || state.stage === 'revoking') return
  failures = 0
  paused = false
  connect()
}

export async function unbind() {
  const current = socket
  if (!current || !binding || state.stage !== 'linked') return
  state.stage = 'revoking'
  clearLive()
  try {
    const ok = await current.invoke('Unbind')
    if (socket !== current) return
    if (ok === true) clearBinding('已解除绑定。')
    else interrupted()
  } catch {
    if (socket === current) interrupted()
  }
}

export function forgetLocal() {
  if (binding && state.stage === 'paused') clearBinding('已删除本机凭据，仍需在电脑上解除绑定。')
}

// 轻量操作和手机确认共用同一套校验。弹窗返回后不能借用新连接、新阶段或新票据。
let reviewing = false
export function confirmControl(action, option, warning) {
  const original = socket
  const ticket = controlState.value?.ticket
  const phase = frame.value?.phase
  if (reviewing || currentCommand.value) return
  function submit() {
    if (!foreground || !binding || !original || original !== socket || !state.online || state.stage !== 'linked' ||
        !ticket || !phase || phase !== frame.value?.phase || Date.now() - lastFrame >= 10000 ||
        (action.id.startsWith('match.') && !phaseActions[phase]?.includes(action.id))) {
      if (binding && original === socket) controlBlocked(action, '电脑状态已变化，请查看最新操作条件。')
      return
    }
    sendControl(original, ticket, action, option)
  }
  // 游戏内重新读取可能触发已保存的预选，加载预设也可能替换已有选择。
  const light = /\.(?:open|next|previous)$/.test(action.id) ||
    ['file.refresh', 'foreign.refresh', 'in.apply', 'foreign.apply'].includes(action.id)
  if (light) return submit()
  const lines = [state.name || '游戏电脑', option?.name, action.hint, warning].filter(Boolean)
  reviewing = true
  uni.showModal({
    title: '确认' + action.label + '？',
    content: lines.join('\n'),
    confirmText: '确认执行',
    success: result => { if (result.confirm) submit() },
    complete: () => { reviewing = false }
  })
}

export function showRelay() {
  demoMode.value = false
  const pages = getCurrentPages()
  if (pages[pages.length - 1]?.route !== 'pages/index/index') {
    uni.reLaunch({ url: '/pages/index/index' })
  } else uni.pageScrollTo({ scrollTop: 0, duration: 0 })
}
