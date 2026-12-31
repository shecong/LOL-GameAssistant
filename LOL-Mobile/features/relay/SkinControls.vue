<template>
  <view>
    <view class="row modes" role="group" aria-label="换肤方式">
      <button v-for="mode in skinModes" :key="mode.id" class="grow mode"
        :class="{ selected: mode.id === chosen }" :aria-pressed="mode.id === chosen" @tap="chosen = mode.id">
        <ScIcon :name="mode.icon" :color="mode.id === chosen ? '#64e4ca' : '#a7b3c7'" :size="22" />
        <view class="name">{{ mode.label }}</view>
        <view class="tag" :class="{ mint: mode.id === state.activeSkin }">
          {{ mode.id === state.activeSkin ? '已启用' : '未启用' }}
        </view>
      </button>
    </view>
    <view v-if="modeStatus" class="row synced" :class="modeStatus.level" role="status">
      <ScIcon :name="modeStatus.level === 'success' ? 'check' : 'desktop'" :color="statusColor" :size="18" />
      <view class="grow">
        <view class="small">{{ selected.label }}换肤 · 电脑状态</view>
        <view class="status-message">{{ modeStatus.message }}</view>
      </view>
    </view>
    <view class="note">{{ selected.note }}</view>
    <view class="row mutual">
      <ScIcon name="info" color="#ffd18d" :size="16" />
      <text class="grow">三种方式互斥，切换前请先停用当前方式。第三方换肤存在账号处罚风险。</text>
    </view>
    <template v-if="state.skinAllowed">
      <view v-if="!actions.length" class="note">电脑端暂未提供此模式的操作。</view>
      <view v-for="action in main" :key="action.id" class="action">
        <template v-if="hasOptions(action)">
          <view class="between">
            <text class="action-title">{{ chosen === 'file' ? '皮肤与预设' : '可选皮肤' }}</text>
            <text class="small muted">本页 {{ action.options.length }} 项</text>
          </view>
          <picker :key="state.ticket" mode="selector" :range="pickerNames(action)" :value="optionIndex(action)"
            :disabled="!action.enabled || busy" @change="chooseOption(action, $event)">
            <view class="row select" :class="{ muted: !selection(action) }">
              <text class="grow">{{ selection(action)?.name || '请选择一项' }}</text>
              <ScIcon class="down" name="chevron-right" :size="16" />
            </view>
          </picker>
        </template>
        <view class="row commands">
          <button class="grow" :class="isShared(action) ? 'secondary' : buttonStyle(action)"
            :disabled="!action.enabled || busy || (hasOptions(action) && !selection(action))" @tap="submit(action)">
            {{ action.label }}
          </button>
          <button v-if="isShared(action)" class="grow primary"
            :disabled="busy || !direct.enabled || !selection(action)" @tap="submit(direct)">
            {{ direct.label }}
          </button>
        </view>
        <view v-if="action.hint || !action.enabled" class="hint" :class="{ blocked: !action.enabled }">{{ action.hint || '暂不满足操作条件' }}</view>
        <view v-if="isShared(action) && direct.hint" class="hint">{{ direct.hint }}</view>
        <view v-if="action.id.endsWith('.apply') && paging.length" class="row paging">
          <view v-for="page in paging" :key="page.id" class="grow">
            <button class="secondary" :disabled="!page.enabled || busy" @tap="submit(page)">{{ page.label }}</button>
            <view v-if="page.hint" class="hint">{{ page.hint }}</view>
          </view>
        </view>
      </view>
    </template>
  </view>
</template>

<script setup>
import { computed, ref, watch } from 'vue'
import { confirmControl } from '@/stores/relay.js'
import { skinModes, modeName } from '@/stores/controls.js'
import ScIcon from '@/components/ScIcon.vue'

const props = defineProps({ state: { type: Object, required: true }, busy: Boolean })
const chosen = ref('in')
const selections = ref({})
const selected = computed(() => skinModes.find(mode => mode.id === chosen.value))
const modeStatus = computed(() => props.state.skinStatuses.find(item => item.mode === chosen.value))
const statusColor = computed(() => ({
  info: '#8ec6ff', success: '#64e4ca', warning: '#ffd18d', error: '#ff8392'
})[modeStatus.value?.level])
const actions = computed(() => props.state.actions.filter(action => action.id.startsWith(chosen.value + '.')))
const isPage = action => /\.(?:previous|next)$/.test(action.id)
const paging = computed(() => actions.value.filter(isPage))
// 预览与直接应用需要同页的同一组选项，不能假定两个列表的序号总能互换。
const direct = computed(() => {
  const preview = actions.value.find(a => a.id.endsWith('.apply'))?.options
  const apply = actions.value.find(a => a.id.endsWith('.confirm'))
  const options = apply?.options
  if (!preview?.length || preview.length !== options?.length) return null
  return preview.every((p, i) => p.id === options[i].id && p.name === options[i].name) ? apply : null
})
const isShared = action => !!direct.value && action.id.endsWith('.apply')
const main = computed(() => {
  const list = actions.value.filter(action => !isPage(action) && action.id !== direct.value?.id)
  // 已启用时将当前英雄与可用选项放在开关前，避免误触停用。
  if (props.state.activeSkin !== chosen.value) return list
  const setup = action => /\.(?:disable|stop|open)$/.test(action.id)
  return [...list.filter(a => !setup(a)), ...list.filter(setup)]
})
watch(() => props.state.activeSkin, mode => {
  if (modeName(mode)) chosen.value = mode
}, { immediate: true })
watch([chosen, () => props.state.ticket], () => { selections.value = {} }, { flush: 'sync' })

const hasOptions = action => !!action.options?.length
const optionKey = action => action.id === direct.value?.id ? chosen.value + '.apply' : action.id
const selection = action => action.options?.find(item => item.id === selections.value[optionKey(action)])
const pickerNames = action => ['请选择一项', ...action.options.map(item => item.name)]
const optionIndex = action => 1 + action.options.findIndex(item => item.id === selections.value[optionKey(action)])
function chooseOption(action, event) {
  const option = action.options[Number(event.detail.value) - 1]
  if (!option) delete selections.value[action.id]
  if (option && actions.value.some(a => a.id === action.id && a.options?.some(o => o.id === option.id && o.name === option.name))) {
    selections.value[action.id] = option.id
  }
}
function buttonStyle(action) {
  if (action.id.endsWith('.disable') || action.id.endsWith('.stop')) return 'secondary danger'
  if (action.enabled && /\.(?:apply|enable|confirm)$/.test(action.id)) return 'primary'
  return 'secondary'
}
function submit(action) {
  if (!action || !props.state.skinAllowed) return
  const option = selection(action)
  if (!action.enabled || props.busy || (hasOptions(action) && !option)) return
  const warning = action.id === 'in.refresh' ? '读取时可能自动使用之前保存的预选。' :
    action.id === 'in.enable' ? '近期检测封号严重，请关闭选人页解锁功能，尽量使用游戏外换肤模式。' :
    action.id === 'file.enable' ? '近期检测封号严重，请关闭选人页解锁功能，在助手中应用皮肤。' :
    action.id === 'foreign.confirm' ? '此操作会修改外服游戏文件，可能需要重启客户端。请在对局结束后核对文件还原状态。' :
    /\.(?:enable|confirm)$/.test(action.id) ? '确认后电脑将直接执行。第三方换肤存在账号处罚风险。' : ''
  confirmControl(action, option, warning)
}
</script>

<style scoped>
.modes { gap:8px; margin-top:14px; }
.mode { text-align:center; padding:12px 2px 10px; border-radius:13px; background:var(--surface); border:1px solid transparent; }
.mode.selected { background:var(--tint); border-color:#64e4ca; }
.name { margin:5px 0 2px; font-weight:600; font-size:14px; }
.tag { font-size:11px; color:var(--muted); }
.tag.mint { color:var(--mint); }
.synced { gap:10px; padding:12px; margin-top:12px; color:#8ec6ff; background:rgba(119,187,255,.09); border-radius:12px; }
.synced.success { color:var(--mint); background:var(--tint); }
.synced.warning { color:var(--gold); background:rgba(255,209,141,.08); }
.synced.error { color:var(--red); background:rgba(255,131,146,.08); }
.status-message { margin-top:4px; font-size:13px; color:var(--text); line-height:1.6; overflow-wrap:anywhere; }
.mutual { gap:8px; align-items:flex-start; margin-top:10px; color:var(--gold); font-size:12px; line-height:1.6; }
.action { margin-top:14px; padding-top:14px; border-top:1px solid var(--line); }
.action button { min-height:44px; width:100%; font-size:14px; }
.action-title { font-weight:600; }
.select { gap:6px; padding:13px; border-radius:12px; background:var(--bg); margin:10px 0; overflow-wrap:anywhere; }
.commands { gap:10px; }
.commands button { padding:7px; }
.paging { gap:10px; margin-top:12px; text-align:center; }
.down { transform:rotate(90deg); }
.danger { color:var(--red); }
.hint { margin-top:7px; line-height:1.6; font-size:12px; color:var(--muted); }
.blocked { color:var(--gold); }
</style>
