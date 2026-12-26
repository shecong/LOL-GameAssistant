<template>
  <view>
    <view class="panel summary numeric">
      <view class="between">
        <view>
          <view class="muted small">{{ mode }} · 近 {{ matches.length }} 场胜率</view>
          <view class="rate">{{ summary.rate }}<text v-if="matches.length" class="percent">%</text></view>
        </view>
        <view class="row results">
          <text class="wins">{{ summary.wins }} 胜</text>
          <text class="losses">{{ matches.length - summary.wins }} 负</text>
        </view>
      </view>
      <view class="row streak">
        <view v-for="match in matches" :key="match.id" class="segment" :class="{ loss: !match.win }" />
      </view>
      <view class="row metrics">
        <view class="metric">
          <view class="metric-value">{{ summary.kda }}</view>
          <text class="muted small">综合 KDA</text>
        </view>
        <view class="metric">
          <view class="metric-value">{{ summary.cs }}</view>
          <text class="muted small">场均补刀</text>
        </view>
        <view class="metric">
          <view class="metric-value">{{ summary.damage }}</view>
          <text class="muted small">场均伤害</text>
        </view>
      </view>
    </view>

    <view class="row filters">
      <button v-for="item in modes" :key="item" class="chip" :class="{ active: mode === item }" @tap="mode = item">
        {{ item }}
      </button>
    </view>
    <view v-if="matches.length" class="panel">
      <MatchRow v-for="match in matches" :key="match.id" :match="match" />
    </view>
    <view v-else class="panel empty muted">最近没有{{ mode === '全部' ? '' : mode }}对局</view>
  </view>
</template>

<script setup>
import { computed, ref } from 'vue'
import { current } from '@/stores/companion.js'
import MatchRow from '@/components/MatchRow.vue'

const modes = ['全部', '排位', '匹配', '大乱斗']
const mode = ref('全部')
const matches = computed(() => {
  const history = current.value?.history || []
  return mode.value === '全部' ? history : history.filter(match => match.mode === mode.value)
})
const summary = computed(() => {
  const list = matches.value
  if (!list.length) return { wins: 0, rate: '—', kda: '—', cs: '—', damage: '—' }

  const total = key => list.reduce((sum, match) => sum + match[key], 0)
  const wins = list.filter(match => match.win).length
  return {
    wins,
    rate: Math.round(wins / list.length * 100),
    kda: ((total('kills') + total('assists')) / Math.max(1, total('deaths'))).toFixed(2),
    cs: Math.round(total('cs') / list.length),
    damage: Math.round(total('damage') / list.length).toLocaleString('en-US')
  }
})
</script>

<style scoped>
.summary {
  padding: 18px;
  background-image: linear-gradient(115deg, rgba(100, 228, 202, 0.08), transparent 68%);
}
.rate {
  margin-top: 3px;
  color: var(--mint);
  font-size: 36px;
  line-height: 42px;
  font-weight: 700;
}
.percent { margin-left: 2px; font-size: 22px; }
.results { align-self: flex-end; padding-bottom: 7px; font-size: 15px; font-weight: 600; }
.wins { color: var(--mint); }
.losses { margin-left: 14px; color: var(--red); }
.streak { margin: 12px 0 18px; }
.segment { flex: 1; height: 7px; border-radius: 2px; background: var(--mint); }
.segment + .segment { margin-left: 4px; }
.segment.loss { background: var(--red); }
.metric { flex: 1; text-align: center; }
.metric + .metric { border-left: 1px solid var(--line); }
.metric-value { margin-bottom: 3px; font-size: 18px; line-height: 22px; font-weight: 600; }
.filters { margin: 20px 0 12px; }
.chip + .chip { margin-left: 8px; }
.empty { padding: 36px 0; text-align: center; font-size: 14px; }
</style>
