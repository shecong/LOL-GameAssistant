<template>
  <view v-if="!rosterOnly || teams.length" class="section numeric">
    <view class="section-head">
      <text class="section-title">{{ rosterOnly ? '双方战绩' : '实时对局' }}</text>
      <button v-if="rosterOnly" class="small mint items-toggle" :aria-expanded="equipment"
        @tap="equipment = !equipment">{{ equipment ? '收起装备' : '显示双方装备' }}</button>
      <text v-else class="small muted">{{ relay.age ? relay.age + ' 秒前更新' : '刚刚更新' }}</text>
    </view>
    <view v-if="!rosterOnly" class="panel score">
      <view class="row phase">
        <view class="dot" :class="{ mint: snapshot.clientOnline }" />
        {{ snapshot.clientOnline ? '客户端在线' : '客户端未连接' }}
      </view>
      <view class="phase-name">{{ phaseName }}</view>
      <view v-if="snapshot.mode" class="muted small">{{ snapshot.mode }}</view>
      <view v-if="gameVisible" class="row sides">
        <view class="grow blue"><view class="small">我方击杀</view><view class="total">{{ stat(snapshot.allyKills) }}</view></view>
        <view><ScIcon name="clock" :size="17" /><view class="clock">{{ gameClock }}</view></view>
        <view class="grow red"><view class="small">敌方击杀</view><view class="total">{{ stat(snapshot.enemyKills) }}</view></view>
      </view>
      <view v-if="snapshot.champion || gameVisible" class="player">
        <view class="between">
          <view class="row label"><ScIcon name="battle" color="#64e4ca" :size="16" />{{ snapshot.champion || '本局表现' }}</view>
          <text v-if="Number.isFinite(snapshot.level)" class="small muted">{{ snapshot.level }} 级</text>
        </view>
        <view v-if="gameVisible" class="row metrics">
          <view class="grow">{{ kda(snapshot) }}<view class="small muted">K / D / A</view></view>
          <view>{{ stat(snapshot.cs) }}<view class="small muted">补刀</view></view>
          <view>{{ stat(snapshot.gold) }}<view class="small muted">金币</view></view>
        </view>
      </view>
    </view>
    <view v-for="team in teams" :key="team.label" class="panel table">
      <view class="row heading small">
        <text class="grow" :class="team.color">{{ team.label }}</text>
        <text class="kda muted">K / D / A</text>
        <text class="cs muted">补刀</text>
      </view>
      <view v-for="(p, index) in team.players" :key="index" class="member" :class="{ self: p.self }">
        <view class="row stats">
          <view class="grow">
            <view class="row">
              <text class="truncate">{{ p.champion || '未知英雄' }}</text>
              <text v-if="p.self" class="self-badge mint">我</text>
            </view>
            <view class="muted small">{{ playerLabel(p) }}</view>
          </view>
          <text class="kda">{{ kda(p) }}</text>
          <text class="cs">{{ stat(p.cs) }}</text>
        </view>
        <view v-if="rosterOnly && equipment" class="small muted worn">{{ gear(p) }}</view>
      </view>
    </view>
    <view class="note">只展示电脑端同步的数据，尚未提供的数值以「—」显示。</view>
  </view>
</template>

<script setup>
import { computed, ref } from 'vue'
import { relay, snapshot, phaseName } from '@/stores/relay.js'
import { item } from '@/features/mayhem/catalog.js'
import ScIcon from '@/components/ScIcon.vue'

defineProps({ rosterOnly: Boolean })

const equipment = ref(false)
const names = computed(() => new Map((snapshot.value?.mayhem?.shop || []).map(x => [x.id, x.name])))
const gear = player => Array.isArray(player.itemIds)
  ? player.itemIds.map(id => names.value.get(id) || item(id)?.name || '#' + id).join(' · ') || '尚未购买'
  : '装备暂未同步'
const stat = n => Number.isFinite(n) ? Math.floor(n) : '—'
const kda = player => [player.kills, player.deaths, player.assists].map(stat).join(' / ')
const playerLabel = player => [player.position, Number.isFinite(player.level) ? player.level + ' 级' : ''].filter(Boolean).join(' · ')
const gameVisible = computed(() => {
  const game = snapshot.value
  return game.phase === 'playing' || Number.isFinite(game.gameSeconds) || Number.isFinite(game.allyKills) || Number.isFinite(game.kills)
})
const gameClock = computed(() => {
  const seconds = snapshot.value.gameSeconds
  if (!Number.isFinite(seconds)) return '—'
  return [Math.floor(seconds / 60), seconds % 60].map(n => String(n).padStart(2, '0')).join(':')
})
const teams = computed(() => {
  const roster = snapshot.value.players
  if (!Array.isArray(roster)) return []
  const group = roster.slice(0, 16).filter(Boolean)
  return [
    { label: '我方', color: 'blue', players: group.filter(p => p.ally === true) },
    { label: '敌方', color: 'red', players: group.filter(p => p.ally === false) }
  ].filter(team => team.players.length)
})
</script>

<style scoped>
.score { text-align:center; padding:18px; background:linear-gradient(110deg,#1d314b,#171f2e 43%,#211f2b 58%,#39222f); }
.phase { gap:6px; justify-content:center; font-size:12px; color:#b5bfd2; }
.phase-name { font-size:22px; font-weight:700; margin:4px 0; }
.sides { margin:20px 0 0; }
.blue { color:var(--blue); }
.red { color:var(--red); }
.total { font-size:34px; font-weight:700; }
.clock { font-size:18px; font-weight:600; }
.player { margin-top:16px; border-top:1px solid var(--line); padding-top:14px; text-align:left; }
.label { gap:8px; font-weight:600; }
.metrics { margin-top:14px; text-align:left; font-size:17px; font-weight:600; gap:24px; }
.metrics .small { margin-top:2px; font-weight:400; }
.table { margin-top:12px; }
.heading,.member { padding:10px 15px; gap:4px; }
.stats { gap:4px; }
.items-toggle { min-height:40px; }
.worn { margin-top:5px; }
.member { border-top:1px solid var(--line); }
.kda { width:38%; text-align:center; white-space:nowrap; }
.cs { width:14%; text-align:right; }
.self { background:rgba(100,228,202,.065); }
.self-badge { margin-left:6px; padding:0 4px; border-radius:4px; background:var(--tint); font-size:11px; flex:none; }
@media(max-width:359px) {
  .metrics { gap:12px; font-size:15px; }
  .member { font-size:13px; }
}
</style>
