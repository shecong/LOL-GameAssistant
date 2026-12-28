<template>
  <view>
    <view v-if="current" class="panel row profile">
      <image class="emblem" src="/static/diamond.png" mode="aspectFit" />
      <view>
        <view class="player">{{ current.profile.name }}</view>
        <view class="rank">{{ current.profile.rank }} · {{ current.profile.lp }} 胜点</view>
        <view class="small muted">{{ current.profile.region }} · 单双排位</view>
      </view>
    </view>
    <view class="panel group">
      <button class="row action" @tap="openDevice">
        <ScIcon name="desktop" :size="20" color="#64e4ca" />
        <view class="grow">
          <view>{{ companion.session.paired ? deviceName : '绑定电脑' }}</view>
          <view class="small muted subline">{{ current ? '演示阶段 · ' + phases[current.phase] : '管理演示连接' }}</view>
        </view>
        <text class="small" :class="current ? 'mint' : 'muted'">{{ status }}</text>
        <ScIcon name="chevron-right" :size="16" />
      </button>
      <button class="row action" @tap="openRewards">
        <ScIcon name="gift" color="#ffd18d" />
        <text class="grow">奖励领取</text>
        <text class="small muted">{{ !current ? '未连接' : pendingCount ? pendingCount + ' 组待领取' : '领取记录' }}</text>
        <ScIcon name="chevron-right" :size="16" />
      </button>
      <button class="row action" @tap="openHistory">
        <ScIcon name="history" color="#77bbff" />
        <text class="grow">历史战绩</text>
        <ScIcon name="chevron-right" :size="16" />
      </button>
    </view>
    <view class="section">
      <view class="section-head"><text class="section-title">本机偏好</text></view>
      <view class="panel">
        <button class="row action" @tap="openRunes">
          <ScIcon name="rune" color="#c6a5ff" />
          <text class="grow">符文配置</text>
          <text class="small muted">{{ personalRunes.length }} 套个人方案</text>
          <ScIcon name="chevron-right" :size="16" />
        </button>
        <button class="row action" @tap="emit('go','skins','favorites')">
          <ScIcon name="heart" color="#ff8392" />
          <text class="grow">我的收藏</text>
          <text class="muted">{{ favorites.length }}</text>
          <ScIcon name="chevron-right" :size="16" />
        </button>
        <button class="row action" @tap="emit('go','skins','preferred')">
          <ScIcon name="star" color="#ffd18d" />
          <text class="grow">首选皮肤</text>
          <text class="muted">{{ Object.keys(companion.preferred).length }}</text>
          <ScIcon name="chevron-right" :size="16" />
        </button>
      </view>
    </view>
    <view class="panel group">
      <button class="row action" @tap="showPrivacy = !showPrivacy">
        <ScIcon name="shield" color="#77bbff" />
        <text class="grow">数据与隐私</text>
        <ScIcon name="chevron-right" :class="{ expanded: showPrivacy }" :size="16" />
      </button>
      <view v-if="showPrivacy" class="explanation">
        账号、战绩、库存和余额均为示例。匹配、换肤、领取和兑换只在本机模拟，不会访问电脑或游戏账号。解绑后仍会保留本机偏好、个人符文方案及演示领取和兑换记录。
      </view>
    </view>
    <view class="footer small muted">
      <view>sc助手 · 手机伴侣 · v0.5.1</view>
      <view>非官方社区工具，与 Riot Games 或腾讯无隶属关系。</view>
      <view class="notice">sc助手 isn't endorsed by Riot Games and doesn't reflect the views or opinions of Riot Games or anyone officially involved in producing or managing Riot Games properties. Riot Games, and all associated properties are trademarks or registered trademarks of Riot Games, Inc.</view>
    </view>
  </view>
</template>

<script setup>
import { ref } from 'vue'
import ScIcon from '@/components/ScIcon.vue'
import { current, companion, favorites, status, phases, deviceName } from '@/stores/companion.js'
import { pendingCount } from '@/stores/rewards.js'
import { personalRunes } from '@/stores/runes.js'
import { openDevice, openRewards, openHistory, openRunes } from '@/services/navigation.js'
const emit = defineEmits(['go'])
const showPrivacy = ref(false)
</script>

<style scoped>
.profile { padding:20px 16px; gap:15px; background:radial-gradient(ellipse at 20% 40%,#203f62,transparent 55%),linear-gradient(120deg,#162133,#1c2638); }
.emblem { width:85px; height:85px; }
.player { font-size:21px; font-weight:650; }
.rank { margin:6px 0 3px; color:#acd4ff; font-weight:500; }
.group { margin-top:16px; }
.group:first-child { margin-top:0; }
.action { width:100%; gap:12px; min-height:58px; padding:14px 16px; text-align:left; font-size:15px; }
.action + .action { border-top:1px solid var(--line); }
.subline { margin-top:4px; }
.expanded { transform:rotate(90deg); }
.explanation { margin:0 16px 16px; color:var(--muted); line-height:1.75; font-size:13px; }
.footer { text-align:center; margin:26px 4px 4px; line-height:1.9; }
.notice { font-size:11px; line-height:1.55; margin:10px auto 0; max-width:420px; }
</style>
