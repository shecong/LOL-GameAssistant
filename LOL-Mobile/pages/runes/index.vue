<template>
  <view class="screen detail rune-page">
    <PageHeader title="符文配置" back />
    <view class="panel hero">
      <image class="art" :src="splash('Ahri_0')" mode="aspectFill" />
      <view class="shade" />
      <view class="row hero-info">
        <image class="avatar" :src="portrait(plan.hero)" />
        <view class="grow">
          <button class="row title" :disabled="inMatch" @tap="choosePosition">
            {{ champion(plan.hero) }} · {{ position }}
            <ScIcon v-if="!inMatch" name="edit" :size="14" />
          </button>
          <view class="small hero-note">{{ stage }}</view>
        </view>
      </view>
      <view v-if="appliedRune" class="between applied">
        <button class="grow row" @tap="selectPlan(appliedRune)">
          <ScIcon name="check" color="#64e4ca" :size="16" />
          <text class="truncate">本局 · {{ appliedRune.name }}</text>
        </button>
        <button v-if="draft" class="row" @tap="confirmChange(true)">
          <ScIcon name="restore" color="#64e4ca" :size="14" />恢复
        </button>
      </view>
    </view>

    <view class="section-head section">
      <text class="section-title">示例方案</text>
      <button class="link" @tap="panel = 'library'">我的方案 {{ personal.length }}<ScIcon name="chevron-right" :size="15" /></button>
    </view>
    <view class="row cards">
      <button v-for="item in presets" :key="item.id" class="grow sample"
        :class="{ picked: item.id === plan.id }" :aria-pressed="item.id === plan.id" @tap="selectPlan(item)">
        <image class="keystone" :src="runeIcon(item.runes[0])" mode="aspectFit" />
        <view class="sample-title">{{ item.name }}</view>
        <view class="tiny muted">{{ runeStyle(item.primary).name }} + {{ runeStyle(item.secondary).name }}</view>
      </button>
    </view>

    <view class="section-head section">
      <view class="row grow">
        <text class="section-title truncate">{{ plan.name }}</text>
        <text v-if="changed" class="tiny tag">已编辑</text>
      </view>
      <button class="link" @tap="compare">对比差异<ScIcon name="chevron-right" :size="15" /></button>
    </view>
    <RuneEditor :plan="plan" @choose="showOptions" />
    <view class="note">点按图标或名称可更换配置。方案保存在本机，模拟应用只影响本次演示，不会写入游戏客户端。</view>

    <view class="dock">
      <view class="row dock-inner">
        <button class="secondary save" @tap="showSave">
          <ScIcon name="plus" :size="17" color="#f3f6fc" />保存方案
        </button>
        <button v-if="draft && !same" class="primary grow" :disabled="busy" @tap="confirmChange(false)">模拟应用到本局</button>
        <button v-else-if="current?.game" class="primary grow" @tap="openBattle">查看实时对局</button>
        <button v-else class="primary grow" @tap="openQueue">{{ draft ? '回到选人准备' : '前往匹配' }}</button>
      </view>
    </view>

    <view v-if="panel" class="mask" @tap="close">
      <view class="sheet" @tap.stop>
        <view class="between sheet-head">
          <text class="section-title">{{ sheetTitle }}</text>
          <button class="row close" aria-label="关闭" @tap="close"><ScIcon name="clear" :size="20" /></button>
        </view>
        <view class="sheet-content">
          <template v-if="panel === 'pick'">
            <view v-if="options.note" class="small muted help">{{ options.note }}</view>
            <button v-for="item in options.choices" :key="item.id" class="row option"
              :class="{ mint: item.id === options.selected }" @tap="choose(item.id)">
              <image v-if="item.icon" class="option-icon" :src="item.icon" mode="aspectFit" />
              <text class="grow">{{ item.name }}</text>
              <ScIcon v-if="item.id === options.selected" name="check" color="#64e4ca" :size="19" />
            </button>
          </template>
          <template v-else-if="panel === 'library'">
            <view v-if="!personal.length" class="empty muted">
              <view>还没有{{ position }}方案</view>
              <view>编辑完成后，点「保存方案」即可添加。</view>
            </view>
            <view v-for="item in personal" :key="item.id" class="row personal">
              <button class="row option grow" @tap="selectPlan(item)">
                <image class="option-icon" :src="runeIcon(item.runes[0])" mode="aspectFit" />
                <view class="grow">
                  <view class="truncate" :class="{ mint: item.id === plan.id }">{{ item.name }}</view>
                  <view class="small muted">{{ runeStyle(item.primary).name }} + {{ runeStyle(item.secondary).name }}</view>
                </view>
              </button>
              <button class="row close" :aria-label="'删除' + item.name" @tap="remove(item)"><ScIcon name="trash" :size="18" /></button>
            </view>
          </template>
          <template v-else-if="panel === 'save'">
            <view class="small muted">{{ champion(plan.hero) }} · {{ position }} · {{ runeNames[plan.runes[0]] }}</view>
            <input v-model="title" class="input" maxlength="12" placeholder="方案名称，最多 12 个字" confirm-type="done" />
            <view class="row actions">
              <button v-if="existing" class="secondary grow" :disabled="!title.trim()" @tap="save(false)">另存为</button>
              <button class="primary grow" :disabled="!title.trim()" @tap="save(!!existing)">{{ existing ? '更新方案' : '保存到本机' }}</button>
            </view>
          </template>
          <template v-else-if="panel === 'compare'">
            <view class="row comparisons">
              <button v-for="(base, index) in references" :key="index" class="chip" :class="{ active: compareIndex === index }"
                @tap="compareIndex = index">{{ index === 0 && appliedRune ? '本局已用' : base.name }}</button>
            </view>
            <view class="row diff muted small">
              <text class="field">{{ changes.length }} 处</text>
              <text class="grow truncate">{{ reference.name }}</text>
              <text class="grow truncate mint">当前编辑</text>
            </view>
            <view v-for="change in changes" :key="change.label" class="row diff">
              <text class="field muted">{{ change.label }}</text>
              <text class="grow">{{ change.from }}</text>
              <text class="grow mint">{{ change.to }}</text>
            </view>
            <view v-if="!changes.length" class="empty muted">两套配置完全一致</view>
          </template>
        </view>
      </view>
    </view>
  </view>
</template>

<script setup>
import { computed, ref, shallowRef, watch } from 'vue'
import { onBackPress } from '@dcloudio/uni-app'
import PageHeader from '@/components/PageHeader.vue'
import ScIcon from '@/components/ScIcon.vue'
import RuneEditor from '@/features/runes/RuneEditor.vue'
import { champion, portrait, splash, runeIcon } from '@/data/catalog.js'
import { copyPlan, differences, examplesFor, positions, runeNames, runeStyle, spellNames } from '@/data/runes.js'
import { current, activeHero, phases } from '@/stores/companion.js'
import { appliedRune, personalRunes, saveRunePlan, deleteRunePlan, reviewRuneChange } from '@/stores/runes.js'
import { openQueue, openBattle } from '@/services/navigation.js'

const draft = computed(() => current.value?.demo && current.value.phase === 'draft' && activeHero.value === 'Ahri')
const inMatch = computed(() => !!activeHero.value)
const stage = computed(() => {
  if (!current.value) return '离线编辑 · 仅保存在本机'
  if (draft.value) return '选人中 · 可模拟应用'
  if (current.value.game) return '对局中 · 仅可编辑方案'
  return phases[current.value.phase] + ' · 选人时可模拟应用'
})
const editingRole = ref('')
const position = computed(() => (!inMatch.value && editingRole.value) || current.value?.position || '中路')
const presets = computed(() => examplesFor(position.value))
const personal = computed(() => personalRunes.value.filter(item => item.position === position.value))
const source = ref(appliedRune.value || presets.value[0])
const plan = ref(copyPlan(source.value))
const changed = computed(() => differences(source.value, plan.value).length > 0)
const existing = computed(() => personal.value.find(item => item.id === plan.value.id))
const nextName = computed(() => changed.value ? '自选 ·' + runeNames[plan.value.runes[0]] : plan.value.name)
const same = computed(() => appliedRune.value?.name === nextName.value && differences(appliedRune.value, plan.value).length === 0)
const panel = ref('')
const options = shallowRef(null)
const compareIndex = ref(0)
const references = computed(() => [...(appliedRune.value ? [appliedRune.value] : []), ...presets.value, ...personal.value])
const reference = computed(() => references.value[compareIndex.value] || presets.value[0])
const changes = computed(() => differences(reference.value, plan.value))
const title = ref('')
const busy = ref(false)
const sheetTitle = computed(() => ({
  pick: options.value?.title, library: position.value + ' · 我的方案', save: '保存个人方案', compare: '对比差异'
})[panel.value])
const toast = title => uni.showToast({ icon: 'none', title })
const close = () => { panel.value = '' }
onBackPress(event => {
  if (!panel.value || event.from === 'navigateBack') return false
  close()
  return true
})

function load(item) {
  source.value = copyPlan(item)
  plan.value = copyPlan(item)
  close()
}
watch(position, () => load(appliedRune.value || presets.value[0]))
function confirm(title, content, confirmText, callback) {
  if (busy.value) return
  busy.value = true
  uni.showModal({
    title, content, confirmText,
    success(result) {
      if (!result.confirm) return
      try { callback() } catch (error) { toast(error.message) }
    },
    complete() { busy.value = false }
  })
}
function selectPlan(item) {
  if (!changed.value) return load(item)
  confirm('放弃当前编辑？', '尚未保存的改动将被替换。', '切换', () => load(item))
}
function showOptions(value) {
  options.value = value
  panel.value = 'pick'
}
function choose(id) {
  const picker = options.value
  close()
  if (id !== picker.selected) picker.pick(id)
}
function choosePosition() {
  if (inMatch.value) return
  showOptions({
    title: '编辑分路', note: '只切换本机方案，不改变匹配位置。',
    choices: positions.map(name => ({ name, id: name })), selected: position.value,
    pick(id) {
      const switchRole = () => { editingRole.value = id }
      if (changed.value) confirm('切换分路？', '尚未保存的改动将被替换。', '切换', switchRole)
      else switchRole()
    }
  })
}
function compare() {
  compareIndex.value = Math.max(0, references.value.findIndex(base => differences(base, plan.value).length > 0))
  panel.value = 'compare'
}
function showSave() {
  title.value = existing.value?.name || ''
  panel.value = 'save'
}
function save(replace) {
  try {
    load(saveRunePlan(plan.value, title.value, replace ? existing.value.id : ''))
    toast('已保存到本机')
  } catch (error) { toast(error.message) }
}
function remove(item) {
  confirm('删除「' + item.name + '」？', '只删除本机方案，已应用到本局的配置不变。', '删除', () => {
    deleteRunePlan(item.id)
    if (item.id === plan.value.id) load(appliedRune.value || presets.value[0])
    toast('已删除方案')
  })
}
function confirmChange(restore) {
  if (!draft.value || busy.value) return
  const next = copyPlan(plan.value)
  if (changed.value) {
    next.id = 'custom'
    next.name = nextName.value
  }
  const apply = reviewRuneChange(restore ? null : next)
  const detail = restore ? '清除本次选人的模拟配置，保留所有个人方案。' :
    champion(next.hero) + ' · ' + position.value + ' · ' + next.name + '\n' +
    runeStyle(next.primary).name + ' + ' + runeStyle(next.secondary).name + ' · ' +
    next.spells.map(id => spellNames[id]).join(' / ') + '\n仅在演示中应用符文、技能和装备路线。'
  confirm(restore ? '恢复本局初始配置？' : '应用到本次选人？', detail, restore ? '恢复' : '模拟应用', () => {
    apply()
    toast(restore ? '本局已恢复初始配置' : '已应用到本局演示')
  })
}
</script>

<style scoped>
.rune-page { padding-bottom: calc(108px + env(safe-area-inset-bottom,0px)); }
.hero { position: relative; background: #222b38; }
.art, .shade { position: absolute; width: 100%; height: 100%; inset: 0; }
.shade { background: linear-gradient(94deg, #121e32 0%, rgba(18,30,50,.86) 36%, rgba(18,30,50,.2)); }
.hero-info { position: relative; min-height: 88px; padding: 16px; gap: 12px; }
.avatar { width: 48px; height: 48px; border: 1px solid #8795ad; border-radius: 16px; }
.title, .title[disabled] { gap: 8px; color: var(--text); font-size: 19px; font-weight: 650; opacity: 1; }
.hero-note { color: #cbd7e7; margin-top: 3px; }
.applied { position: relative; background: rgba(10,20,33,.85); padding: 0 15px; gap: 12px; }
.applied button { color: var(--mint); gap: 6px; min-height: 42px; font-size: 13px; }
.cards { gap: 9px; }
.sample { text-align: center; background: var(--panel); border: 1px solid var(--line); border-radius: 15px; padding: 9px 0 11px; }
.picked { border-color: var(--mint); color: var(--mint); background: var(--tint); }
.keystone { width: 46px; height: 46px; margin: auto; }
.sample-title { margin: 4px 0; font-weight: 600; }
.tiny { font-size: 11px; }
.tag { margin-left: 8px; color: var(--gold); flex: none; }
.dock, .mask { position: fixed; left: 0; right: 0; bottom: 0; padding-bottom: env(safe-area-inset-bottom,0px); }
.dock { z-index: 5; background: #141a24; border-top: 1px solid var(--line); }
.dock-inner { max-width: 540px; margin: auto; padding: 12px 16px; gap: 10px; }
.save { width: 40%; gap: 5px; }
.mask { top: 0; z-index: 10; display: flex; align-items: flex-end; background: rgba(3,7,14,.68); padding: 0; }
.sheet { width: 100%; max-width: 540px; margin: 0 auto; background: var(--panel); border-radius: 22px 22px 0 0; padding: 9px 18px calc(18px + env(safe-area-inset-bottom,0px)); }
.sheet-content { overflow-y: auto; max-height: 62vh; }
.sheet-head { min-height: 48px; }
.close { width: 42px; height: 44px; justify-content: center; margin-right: -9px; }
.help { margin: 0 0 10px; }
.option { width: 100%; min-height: 53px; text-align: left; gap: 12px; }
.option-icon { width: 36px; height: 36px; border-radius: 8px; }
.personal { padding: 5px 0; }
.option + .option, .personal + .personal, .diff + .diff { border-top: 1px solid var(--line); }
.empty { text-align: center; padding: 30px 0; line-height: 1.8; font-size: 13px; }
.input { background: var(--bg); border-radius: 12px; height: 46px; padding: 0 12px; margin: 14px 0; }
.actions, .comparisons { gap: 8px; }
.comparisons { flex-wrap: wrap; margin: 6px 0 12px; }
.chip { background: var(--surface); }
.diff { font-size: 13px; padding: 11px 0; gap: 9px; }
.field { width: 48px; }
@media(max-width: 359px) {
  .cards { gap: 6px; }
  .sample-title { font-size: 13px; }
  .dock-inner { padding: 10px 12px; }
  .dock button { font-size: 14px; }
}
</style>
