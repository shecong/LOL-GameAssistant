import { computed, readonly, shallowRef, watch } from 'vue'
import { current, activeHero, sessionKey } from './companion.js'
import { copyPlan, examplesFor, isValidPlan } from '@/data/runes.js'

const storageKey = 'sc.companion.demo.runes.v1'
const validName = name => typeof name === 'string' && name.length <= 12 && !!name.trim()

function readLibrary() {
  let records
  try { records = uni.getStorageSync(storageKey) } catch { return [] }
  if (!Array.isArray(records)) return []
  const ids = new Set()
  return records.filter(plan => {
    if (!isValidPlan(plan) || !validName(plan.name) || typeof plan.id !== 'string' ||
        !/^local-\d+$/.test(plan.id) || ids.has(plan.id)) return false
    ids.add(plan.id)
    return true
  }).map(copyPlan)
}

const library = shallowRef(readLibrary())
export const personalRunes = readonly(library)

function persist(records) {
  try { uni.setStorageSync(storageKey, records) }
  catch { throw new Error('无法写入本机存储，方案未保存') }
  library.value = records
}

export function saveRunePlan(plan, title, replaceId = '') {
  const name = title.trim()
  if (!isValidPlan(plan)) throw new Error('请检查符文、技能和装备配置')
  if (!validName(name)) throw new Error('请输入 1 至 12 个字的名称')
  const other = library.value.filter(item => item.id !== replaceId)
  if (replaceId && !library.value.some(item => item.id === replaceId && item.position === plan.position)) {
    throw new Error('原方案已变更，请另存')
  }
  if ([...other, ...examplesFor(plan.position)].some(item => item.position === plan.position && item.name === name)) {
    throw new Error('该分路已有同名方案')
  }
  let stamp = Date.now()
  while (other.some(item => item.id === 'local-' + stamp)) stamp++
  const entry = { ...copyPlan(plan), id: replaceId || 'local-' + stamp, name }
  persist([entry, ...other])
  return copyPlan(entry)
}

export function deleteRunePlan(id) {
  persist(library.value.filter(item => item.id !== id))
}

// 已应用内容是本局的独立副本，编辑或删除本机方案不会改写它。
const applied = shallowRef(null)
watch(sessionKey, () => { applied.value = null }, { flush: 'sync' })
export const appliedRune = computed(() => {
  const plan = applied.value
  const state = current.value
  return plan && state?.demo && ['draft', 'playing'].includes(state.phase) &&
    activeHero.value === plan.hero && state.position === plan.position ? plan : null
})
export const appliedRuneName = computed(() => appliedRune.value?.name || '')

// 先捕获确认时的会话和方案。确认返回后只允许同一次选人执行，传入 null 恢复本局初始状态。
export function reviewRuneChange(plan) {
  const key = sessionKey.value
  const before = applied.value
  const next = plan && copyPlan(plan)
  const target = next || before
  const expires = Date.now() + 60000
  const isDraft = () => current.value?.demo && current.value.phase === 'draft' &&
    activeHero.value === target?.hero && current.value.position === target?.position
  const ready = isDraft()
  return () => {
    if (!ready || !isDraft() || key !== sessionKey.value || before !== applied.value || Date.now() >= expires) {
      throw new Error('选人状态已变化，请重新确认')
    }
    if (next && (!validName(next.name) || !isValidPlan(next))) throw new Error('该方案暂时不可用')
    applied.value = next
  }
}
