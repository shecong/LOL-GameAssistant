import { computed, reactive, ref, shallowRef, watch } from 'vue'
import { relay, snapshot, snapshotAge } from '@/stores/relay.js'
import { augments, augment } from './catalog.js'
import { createRanker, plan, styles } from './planner.js'
import { isAugment, readRound, saveRound } from './session.js'

const levels = ['prefer', 'backup', 'ignore']
const validStyle = value => styles.some(s => s.id === value)
const prefKey = champion => 'sc.companion.mayhem.hero.v1.' + champion

// OCR 补全未知卡位后仍属同轮。只撞上一张历史卡，不能隐藏整个新候选列表。
function sameOffer(pick, cards) {
  if (!pick.offer) return false
  const previous = pick.offer.split(',').map(Number)
  if (previous.length !== cards.length) return false
  let matches = 0
  for (let i = 0; i < cards.length; i++) {
    if (!cards[i] || !previous[i]) continue
    if (previous[i] !== cards[i]) return false
    matches++
  }
  return matches >= 2
}

// 组件按匿名局标识和英雄重建。英雄偏好长期保留，候选与预览仅对当前局的当前轮有效。
export function useMayhem() {
  const initial = snapshot.value
  const { matchKey, championId } = initial.mayhem
  const active = computed(() => snapshot.value?.mayhem?.matchKey === matchKey &&
    snapshot.value.mayhem.championId === championId)
  const game = computed(() => active.value ? snapshot.value : initial)
  const stale = computed(() => !active.value || !relay.online || relay.stale || relay.age >= 10)
  const warning = ref('')
  const style = ref('auto')
  const profiles = reactive(Object.fromEntries(styles.map(s => [s.id, {}])))
  const priorities = computed(() => profiles[style.value])
  const saved = shallowRef(readRound(matchKey, championId))
  const picked = computed(() => saved.value.map(p => p.id))

  if (championId) {
    try {
      const data = uni.getStorageSync(prefKey(championId))
      if (validStyle(data?.style)) style.value = data.style
      for (const s of styles) {
        for (const [id, level] of Object.entries(data?.profiles?.[s.id] || {})) {
          if (isAugment(Number(id)) && levels.includes(level)) profiles[s.id][Number(id)] = level
        }
      }
    } catch { warning.value = '未能读取本机偏好，本次使用默认方案。' }
  }
  function savePreferences() {
    if (!active.value || !championId) return
    try {
      const savedProfiles = Object.fromEntries(styles.map(s => [s.id, { ...profiles[s.id] }]))
      uni.setStorageSync(prefKey(championId), { style: style.value, profiles: savedProfiles })
    } catch { warning.value = '本机存储不可用，偏好仅在当前页面有效。' }
  }
  function setStyle(id) {
    if (!validStyle(id)) return
    style.value = id
    savePreferences()
  }
  function setPriority(id, level) {
    if (!isAugment(id) || !championId) return
    if (levels.includes(level)) priorities.value[id] = level
    else if (!level) delete priorities.value[id]
    else return
    savePreferences()
  }

  const remaining = computed(() => stale.value ? 0 :
    Math.max(0, (game.value.mayhem.offer?.remainingSeconds || 0) - relay.age))
  const cards = computed(() => remaining.value ? game.value.mayhem.offer.cards : [])
  // 连续识别同一组卡片不会触发新轮次；重抽后不能再确认旧卡。
  const offerKey = computed(() => cards.value.join(','))
  const recorded = computed(() => offerKey.value
    ? saved.value.find(p => sameOffer(p, cards.value))?.id || 0 : 0)
  const selection = shallowRef(null)
  const preview = computed(() => selection.value?.id || 0)
  // 试配只在本页生效。切阶段、出现真实卡片或转入补录都以实选为准。
  const trial = shallowRef([])
  const planned = computed(() => [...picked.value, ...trial.value])
  const canPin = computed(() => !!championId && !offerKey.value && !!preview.value &&
    !stale.value && planned.value.length < 6 && preview.value !== 12317)
  function pin() {
    if (!canPin.value || planned.value.includes(preview.value)) return
    trial.value = [...trial.value, preview.value]
    selection.value = null
  }
  function unpin(id) {
    trial.value = id ? trial.value.filter(x => x !== id) : []
    selection.value = null
  }
  watch(offerKey, key => {
    if (key && trial.value.length) unpin()
    if (key || selection.value?.offer) selection.value = null
  })
  watch(() => game.value.phase, () => unpin())
  function select(id, manual = false, fillMissing = false) {
    if (!id) { selection.value = null; return }
    if (!isAugment(id) || planned.value.includes(id)) return
    if (!manual && (recorded.value || !cards.value.includes(id))) return
    if (fillMissing && (recorded.value || !cards.value.includes(0))) return
    const fromOffer = fillMissing || (!recorded.value && cards.value.includes(id))
    selection.value = { id, offer: fromOffer ? offerKey.value : '' }
  }

  const ranker = createRanker()
  const recommend = id => plan({
    game: game.value, style: style.value, priorities: priorities.value, picked: planned.value,
    preview: id, cards: recorded.value ? [] : cards.value, ranker
  })
  const current = computed(() => recommend(0))
  const proposal = computed(() => preview.value ? recommend(preview.value) : current.value)
  const notes = computed(() => {
    const list = proposal.value.notes
    if (!preview.value) return list
    const related = n => n.ids.includes(preview.value)
    return [...list.filter(related), ...list.filter(n => !related(n))]
  })
  const canConfirm = computed(() => !!championId && game.value.phase === 'playing' && !stale.value &&
    !trial.value.length && (picked.value.length < 6 || preview.value === 12317) &&
    !!preview.value && !picked.value.includes(preview.value) &&
    (!selection.value.offer || selection.value.offer === offerKey.value))
  function replace(picks) {
    saved.value = picks
    selection.value = null
    try { saveRound(matchKey, championId, picks) }
    catch { warning.value = '选择已记在内存中，关闭手机页面后可能丢失。' }
  }
  function confirm() {
    if (!canConfirm.value || snapshotAge() >= 10) return
    if (selection.value.offer && snapshotAge() >= game.value.mayhem.offer.remainingSeconds) {
      selection.value = null
      return
    }
    if (preview.value === 12317) replace([{ ...selection.value, before: saved.value }])
    else replace([...saved.value, selection.value])
  }
  function remove(id) {
    if (stale.value || !picked.value.includes(id)) return
    const rest = saved.value.filter(p => p.id !== id)
    if (id === 12317 && !rest.length) replace(saved.value[0].before || [])
    else replace(rest)
  }
  return reactive({
    game, age: computed(() => relay.age), stale, remaining, offerKey, warning, styles, style, setStyle,
    augments, augment, priorities, setPriority, picked, remove, preview, select, recorded, canConfirm, confirm,
    trial, planned, canPin, pin, unpin, notes, details: computed(() => current.value.details),
    offers: computed(() => current.value.offers),
    suggestions: computed(() => current.value.suggestions),
    baseBuilds: computed(() => current.value.builds), builds: computed(() => proposal.value.builds)
  })
}
