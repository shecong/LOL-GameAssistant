import { computed, ref } from 'vue'
import { current, companion } from './companion.js'
import { demoRewards } from '@/data/rewards.js'

const key = 'sc.companion.demo.rewards.v1'
function restore() {
  let stored
  try { stored = uni.getStorageSync(key) } catch { return [] }
  if (!Array.isArray(stored)) return []
  const seen = new Set()
  return stored.filter(record => {
    const reward = demoRewards.find(item => item.id === record?.id)
    if (!reward || seen.has(reward.id) || !Number.isFinite(record.time)
      || record.time <= 0 || record.time > 8640000000000000) return false
    if (reward.options && !reward.options.includes(record.choice)) return false
    seen.add(record.id)
    return true
  })
}

const records = ref(restore())
export const available = computed(() => current.value?.demo === true)
export const pending = computed(() => available.value
  ? demoRewards.filter(item => !records.value.some(entry => entry.id === item.id)) : [])
export const pendingCount = computed(() => pending.value.length)
export const quick = computed(() => pending.value.filter(item => !item.options))
export const claimed = computed(() => available.value ? records.value.map(record => {
  const reward = demoRewards.find(item => item.id === record.id)
  return { ...reward, time: record.time, detail: reward.options ? record.choice : reward.detail }
}) : [])
export const sources = computed(() => available.value ? [
  ...demoRewards.map(item => ({
    name: item.source,
    state: pending.value.includes(item) ? (item.options ? '需要选择' : '可领取') : '已领取'
  })),
  { name: '掌盟活动', state: '暂不可用', unavailable: true }
] : [])

function save(next) {
  try {
    uni.setStorageSync(key, next)
    records.value = next
  } catch {
    throw new Error('无法保存演示记录，请检查本机存储')
  }
}

// 确认框打开后若发生断线、解绑、重新扫描或其他领取，旧操作立即失效。
export function beginReview() {
  return { session: companion.session, snapshot: records.value, expires: Date.now() + 60000 }
}

function validate(review) {
  if (!available.value || review.session !== companion.session || review.snapshot !== records.value
      || Date.now() >= review.expires || JSON.stringify(restore()) !== JSON.stringify(records.value)) {
    throw new Error('操作已过期，请重新扫描')
  }
}

export function scanRewards() {
  if (available.value) records.value = restore()
}

export function claimRewards(review, ids, choice) {
  validate(review)
  const items = ids.map(id => pending.value.find(item => item.id === id))
  if (!ids.length || new Set(ids).size !== ids.length || items.some(item => !item)) {
    throw new Error('奖励状态已更新，请重新扫描')
  }
  if (items.some(item => item.options && (items.length > 1 || !item.options.includes(choice)))) {
    throw new Error('请先选择礼包内容')
  }
  const time = Date.now()
  save([...items.map(item => ({ id: item.id, time, choice: item.options ? choice : '' })), ...records.value])
}

export function resetRewards(review) {
  validate(review)
  save([])
}
