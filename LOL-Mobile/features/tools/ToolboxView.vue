<template>
  <view>
    <button class="panel feature" @tap="openQueue">
      <image class="background" :src="splash('Yasuo_9')" mode="aspectFill" />
      <view class="shade" />
      <view class="feature-content">
        <view class="row status"><view class="dot" />{{ current ? phases[current.phase] : '未连接' }}</view>
        <view class="title">匹配控制</view>
        <view class="small subtitle">{{ queueLabel }}</view>
        <view class="row action">{{ queueAction }} <ScIcon name="arrow" color="#64e4ca" :size="16" /></view>
      </view>
    </button>

    <view class="section">
      <view class="section-head"><text class="section-title">对局工具</text></view>
      <view class="grid">
        <button class="panel tile" @tap="openRunes">
          <view class="between"><ScIcon name="rune" :size="25" color="#c2a6ff" /><ScIcon name="chevron-right" :size="14" /></view>
          <view class="label">符文配置</view>
          <view class="sub">{{ appliedRuneName || (personalRunes.length ? personalRunes.length + ' 套个人方案' : '符文、技能与出装') }}</view>
        </button>
        <button class="panel tile" @tap="activeHero ? openWardrobe() : emit('go', 'skins')">
          <view class="between"><ScIcon name="skins" :size="24" color="#64e4ca" /><ScIcon name="chevron-right" :size="14" /></view>
          <view class="label">英雄换肤</view>
          <view class="sub">{{ equipped ? champion(activeHero) + ' · ' + equipped.name : '图鉴与收藏' }}</view>
        </button>
        <button class="panel tile" @tap="emit('go','battle')">
          <view class="between"><ScIcon name="battle" :size="24" color="#77bbff" /><ScIcon name="chevron-right" :size="14" /></view>
          <view class="label">实时对局</view>
          <view class="sub">{{ current?.game ? '查看双方记分板' : '阵容与个人表现' }}</view>
        </button>
        <button class="panel tile" @tap="openHistory">
          <view class="between"><ScIcon name="history" :size="24" color="#ffa994" /><ScIcon name="chevron-right" :size="14" /></view>
          <view class="label">战绩查询</view>
          <view class="sub">{{ historyLabel }}</view>
        </button>
      </view>
    </view>

    <view class="section">
      <view class="section-head"><text class="section-title">奖励与商店</text></view>
      <view class="panel">
        <button class="row entry" @tap="openRewards">
          <view class="row seal gift"><ScIcon name="gift" :size="22" color="#ffd18d" /></view>
          <view class="grow">
            <view class="label">奖励领取</view>
            <view class="sub">{{ !current ? '连接电脑后查看' : pendingCount ? '有 ' + pendingCount + ' 组奖励待领取' : '查看领取记录' }}</view>
          </view>
          <ScIcon name="chevron-right" :size="16" />
        </button>
        <button class="row entry" @tap="openShop">
          <view class="row seal store"><ScIcon name="shop" :size="22" color="#8dc8ff" /></view>
          <view class="grow">
            <view class="label">魄罗商店</view>
            <view class="sub numeric">{{ current ? wallet.silver + ' 赏银 · ' + wallet.gold + ' 赏金' : '连接电脑后查看' }}</view>
          </view>
          <ScIcon name="chevron-right" :size="16" />
        </button>
      </view>
    </view>
  </view>
</template>

<script setup>
import { computed } from 'vue'
import ScIcon from '@/components/ScIcon.vue'
import { current, activeHero, equipped, phases } from '@/stores/companion.js'
import { clock, searching } from '@/stores/queue.js'
import { wallet } from '@/stores/shop.js'
import { pendingCount } from '@/stores/rewards.js'
import { appliedRuneName, personalRunes } from '@/stores/runes.js'
import { champion } from '@/data/catalog.js'
import { openHistory, openQueue, openRunes, openRewards, openShop, openWardrobe } from '@/services/navigation.js'

const emit = defineEmits(['go'])
const queueLabel = computed(() => {
  const s = current.value
  if (!s) return '连接电脑后可模拟匹配'
  if (searching.value) return s.queue + ' · 已等待 ' + clock.value
  return s.queue + ' · ' + s.position + ' / ' + s.alternate
})
const queueAction = computed(() => ({
  lobby: '设置模式与分路', searching: '查看匹配', ready: '确认对局', draft: '继续选人',
  playing: '查看当前状态', results: '返回匹配页'
})[current.value?.phase] || '查看连接')
const historyLabel = computed(() => {
  const matches = current.value?.history
  return matches?.length ? '近 ' + matches.length + ' 场 · ' + matches.filter(m => m.win).length + ' 胜' : '按模式查看战绩'
})
</script>

<style scoped>
.feature { position:relative; width:100%; text-align:left; isolation:isolate; }
.background, .shade { position:absolute; inset:0; width:100%; height:100%; }
.background { width:112%; }
.shade { background:linear-gradient(90deg,rgba(11,20,37,.98),rgba(12,22,38,.65) 45%,rgba(11,19,30,.07)),linear-gradient(0deg,rgba(12,17,29,.54),transparent 65%); }
.feature-content { position:relative; padding:18px 20px; }
.status, .action { font-size:12px; gap:7px; color:var(--mint); font-weight:600; }
.title { margin-top:8px; font-size:24px; font-weight:700; }
.subtitle { color:#cbd7e9; margin:2px 0 16px; }
.action { font-size:13px; }
.grid { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:12px; }
.tile, .entry { width:100%; text-align:left; padding:15px 16px; }
.tile .between { height:25px; margin-bottom:12px; }
.label { font-size:15px; font-weight:600; }
.sub { font-size:12px; color:var(--muted); margin-top:4px; white-space:nowrap; text-overflow:ellipsis; overflow:hidden; }
.entry { gap:13px; }
.entry + .entry { border-top:1px solid var(--line); }
.seal { flex:none; justify-content:center; width:42px; height:42px; border-radius:13px; }
.gift { background:rgba(255,209,141,.1); }
.store { background:rgba(119,187,255,.11); }
@media(max-width:359px) { .tile, .entry { padding:13px; } .grid { gap:9px; } }
</style>
