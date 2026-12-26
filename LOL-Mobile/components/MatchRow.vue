<template>
  <button class="match-row row" hover-class="match-pressed" @tap="openMatch(match.id)">
    <image class="hero-icon" :src="portrait(match.hero)" mode="aspectFill" />
    <view class="grow">
      <view class="row match-title">
        <text :class="match.win ? 'won' : 'lost'">{{ match.win ? '胜利' : '失败' }}</text>
        <text class="hero-name truncate">{{ champion(match.hero) }}</text>
      </view>
      <view class="match-meta muted numeric truncate">{{ match.mode }} · {{ match.when }}</view>
    </view>
    <view class="score numeric">
      <view class="match-title">
        <text>{{ match.kills }}</text><text class="separator">/</text><text>{{ match.deaths }}</text><text class="separator">/</text><text>{{ match.assists }}</text>
      </view>
      <view class="match-meta muted">{{ match.duration }}</view>
    </view>
    <ScIcon name="chevron-right" :size="16" color="#8f9cb2" />
  </button>
</template>

<script setup>
import ScIcon from '@/components/ScIcon.vue'
import { champion, portrait } from '@/data/catalog.js'
import { openMatch } from '@/services/navigation.js'

defineProps({ match: { type: Object, required: true } })
</script>

<style scoped>
.match-row {
  width: 100%;
  height: 66px;
  padding: 0 12px 0 14px;
  text-align: left;
}
.match-row + .match-row { border-top: 1px solid var(--line); }
.match-pressed { background-color: rgba(255, 255, 255, 0.04); }
.hero-icon {
  flex-shrink: 0;
  width: 40px;
  height: 40px;
  margin-right: 11px;
  border-radius: 12px;
  background-color: var(--bg);
}
.match-title { font-size: 14px; font-weight: 600; line-height: 20px; }
.won { color: var(--mint); }
.lost { color: var(--red); }
.hero-name { margin-left: 8px; font-weight: 500; }
.match-meta { margin-top: 3px; font-size: 12px; line-height: 17px; }
.score { margin: 0 7px; text-align: right; white-space: nowrap; }
.separator { margin: 0 4px; color: var(--muted); font-weight: 400; }
@media (max-width: 355px) {
  .match-row { padding: 0 8px 0 11px; }
  .hero-icon { width: 36px; height: 36px; margin-right: 8px; }
  .match-meta { font-size: 11px; }
  .score { margin: 0 4px; }
  .separator { margin: 0 3px; }
}
</style>
