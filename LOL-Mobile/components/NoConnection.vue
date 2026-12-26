<template>
  <view class="panel offline">
    <ScIcon :size="38" name="desktop" color="#77bbff" />
    <view class="section-title">{{ companion.session.paired ? '电脑已离线' : '尚未绑定电脑' }}</view>
    <view class="muted">请先连接演示电脑，再使用联动功能。</view>
    <button class="primary" @tap="openDevice">管理连接</button>
  </view>
</template>
<script setup>
import ScIcon from './ScIcon.vue'
import { companion } from '@/stores/companion.js'
import { openDevice } from '@/services/navigation.js'
</script>
<style scoped>
.offline { padding:36px 24px; text-align:center; }
.section-title { margin:14px 0 6px; }
.primary { margin:26px auto 0; max-width:220px; }
</style>
