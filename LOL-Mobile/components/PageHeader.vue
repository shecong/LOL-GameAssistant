<template>
  <ReadyPrompt v-if="demoMode" />
  <view class="between head">
    <view class="row">
      <button v-if="back" class="row back" aria-label="返回" @tap="goBack">
        <ScIcon name="back" :size="22" color="#f3f6fc" />
      </button>
      <image v-else-if="brand" class="brand" src="/static/sc-icon.png" mode="aspectFit" />
      <text class="title" :class="{ compact: back }">{{ title }}</text>
      <text class="demo">演示</text>
    </view>
    <button v-if="!back" class="row connection" @tap="openDevice">
      <ScIcon name="desktop" :size="16" :color="current ? '#64e4ca' : '#9ba9be'" />
      <text :class="current ? 'mint' : 'muted'">{{ status }}</text>
      <ScIcon name="chevron-right" :size="13" />
    </button>
  </view>
</template>

<script setup>
import { onMounted } from 'vue'
import { demoMode, showRelay } from '@/stores/relay.js'
import ScIcon from './ScIcon.vue'
import ReadyPrompt from './ReadyPrompt.vue'
import { current, status } from '@/stores/companion.js'
import { openDevice, goBack } from '@/services/navigation.js'
defineProps({ title: String, back: Boolean, brand: Boolean })
// H5 直接打开或刷新旧的演示子页时，返回真实连接入口。
onMounted(() => {
  if (!demoMode.value) showRelay()
})
</script>

<style scoped>
.head { height: 70px; }
.title { font-size:22px; font-weight:700; letter-spacing:.2px; }
.compact { font-size:19px; }
.brand { width:34px; height:34px; margin-right:7px; }
.demo { margin-left:8px; font-size:10px; color:#a8b8ce; border:1px solid #3a4454; padding:1px 5px; border-radius:5px; }
.connection { gap:6px; font-size:12px; min-height:44px; }
.back { width:40px; height:44px; margin-left:-6px; }
</style>
