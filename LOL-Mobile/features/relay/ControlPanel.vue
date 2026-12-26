<template>
  <view class="section">
    <view class="row tabs">
      <button class="grow row tab" :class="{ selected: match }" :aria-pressed="match" @tap="match = true">
        <ScIcon name="queue" :color="match ? '#64e4ca' : '#9ba9be'" :size="21" />
        <view>
          <view class="title">对局控制</view>
          <view class="small detail-line">{{ phaseName }}</view>
        </view>
      </button>
      <button class="grow row tab" :class="{ selected: !match }" :aria-pressed="!match" @tap="match = false">
        <ScIcon name="skins" :color="!match ? '#64e4ca' : '#9ba9be'" :size="21" />
        <view>
          <view class="title">换肤控制</view>
          <view class="small detail-line">{{ skinStatus }}</view>
        </view>
      </button>
    </view>

    <view v-if="currentCommand || lastReceipt" class="row feedback" role="status" aria-live="polite"
      :style="{ borderLeftColor: currentCommand ? '#ffd18d' : resultColor }">
      <template v-if="currentCommand">
        <ScIcon name="clock" :size="18" color="#ffd18d" />
        <view class="grow">
          <view class="between">
            <text>{{ currentCommand.label }} · {{ progress }}</text>
            <text class="time numeric">{{ currentCommand.elapsed }} 秒</text>
          </view>
          <view v-if="currentCommand.option" class="sub">{{ currentCommand.option }}</view>
          <view class="sub">{{ currentCommand.rejectedAt ? '正在获取原因…' : '请保持在线，电脑会自动返回操作结果。' }}</view>
        </view>
      </template>
      <template v-else>
        <ScIcon :name="resultIcon" :size="18" :color="resultColor" />
        <view class="grow">
          <view class="between">
            <text :style="{ color: resultColor }">{{ lastReceipt.label }} · {{ resultLabel }}</text>
            <text class="time numeric">{{ lastReceipt.at }}</text>
          </view>
          <view v-if="lastReceipt.option && !lastReceipt.message.includes(lastReceipt.option)" class="sub">{{ lastReceipt.option }}</view>
          <view class="sub">{{ lastReceipt.message }}</view>
        </view>
        <button class="row dismiss" aria-label="关闭回执" @tap="dismissReceipt"><ScIcon name="clear" :size="16" /></button>
      </template>
    </view>
    <view v-if="state" class="panel content">
      <view class="between">
        <text class="heading">{{ match ? (ready ? '已找到对局' : '匹配操作') : '换肤方式' }}</text>
        <text class="row permission" :class="{ mint: allowed }">
          <ScIcon :name="allowed ? 'shield' : 'lock'" :color="allowed ? '#64e4ca' : '#ffd18d'" :size="14" />
          {{ allowed ? '已授权' : '未授权' }}
        </text>
      </view>
      <view v-if="!allowed" class="locked">
        请在电脑首页的「手机伴侣」为这台手机开启「{{ match ? '对局' : '换肤' }}控制」。授权后重连也可使用。
      </view>
      <view v-else-if="!currentCommand && waitingForControls" class="note">等待电脑更新可用操作…</view>

      <template v-if="match && allowed">
        <view v-if="relevant.length">
          <view v-if="hints" class="note">{{ hints }}</view>
          <view class="row commands">
            <button v-for="action in relevant" :key="action.id"
              :class="action.id === 'match.decline' ? 'secondary decline' : 'primary grow'"
              :disabled="busy || !action.enabled"
              @tap="submit(action)">
              {{ action.label }}
            </button>
          </view>
        </view>
        <view v-else class="note">{{ phaseHint }}</view>
        <button v-if="others.length" class="row explain" @tap="expanded = !expanded">
          {{ expanded ? '收起' : '其他操作条件' }}<ScIcon :class="{ up: expanded }" name="chevron-right" :size="13" />
        </button>
        <view v-if="expanded">
          <view v-for="action in others" :key="action.id" class="row rule">
            <text>{{ action.label }}</text><text class="grow muted">{{ action.hint || '当前阶段不可用' }}</text>
          </view>
        </view>
      </template>
      <SkinControls v-if="!match" :state="state" :busy="busy" />
    </view>
    <view v-else class="panel unavailable small muted">{{ unavailable }}</view>
  </view>
</template>

<script setup>
import { computed, ref, watch } from 'vue'
import { snapshot, phaseName, relay, confirmControl } from '@/stores/relay.js'
import {
  controlState as state, currentCommand, waitingForControls, controlNotice, modeName,
  lastReceipt, dismissReceipt, phaseActions
} from '@/stores/controls.js'
import ScIcon from '@/components/ScIcon.vue'
import SkinControls from './SkinControls.vue'

const match = ref(true)
const expanded = ref(false)
const phase = computed(() => snapshot.value?.phase)
const ready = computed(() => phase.value === 'ready')
const allowed = computed(() => match.value ? state.value?.matchAllowed : state.value?.skinAllowed)
const busy = computed(() => !!currentCommand.value || waitingForControls.value || !snapshot.value)
const skinStatus = computed(() => {
  if (!state.value) return '等待同步'
  const name = modeName(state.value.activeSkin)
  return name ? name + '已启用' : '未开启'
})
const progress = computed(() => currentCommand.value?.rejectedAt ? '未转发' : currentCommand.value?.sent ? '等待电脑回执' : '发送中')
const outcome = computed(() => lastReceipt.value?.kind)
const resultLabel = computed(() => ({
  done: '已完成', selected: lastReceipt.value?.action === 'in.apply' ? '已请求预览' : '已预选',
  prepared: '已准备', applied: '已应用',
  blocked: '已拦截', failed: '操作失败', unknown: '结果未知'
})[outcome.value])
const resultIcon = computed(() => ['done', 'applied'].includes(outcome.value) ? 'check' : 'info')
const resultColor = computed(() => {
  if (outcome.value === 'failed') return '#ff8392'
  if (['blocked', 'unknown'].includes(outcome.value)) return '#ffd18d'
  return ['selected', 'prepared'].includes(outcome.value) ? '#a9ceff' : '#64e4ca'
})
const unavailable = computed(() => {
  if (!relay.online) return '电脑连接恢复后可查看操作与授权。'
  return controlNotice.value || '等待电脑同步可用操作…'
})
const relevantIds = computed(() => phaseActions[phase.value] || [])
const actions = computed(() => state.value?.actions.filter(a => a.id.startsWith('match.')) || [])
const relevant = computed(() => actions.value.filter(item => relevantIds.value.includes(item.id)))
const others = computed(() => actions.value.filter(item => !relevantIds.value.includes(item.id)))
const hints = computed(() => [...new Set(relevant.value.map(a => a.hint).filter(Boolean))].join(' · '))
const phaseHint = computed(() => ({
  disconnected: '请先在电脑端启动并登录游戏客户端。',
  idle: '请先在电脑端进入匹配大厅，选好队列与分路。',
  draft: '已进入选人。可在「换肤控制」查看本局可用的方式。',
  playing: '对局进行中，可在下方查看实时数据。',
  results: '对局已结束。回到大厅后可以再次匹配。'
})[phase.value] || '暂时没有可用操作，等待电脑更新。')

watch(() => state.value?.skinAllowed && !state.value.matchAllowed, onlySkins => {
  if (onlySkins) match.value = false
}, { immediate: true })
watch(() => ready.value && state.value?.matchAllowed, value => {
  if (!value) return
  match.value = true
  expanded.value = false
  uni.pageScrollTo({ scrollTop: 0, duration: 0 })
})
function submit(action) {
  if (busy.value || !action.enabled || !allowed.value) return
  const warning = action.id === 'match.decline' ? '拒绝后将退出本次匹配。' : '该操作会在当前电脑的游戏客户端执行。'
  confirmControl(action, null, warning)
}
</script>

<style scoped>
.tabs { gap:10px; }
.tab { gap:10px; text-align:left; padding:14px 12px; border:1px solid var(--line); border-radius:16px; background:var(--panel); }
.tab.selected { color:var(--mint); border-color:rgba(100,228,202,.5); background:var(--tint); }
.title { font-size:15px; font-weight:650; }
.detail-line { margin-top:2px; color:#bdccda; }
.content,.unavailable { padding:16px; margin-top:12px; }
.heading { font-size:16px; font-weight:650; }
.permission { color:var(--gold); font-size:12px; gap:5px; }
.permission.mint { color:var(--mint); }
.commands { gap:10px; margin-top:14px; }
.decline { width:35%; color:var(--red); }
.locked { color:var(--gold); font-size:13px; line-height:1.65; margin-top:10px; }
.explain { gap:4px; min-height:42px; margin:4px 0 -8px; color:var(--muted); font-size:12px; }
.up { transform:rotate(90deg); }
.rule { gap:12px; font-size:12px; padding:10px 0; border-top:1px solid var(--line); }
.rule .grow { text-align:right; }
.feedback { position:sticky; z-index:2; top:calc(8px + env(safe-area-inset-top,0px)); gap:10px; margin-top:12px; background:#242f41; padding:12px; font-size:13px; border-radius:14px; border-left:3px solid; box-shadow:0 5px 18px rgba(0,0,0,.14); }
.time { color:var(--muted); flex:none; margin-left:6px; font-size:11px; }
.sub { margin-top:4px; font-size:12px; line-height:1.5; color:#d4ddec; overflow-wrap:anywhere; }
.dismiss { min-height:40px; width:34px; justify-content:center; }
@media(max-width:359px){ .tab { gap:7px; padding:12px 9px; } .content { padding:13px; } }
</style>
