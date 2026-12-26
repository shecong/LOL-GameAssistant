<template>
  <view class="screen detail">
    <PageHeader title="对局详情" back />
    <NoConnection v-if="!current" />
    <view v-else-if="match" class="numeric">
      <view class="panel result" :class="{ defeat: !match.win }">
        <view class="row">
          <image class="portrait" :src="portrait(match.hero)" mode="aspectFill" />
          <view class="identity">
            <view class="hero-name">{{ champion(match.hero) }}</view>
            <view class="small muted">{{ match.mode }} · {{ match.when }}</view>
          </view>
          <view class="outcome">
            <view class="outcome-text">{{ match.win ? '胜利' : '失败' }}</view>
            <view class="small muted">{{ match.duration }}</view>
          </view>
        </view>
        <view class="row scores">
          <view class="ratio">
            <view class="ratio-value">{{ kda }}</view>
            <text class="small muted">KDA</text>
          </view>
          <view class="score">
            <view class="score-value">{{ match.kills }}</view>
            <text class="small muted">击杀</text>
          </view>
          <view class="score">
            <view class="score-value">{{ match.deaths }}</view>
            <text class="small muted">死亡</text>
          </view>
          <view class="score">
            <view class="score-value">{{ match.assists }}</view>
            <text class="small muted">助攻</text>
          </view>
        </view>
      </view>

      <view class="section-title heading">个人表现</view>
      <view class="panel performance">
        <view class="row metric-head muted small">
          <text class="label">数据</text>
          <text class="stat">总计</text>
          <text class="stat">每分钟</text>
        </view>
        <view v-for="stat in metrics" :key="stat.name" class="row metric">
          <text class="label">{{ stat.name }}</text>
          <text class="stat">{{ stat.total }}</text>
          <text class="stat muted">{{ stat.perMinute }}</text>
        </view>
      </view>
      <view class="panel participation">
        <view class="between">
          <text class="label">参团率</text>
          <text class="participation-value">{{ participationRate }}</text>
        </view>
        <view class="track">
          <view class="fill" :style="{ width: match.teamKills ? participationRate : '0%' }" />
        </view>
        <view class="between small muted">
          <text>参与击杀 {{ match.kills + match.assists }}</text>
          <text>团队击杀 {{ match.teamKills }}</text>
        </view>
      </view>
    </view>
    <view v-else class="panel unavailable muted">未找到这场对局</view>
  </view>
</template>

<script setup>
import { computed, ref } from 'vue'
import { onLoad } from '@dcloudio/uni-app'
import PageHeader from '@/components/PageHeader.vue'
import NoConnection from '@/components/NoConnection.vue'
import { current } from '@/stores/companion.js'
import { champion, portrait } from '@/data/catalog.js'
import { participation } from '@/data/metrics.js'

const id = ref('')
onLoad(query => { id.value = query.id })
const match = computed(() => current.value?.history.find(item => item.id === id.value))

const kda = computed(() => {
  const { kills, deaths, assists } = match.value
  return ((kills + assists) / Math.max(1, deaths)).toFixed(2)
})
const participationRate = computed(() => participation(match.value, match.value.teamKills))
const metrics = computed(() => {
  const { duration, damage, gold, cs } = match.value
  const [minutes, seconds] = duration.split(':').map(Number)
  const elapsed = minutes + seconds / 60
  const metric = (name, value, decimals = 0) => ({
    name,
    total: value.toLocaleString('en-US'),
    perMinute: elapsed > 0 ? (value / elapsed).toFixed(decimals) : '—'
  })
  return [metric('英雄伤害', damage), metric('获得金币', gold), metric('补刀', cs, 1)]
})
</script>

<style scoped>
.result {
  padding: 18px;
  background-image: linear-gradient(120deg, rgba(100, 228, 202, 0.12), transparent 68%);
}
.result.defeat { background-image: linear-gradient(120deg, rgba(255, 131, 146, 0.12), transparent 68%); }
.portrait { width: 56px; height: 56px; border-radius: 16px; background: var(--bg); }
.identity { flex: 1; margin-left: 13px; }
.hero-name { margin-bottom: 5px; font-size: 19px; font-weight: 600; }
.outcome { text-align: right; }
.outcome-text { margin-bottom: 3px; color: var(--mint); font-size: 21px; font-weight: 700; }
.defeat .outcome-text { color: var(--red); }
.scores { margin-top: 19px; padding-top: 16px; border-top: 1px solid var(--line); }
.ratio { flex: 1.4; border-right: 1px solid var(--line); }
.score { flex: 1; text-align: center; }
.ratio-value, .score-value { margin-bottom: 3px; font-size: 21px; font-weight: 600; line-height: 30px; }
.ratio-value { font-size: 25px; }
.heading { margin: 24px 0 12px; }
.performance { padding: 0 18px; }
.metric-head { height: 40px; }
.metric { height: 51px; border-top: 1px solid var(--line); font-size: 15px; }
.label { flex: 1.2; }
.metric .label, .participation .label { font-size: 14px; }
.stat { flex: 1; text-align: right; }
.metric .stat { font-weight: 600; }
.participation { margin-top: 12px; padding: 17px 18px; }
.participation-value { color: var(--mint); font-size: 19px; font-weight: 600; }
.track { height: 7px; margin: 13px 0 10px; background: var(--line); border-radius: 6px; overflow: hidden; }
.fill { height: 100%; background: var(--mint); border-radius: 6px; }
.unavailable { padding: 36px 0; text-align: center; font-size: 14px; }
</style>
