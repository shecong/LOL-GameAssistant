<template>
  <view v-if="ready && current" class="veil" @touchmove.stop.prevent>
    <view class="prompt panel" role="dialog" aria-label="找到演示对局">
      <view class="ring row" :style="{ background: ring }">
        <view class="inside numeric">{{ remaining }}<text>秒</text></view>
      </view>
      <view class="title">找到对局<text class="compact numeric"> · {{ remaining }} 秒</text></view>
      <view class="sub">{{ current.queue }} · 召唤师峡谷 · {{ current.position }}</view>
      <view class="actions row">
        <button class="secondary" @tap="respond(false)">拒绝</button>
        <button class="primary grow" @tap="respond(true)">接受对局</button>
      </view>
      <view class="note">演示确认 · 超时将返回大厅</view>
    </view>
  </view>
</template>

<script setup>
import { computed } from 'vue'
import { current } from '@/stores/companion.js'
import { ready, remaining, answerReady, readySeconds } from '@/stores/queue.js'
import { openQueue } from '@/services/navigation.js'

const ring = computed(() => 'conic-gradient(' + (remaining.value <= 5 ? '#ffd18d' : '#64e4ca') +
  ' ' + remaining.value / readySeconds * 360 + 'deg, #344250 0)')
function respond(accept) {
  if (!answerReady(accept)) {
    uni.showToast({ title: '匹配确认已失效', icon: 'none' })
    return
  }
  if (!accept) {
    uni.showToast({ title: '已返回演示大厅', icon: 'none' })
    return
  }
  // 接受匹配时保留正在编辑的符文页，直接在原页进入选人状态。
  const pages = getCurrentPages()
  if (pages[pages.length - 1]?.route === 'pages/runes/index') {
    uni.showToast({ title: '进入选人，可应用符文', icon: 'none' })
  } else openQueue()
}
</script>

<style scoped>
.veil { position:fixed; z-index:999; inset:0; display:flex; align-items:center; justify-content:center; padding:16px; background:rgba(3,8,16,.82); }
.prompt { max-width:370px; width:100%; padding:28px 21px 18px; text-align:center; background:radial-gradient(ellipse at top,#234b4d,transparent 75%),#151d29; border:1px solid rgba(100,228,202,.26); }
.ring { height:104px; width:104px; margin:0 auto; justify-content:center; border-radius:50%; box-shadow:0 0 0 7px rgba(100,228,202,.05); }
.inside { width:94px; height:94px; border-radius:50%; background:#182c35; font-size:38px; font-weight:700; line-height:94px; }
.inside text { font-size:13px; color:#b0c3ce; margin-left:3px; }
.title { font-weight:700; font-size:24px; margin:18px 0 3px; }
.sub { color:#c3cfe1; font-size:13px; }
.actions { gap:12px; margin-top:23px; }
.secondary { width:32%; }
.compact { display:none; }
@media(max-height:420px){ .ring {display:none} .title {margin-top:0} .prompt {padding:14px} .compact {display:inline} }
</style>
