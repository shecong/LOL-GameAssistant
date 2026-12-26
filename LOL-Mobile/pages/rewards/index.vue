<template>
  <view class="screen detail">
    <PageHeader title="奖励中心" back />
    <NoConnection v-if="!current" />
    <view v-else-if="!available" class="panel empty muted">仅演示账号可体验模拟领取</view>
    <template v-else>
      <view class="panel banner">
        <view class="row summary">
          <view class="row emblem"><ScIcon name="gift" :size="34" color="#ffd18d" /></view>
          <view class="grow">
            <view class="gold small truncate">{{ current.profile.name }} · {{ current.profile.region }}</view>
            <view class="headline numeric">{{ pendingCount ? pendingCount + ' 组奖励待领取' : '暂无可领取奖励' }}</view>
          </view>
        </view>
        <button class="primary collect" :disabled="!quick.length || busy" @tap="claim(quick)">
          {{ quick.length ? '一键领取 ' + quick.length + ' 组' : '没有可直接领取的奖励' }}
        </button>
        <view class="hint">跳过自选礼包 · 仅模拟领取，奖励不会实际到账</view>
      </view>

      <button class="between panel shop-entry" @tap="openShop">
        <ScIcon name="shop" color="#ffd18d" :size="20" />
        <text class="grow">魄罗商店</text>
        <text class="small muted">查看余额与兑换</text>
        <ScIcon name="chevron-right" :size="15" />
      </button>
      <view class="between toolbar">
        <view class="row tabs">
          <button :class="{ active: !history }" @tap="history = false">待领取 {{ pendingCount }}</button>
          <button :class="{ active: history }" @tap="history = true">已领取 {{ claimed.length }}</button>
        </view>
        <button class="row rescan" :disabled="busy" @tap="rescan">
          <ScIcon name="refresh" :size="15" />重新扫描
        </button>
      </view>
      <view class="panel list">
        <view v-if="!rows.length" class="empty muted">
          <ScIcon :name="history ? 'history' : 'check'" :size="26" />
          <view>{{ history ? '还没有模拟领取记录' : '可用来源的奖励已领完' }}</view>
        </view>
        <view v-for="item in rows" :key="item.id" class="entry">
          <view class="row">
            <view class="row badge" :style="{ backgroundColor: item.color + '19' }">
              <ScIcon :name="item.icon" :size="23" :color="item.color" />
            </view>
            <view class="grow">
              <view class="label">{{ item.title }}</view>
              <view class="muted small">{{ item.source }} · {{ item.detail }}</view>
              <view v-if="history" class="muted small numeric">{{ formatTime(item.time) }}</view>
            </view>
            <text v-if="history" class="mint small">已领取</text>
            <button v-else class="take" :disabled="busy || (item.options && !choice)" @tap="claim([item])">
              {{ item.options && !choice ? '待选择' : '领取' }}
            </button>
          </view>
          <view v-if="item.options && !history" class="options">
            <button v-for="option in item.options" :key="option" class="row option"
              :class="{ selected: choice === option }" :aria-pressed="choice === option"
              :disabled="busy" @tap="choice = option">
              <view class="row tick">
                <ScIcon v-if="choice === option" name="check" color="#0d2a25" :size="13" />
              </view>
              {{ option }}
            </button>
          </view>
        </view>
      </view>
      <view class="section-head sources">
        <text class="section-title">奖励来源</text>
        <text class="muted small numeric">{{ formatTime(lastScan) }} 扫描</text>
      </view>
      <view class="panel list">
        <view v-for="source in sources" :key="source.name" class="between source">
          <text>{{ source.name }}</text>
          <text :class="source.unavailable ? 'gold' : 'muted'">{{ source.state }}</text>
        </view>
      </view>
      <button class="reset muted" :disabled="busy || !claimed.length" @tap="reset">重置演示奖励</button>
    </template>
  </view>
</template>

<script setup>
import { computed, ref } from 'vue'
import { onShow } from '@dcloudio/uni-app'
import PageHeader from '@/components/PageHeader.vue'
import NoConnection from '@/components/NoConnection.vue'
import ScIcon from '@/components/ScIcon.vue'
import { current } from '@/stores/companion.js'
import { openShop } from '@/services/navigation.js'
import {
  available, pending, pendingCount, quick, claimed, sources,
  beginReview, claimRewards, resetRewards, scanRewards
} from '@/stores/rewards.js'

const history = ref(false)
const busy = ref(false)
const choice = ref('')
const lastScan = ref(Date.now())
const rows = computed(() => history.value ? claimed.value : pending.value)
const toast = title => uni.showToast({ title, icon: 'none' })
function formatTime(value) {
  const time = new Date(value)
  const pad = n => String(n).padStart(2, '0')
  return pad(time.getMonth() + 1) + '-' + pad(time.getDate()) + ' ' + pad(time.getHours()) + ':' + pad(time.getMinutes())
}
function refresh() {
  scanRewards()
  lastScan.value = Date.now()
  choice.value = ''
}
onShow(refresh)
function rescan() {
  refresh()
  history.value = false
  toast('已重新扫描，' + pendingCount.value + ' 组待领取')
}
function confirm(title, content, action, apply) {
  if (busy.value || !available.value) return
  busy.value = true
  const review = beginReview()
  uni.showModal({
    title, content, confirmText: action,
    success: result => {
      if (!result.confirm) return
      try { apply(review) } catch (error) { toast(error.message) }
    },
    complete: () => { busy.value = false }
  })
}
function claim(items) {
  const selected = choice.value
  const ids = items.map(item => item.id)
  const summary = items.map(item => item.options ? item.title + ' · ' + selected : item.title).join('、')
  confirm('模拟领取 ' + ids.length + ' 组奖励？', summary + '。仅记录在本机，不会发放至游戏账号。', '模拟领取', review => {
    claimRewards(review, ids, selected)
    if (items.some(item => item.options)) choice.value = ''
    if (!pendingCount.value) history.value = true
    toast('已模拟领取 ' + ids.length + ' 组')
  })
}
function reset() {
  confirm('重置演示奖励？', '清空本机的模拟领取记录，所有示例礼包将恢复为待领取。', '重置', review => {
    resetRewards(review)
    choice.value = ''
    history.value = false
    lastScan.value = Date.now()
    toast('演示奖励已重置')
  })
}
</script>

<style scoped>
.banner { padding:20px 18px 14px; background:radial-gradient(ellipse at 5% 0%,#53402b,transparent 82%),linear-gradient(135deg,#29252a,#1b1f2b); border-color:rgba(255,209,141,.2); }
.summary { gap:14px; }
.emblem { width:58px; height:58px; flex:none; justify-content:center; background:rgba(255,209,141,.1); border:1px solid rgba(255,209,141,.25); border-radius:18px; }
.gold { color:var(--gold); }
.headline { font-size:22px; font-weight:700; margin-top:2px; }
.collect { margin-top:17px; background:var(--gold); color:#38260d; }
.hint { text-align:center; color:#cec4b6; font-size:11px; margin-top:10px; }
.shop-entry { margin-top:12px; gap:8px; width:100%; min-height:54px; padding:0 15px; text-align:left; border-radius:15px; }
.toolbar { margin:14px 0 8px; }
.tabs { gap:20px; }
.tabs button, .rescan { color:var(--muted); min-height:44px; }
.tabs .active { position:relative; color:var(--text); font-weight:650; }
.active::before { content:""; position:absolute; bottom:1px; left:50%; transform:translateX(-50%); width:22px; height:3px; border-radius:4px; background:var(--mint); }
.rescan { gap:5px; font-size:12px; }
.list { padding:0 14px; }
.entry { padding:15px 0; }
.entry + .entry, .source + .source { border-top:1px solid var(--line); }
.entry .row { gap:11px; }
.badge { width:42px; height:42px; justify-content:center; flex:none; border-radius:13px; }
.label { font-weight:600; margin-bottom:4px; }
.take { flex:none; min-height:38px; min-width:64px; border-radius:12px; background:var(--tint); color:var(--mint); font-size:13px; font-weight:600; text-align:center; }
.take[disabled] { background:var(--surface); color:var(--muted); }
.options { margin-top:13px; }
.option { width:100%; min-height:44px; margin-top:6px; padding:7px 12px; border-radius:11px; background:var(--surface); font-size:13px; }
.tick { width:17px; height:17px; justify-content:center; border-radius:50%; border:1px solid var(--muted); }
.selected { background:var(--tint); color:var(--mint); }
.selected .tick { background:var(--mint); border-color:var(--mint); }
.sources { margin-top:22px; }
.source { font-size:13px; min-height:42px; }
.reset { text-align:center; font-size:13px; min-height:48px; padding:0 12px; margin:12px auto 0; }
.empty { padding:34px 10px; text-align:center; }
.empty view { margin-top:10px; }
@media (max-width:359px) {
  .list { padding:0 10px; }
  .entry .row { gap:8px; }
  .tabs { gap:14px; }
  .headline { font-size:20px; }
}
</style>
