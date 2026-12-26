import { computed, readonly, shallowRef } from 'vue'

// 只接受电脑列出的操作，提交时复核票据、选项和授权。仅结果回执可表示成功。
export const skinModes = [
  { id: 'in', label: '游戏内', icon: 'battle', note: '选人时可以保存预选，进入对局后可应用皮肤。预览只更新电脑上的展示。' },
  { id: 'file', label: '游戏外', icon: 'skins', note: '在大厅或选人时选择皮肤或预设，然后在手机上准备所选皮肤。实际效果需进入游戏查看。' },
  { id: 'foreign', label: '外服', icon: 'globe', note: '选人时读取当前英雄，选择皮肤后可在手机上应用。此操作会修改外服游戏文件，请在对局结束后检查还原状态。' }
]
export const modeName = id => skinModes.find(item => item.id === id)?.label
const known = /^(?:match\.(?:start|cancel|accept|decline)|(?:in|file|foreign)\.(?:enable|disable|apply|confirm|refresh|restore|stop|open|next|previous))$/
const lifetime = 10000
const resultTimeout = 32000
const controls = shallowRef(null)
const pending = shallowRef(null)
const receipt = shallowRef(null)
const status = shallowRef('')
const spent = shallowRef('')
let received = 0
let waitingSince = 0
let sequence = 0

export const controlState = readonly(controls)
export const controlNotice = readonly(status)
export const currentCommand = readonly(pending)
export const lastReceipt = readonly(receipt)
export const waitingForControls = computed(() => !!spent.value && spent.value === controls.value?.ticket)
export const phaseActions = {
  lobby: ['match.start'], searching: ['match.cancel'], ready: ['match.accept', 'match.decline']
}

function validOption(item) {
  return typeof item?.id === 'string' && !!item.id && typeof item.name === 'string' && !!item.name
}

function validAction(item) {
  return typeof item?.id === 'string' && known.test(item.id) &&
    typeof item.label === 'string' && !!item.label && typeof item.enabled === 'boolean' &&
    typeof item.hint === 'string' && (item.options == null || (Array.isArray(item.options) &&
      item.options.every(validOption) && new Set(item.options.map(option => option.id)).size === item.options.length))
}

function validStatus(item) {
  return modeName(item?.mode) && typeof item.message === 'string' && item.message.trim() &&
    ['info', 'warning', 'success', 'error'].includes(item.level)
}

export function receiveControls(value) {
  if (!/^[a-f0-9]{32}$/i.test(value?.ticket) || typeof value.matchAllowed !== 'boolean' ||
      typeof value.skinAllowed !== 'boolean' || !(value.activeSkin === 'off' || modeName(value.activeSkin)) ||
      !Array.isArray(value.actions) || !value.actions.every(validAction) ||
      new Set(value.actions.map(item => item.id)).size !== value.actions.length) {
    controls.value = null
    status.value = '电脑控制信息无效，等待更新。'
    return
  }
  received = Date.now()
  waitingSince = 0
  status.value = ''
  const skinStatuses = value.skinAllowed && Array.isArray(value.skinStatuses) ? value.skinStatuses.filter(validStatus) : []
  controls.value = { ...value, skinStatuses }
  // 回到前台时只补齐本机有待核对的结果，不新建、恢复或重复发送操作。
  if (value.lastResult) receiveResult(value.lastResult)
}

function feedback(request, kind, message, provisional = false) {
  const now = new Date()
  const at = [now.getHours(), now.getMinutes(), now.getSeconds()].map(n => String(n).padStart(2, '0')).join(':')
  const { requestId, action, label, option } = request
  receipt.value = { requestId, action, label, option, kind, message, at, provisional }
}
export function controlBlocked(action, message) {
  if (!pending.value) feedback(action, 'blocked', message)
}
function complete(kind, message, provisional = false) {
  feedback(pending.value, kind, message, provisional)
  pending.value = null
}
export function dismissReceipt() {
  receipt.value = null
}

export function receiveResult(result) {
  const recent = receipt.value
  const request = pending.value || (recent?.kind === 'unknown' || recent?.provisional ? recent : null)
  if (!request?.requestId || request.requestId !== result?.requestId || typeof result.success !== 'boolean') return
  const message = typeof result.message === 'string' && result.message.trim()
  const kinds = result.success ? ['done', 'selected', 'prepared', 'applied'] : ['blocked', 'failed', 'unknown']
  const kind = kinds.includes(result.outcome) ? result.outcome :
    result.success ? 'done' : message && /未知|超时|未确认|未能确认|未收到/.test(message) ? 'unknown' : 'failed'
  if (!pending.value && kind === 'unknown' && recent?.kind === 'unknown' && (!message || message === recent.message)) return
  feedback(request, kind, message || (result.success ? '电脑已返回执行结果。' : '操作未确认，请核对最新状态。'))
  pending.value = null
}

function fallbackRejection() {
  complete('blocked', '服务器未转发，请等待电脑刷新控制信息后再试。', true)
}

export function invalidateControls(message) {
  controls.value = null
  status.value = message
  waitingSince = Date.now()
}

export function updateControls(now, lastSnapshot) {
  if (controls.value && (now - received >= lifetime || now < received || now - lastSnapshot >= lifetime)) {
    invalidateControls('控制信息已过期，等待电脑重新同步。')
  }
  if (!controls.value && waitingSince && now - waitingSince >= lifetime) {
    status.value = '电脑控制暂不可用，请检查电脑端版本、授权和连接。'
  }
  if (pending.value) {
    const age = now - pending.value.sentAt
    if (pending.value.rejectedAt && now - pending.value.rejectedAt >= 1200) fallbackRejection()
    else if (age < 0 || age >= resultTimeout) complete('unknown', '等待电脑回执超时，执行结果未知。请先核对电脑状态，不会自动重发。')
    else pending.value = { ...pending.value, elapsed: Math.floor(age / 1000) }
  }
}

export function clearControls() {
  if (pending.value?.rejectedAt) fallbackRejection()
  else if (pending.value) complete('unknown', '通信中断，执行结果未知。恢复后会核对回执，不会自动重发。')
  else if (receipt.value?.kind !== 'unknown') dismissReceipt()
  controls.value = null
  status.value = ''
  spent.value = ''
  received = 0
  waitingSince = 0
}

function available(ticket, action, option) {
  const value = controls.value
  if (!value || value.ticket !== ticket || pending.value || waitingForControls.value ||
      Date.now() - received >= lifetime || Date.now() < received) return false
  if (!(action.id.startsWith('match.') ? value.matchAllowed : value.skinAllowed)) return false
  const current = value.actions.find(item => item.id === action.id)
  if (!current?.enabled || current.label !== action.label || current.hint !== action.hint) return false
  if (!option) return !current.options?.length
  return current.options?.some(item => item.id === option.id && item.name === option.name) === true
}

export async function sendControl(socket, ticket, action, option) {
  if (!socket || !available(ticket, action, option)) {
    controlBlocked(action, '授权、选项或电脑状态已变化，请查看最新操作条件。')
    return
  }
  const sentAt = Date.now()
  // 该标识只用于关联请求与回执，身份及授权由独立的设备凭据与票据决定。
  const requestId = sentAt.toString(36) + '-' + (++sequence).toString(36) + '-' + Math.random().toString(36).slice(2, 12)
  const command = { requestId, ticket, action: action.id, option: option?.id || '' }
  receipt.value = null
  spent.value = ticket
  pending.value = { requestId, sentAt, action: action.id, label: action.label, option: option?.name, sent: false, elapsed: 0 }
  try {
    const forwarded = await socket.invoke('RunControl', command)
    // 结果事件和 Hub 返回值可以先后到达。
    if (forwarded === false && spent.value === ticket) spent.value = ''
    if (pending.value?.requestId !== requestId) return
    if (forwarded === true) pending.value = { ...pending.value, sent: true }
    else if (forwarded === false) pending.value = { ...pending.value, rejectedAt: Date.now() }
    else complete('unknown', '未收到有效转发结果，请等待最新状态。不会自动重发。')
  } catch {
    if (pending.value?.requestId === requestId) complete('unknown', '未收到转发结果，请先核对电脑状态。不会自动重发。')
  }
}
