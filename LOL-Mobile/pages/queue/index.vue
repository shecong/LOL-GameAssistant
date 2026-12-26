<template>
  <view class="screen detail">
    <PageHeader title="匹配控制" back />
    <NoConnection v-if="!current" />
    <template v-else>
      <view v-if="inLobby || searching || ready" class="panel stage">
        <image class="backdrop mirrored" :src="splash('Ahri_17')" mode="aspectFill" />
        <view class="fog" />
        <view class="stage-info">
          <view class="row phase-line">
            <view class="dot" />{{ inLobby ? '等待匹配' : phases[phase] }}
          </view>
          <view class="headline numeric">{{ searching ? clock : current.queue }}</view>
          <view class="sub">{{ current.profile.region }} · 召唤师峡谷</view>
          <view class="row identity">
            <image src="/static/diamond.png" class="rank" mode="aspectFit" />
            <view>
              <view class="who">{{ current.profile.name }}</view>
              <view class="muted small">{{ current.profile.rank }} · 单双排位</view>
            </view>
          </view>
        </view>
      </view>
      <template v-if="inLobby">
        <view class="section">
          <view class="section-head">
            <text class="section-title">游戏模式</text>
            <text class="small muted">召唤师峡谷 · 5v5</text>
          </view>
          <view class="row modes">
            <button v-for="mode in queues" :key="mode.name" class="mode grow"
              :class="{picked: current.queue === mode.name}" :aria-pressed="current.queue === mode.name"
              @tap="chooseMode(mode.name)">
              <text class="mode-title">{{ mode.name }}</text>
              <text class="muted small">{{ mode.caption }}</text>
            </button>
          </view>
        </view>
        <view class="section">
          <view class="section-head">
            <text class="section-title">分路偏好</text>
            <text class="small muted">选择相同位置将互换</text>
          </view>
          <view class="panel preferences">
            <view v-for="slot in slots" :key="slot.id" class="row roles">
              <text class="muted small slot-title">{{ slot.name }}</text>
              <button v-for="role in positions" :key="role.name" class="role grow"
                :aria-label="slot.name + role.name" :aria-pressed="current[slot.id] === role.name"
                :class="{ chosen: current[slot.id] === role.name }" @tap="choosePosition(slot.id,role.name)">
                <ScIcon :name="role.icon" :color="current[slot.id] === role.name ? '#64e4ca' : '#9ba9be'" :size="20" />
                <text>{{ role.name }}</text>
              </button>
            </view>
          </view>
        </view>
        <view v-if="queueNote" class="feedback small">{{ queueNote }}</view>
        <button class="primary action" @tap="startSearch">
          <ScIcon name="queue" :size="20" color="#113831" />开始匹配
        </button>
        <view class="note">本机模拟匹配。约 8 秒后弹出确认，接受后进入阿狸选人演示。</view>
      </template>
      <view v-else-if="searching || ready" class="panel waiting section">
        <view class="section-title">{{ ready ? '等待接受' : '正在寻找对局' }}</view>
        <view class="muted small">{{ current.queue }} · 首选{{ current.position }} · 次选{{ current.alternate }}</view>
        <view class="progress"><view :style="{width: progress + '%'}" /></view>
        <button v-if="searching" class="secondary" @tap="cancelSearch">取消匹配</button>
        <view class="note">可在手机伴侣内切换页面，找到对局后会弹出确认。</view>
      </view>

      <template v-else-if="current.draftHero">
        <view class="panel stage">
          <image class="backdrop" :src="splash(equipped.id)" mode="aspectFill" />
          <view class="fog" />
          <view class="stage-info">
            <view class="row phase-line"><view class="dot" />选人准备</view>
            <view class="headline">{{ champion(activeHero) }}</view>
            <view class="sub">{{ current.queue }} · {{ current.position }}</view>
          </view>
        </view>
        <view class="section">
          <view class="section-head"><text class="section-title">本局配置</text></view>
          <view class="panel">
            <button class="row setup" @tap="openRunes">
              <ScIcon name="rune" color="#baaaff" />
              <view class="grow">符文配置</view>
              <text class="muted truncate">{{ appliedRuneName || '使用默认方案' }}</text>
              <ScIcon name="chevron-right" :size="16" />
            </button>
            <button class="row setup" @tap="openWardrobe()">
              <ScIcon name="skins" color="#64e4ca" />
              <view class="grow">英雄换肤</view>
              <text class="muted truncate">{{ equipped.name }}</text>
              <ScIcon name="chevron-right" :size="16" />
            </button>
          </view>
        </view>
        <button class="primary action" @tap="startGame">进入演示对局<ScIcon name="arrow" color="#113831" /></button>
        <button class="leave" @tap="returnToLobby">返回大厅</button>
      </template>

      <view v-else class="panel waiting">
        <image class="player" :src="portrait(activeHero || current.result?.hero)" />
        <view class="section-title">{{ current.game ? '演示对局进行中' : '本局已结束' }}</view>
        <view class="muted">{{ current.queue }} · {{ current.position }}</view>
        <button v-if="current.game" class="primary action" @tap="openBattle">查看实时对局</button>
        <button v-else-if="current.result" class="primary action" @tap="openMatch(current.result.id)">查看结算</button>
        <button class="secondary restart" @tap="returnToLobby">返回大厅重新匹配</button>
      </view>
    </template>
  </view>
</template>

<script setup>
import { computed } from 'vue'
import { onShow } from '@dcloudio/uni-app'
import PageHeader from '@/components/PageHeader.vue'
import ScIcon from '@/components/ScIcon.vue'
import NoConnection from '@/components/NoConnection.vue'
import { current, activeHero, equipped, phases, refreshLive } from '@/stores/companion.js'
import { queues, positions } from '@/data/queues.js'
import { champion, portrait, splash } from '@/data/catalog.js'
import { appliedRuneName } from '@/stores/runes.js'
import { phase, searching, ready, clock, progress, chooseMode, choosePosition,
  startSearch, cancelSearch, enterMatch, returnToLobby, queueNote } from '@/stores/queue.js'
import { openRunes, openWardrobe, openMatch, openBattle } from '@/services/navigation.js'

const slots = [{ id:'position', name:'首选' }, { id:'alternate', name:'次选' }]
const inLobby = computed(() => phase.value === 'lobby')
onShow(refreshLive)
function startGame() {
  enterMatch()
  if (current.value?.game) openBattle()
}
</script>

<style scoped>
.stage { position:relative; background:#1a2634; isolation:isolate; }
.backdrop, .fog { position:absolute; width:100%; height:100%; top:0; left:0; }
.mirrored { transform:scaleX(-1); }
.fog { background:linear-gradient(90deg,rgba(9,17,30,.94),rgba(9,17,30,.35) 60%,transparent),linear-gradient(0deg,#101b2b,transparent 63%); }
.stage-info { position:relative; padding:19px 20px; min-height:170px; }
.phase-line { gap:7px; font-size:12px; font-weight:600; color:var(--mint); }
.headline { margin:12px 0 2px; font-weight:700; font-size:27px; letter-spacing:.5px; }
.sub { font-size:13px; color:#cfdae8; }
.identity { gap:7px; margin:15px 0 0 -4px; }
.rank { width:42px; height:42px; }
.who { font-size:14px; font-weight:650; }
.modes { gap:8px; }
.mode { display:flex; align-items:center; flex-direction:column; gap:3px; background:var(--panel); padding:13px 2px; border:1px solid var(--line); border-radius:14px; }
.mode-title { font-weight:600; font-size:14px; }
.picked { background:var(--tint); border-color:rgba(100,228,202,.55); }
.picked .mode-title, .chosen { color:var(--mint); }
.preferences { padding:0 11px; }
.roles { gap:3px; padding:10px 0; }
.roles + .roles, .setup + .setup { border-top:1px solid var(--line); }
.slot-title { margin-right:7px; }
.role { display:flex; flex-direction:column; justify-content:center; align-items:center; gap:5px; height:58px; border-radius:10px; color:var(--muted); font-size:12px; }
.role.chosen { background:var(--tint); color:var(--mint); font-weight:600; }
.action { margin-top:22px; }
.action, .setup { gap:10px; }
.note, .feedback, .waiting, .leave { text-align:center; }
.feedback { margin-top:16px; color:var(--gold); }
.waiting { padding:26px 18px; }
.waiting .section-title { margin-bottom:6px; }
.progress { height:4px; border-radius:4px; background:var(--surface); overflow:hidden; margin:20px 0; }
.progress view { height:100%; background:var(--mint); transition:width .25s; }
.setup { width:100%; padding:18px 16px; text-align:left; }
.setup .muted { max-width:50%; font-size:13px; }
.leave { height:48px; margin:6px auto 0; min-width:120px; color:var(--muted); }
.player { width:64px; height:64px; margin:0 auto 16px; border-radius:18px; }
.restart { margin-top:10px; }
</style>
