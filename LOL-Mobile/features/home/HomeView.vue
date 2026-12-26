<template>
  <button class="row actual" @tap="showRelay">
    <ScIcon name="desktop" color="#64e4ca" :size="18" />
    <text class="grow">切换到真实设备连接</text>
    <ScIcon name="chevron-right" color="#64e4ca" :size="15" />
  </button>
  <NoConnection v-if="!current" />
  <template v-else>
    <button v-if="game" class="hero" aria-label="查看当前对局" @tap="emit('go', 'battle')">
      <image class="cover" :src="splash(game.skinId)" mode="aspectFill" />
      <view class="veil" />
      <view class="hero-body">
        <view class="row live-tag numeric"><view class="dot" />{{ liveFeed.paused ? '演示暂停' : '对局中' }}<text class="time">{{ game.time }}</text></view>
        <view class="hero-title">{{ game.me.title || champion(game.me.hero) }}</view>
        <view class="subtitle">{{ game.queue }} · {{ game.me.role }}</view>
        <view class="row metrics numeric">
          <view class="grow">
            <view class="value">{{ game.me.kills }} / {{ game.me.deaths }} / {{ game.me.assists }}</view>
            <view class="caption">K / D / A</view>
          </view>
          <view class="metric"><view class="value">{{ game.me.cs }}</view><view class="caption">补刀</view></view>
          <view class="metric"><view class="value">{{ participation(game.me, teamKills(game.allies)) }}</view><view class="caption">参团率</view></view>
          <view class="row cta"><ScIcon name="arrow" color="#113831" :size="18" /></view>
        </view>
      </view>
    </button>
    <view v-else class="hero">
      <image class="cover" :class="{ lobby: !current.draftHero }" :src="splash(equipped?.id || 'Ahri_17')" mode="aspectFill" />
      <view class="veil" />
      <view class="hero-body">
        <view class="row live-tag"><view class="dot" />{{ phases[current.phase] }} · {{ current.queue }}</view>
        <template v-if="current.result">
          <view class="hero-title">{{ current.result.win ? '胜利' : '失败' }} · {{ champion(current.result.hero) }}</view>
          <view class="subtitle numeric">{{ current.result.kills }} / {{ current.result.deaths }} / {{ current.result.assists }} · {{ current.result.duration }}</view>
          <view class="row phase-actions">
            <button class="primary" @tap="openMatch(current.result.id)">查看结算</button>
            <button class="secondary" @tap="returnToLobby">返回大厅</button>
          </view>
        </template>
        <template v-else-if="current.draftHero">
          <view class="hero-title">{{ champion(current.draftHero) }} · {{ current.position }}</view>
          <view class="subtitle">{{ appliedRuneName || '默认符文' }} · {{ equipped?.name }}</view>
          <view class="row phase-actions">
            <button class="primary" @tap="openQueue">选人准备 <ScIcon name="arrow" color="#113831" :size="16" /></button>
            <button class="secondary" @tap="openRunes">配符文</button>
          </view>
        </template>
        <template v-else-if="searching || ready">
          <view class="hero-title numeric">{{ ready ? '找到对局' : clock }}</view>
          <view class="subtitle">首选{{ current.position }} · 次选{{ current.alternate }}</view>
          <view class="row phase-actions">
            <button class="primary" @tap="openQueue">查看匹配</button>
            <button v-if="searching" class="secondary" @tap="cancelSearch">取消匹配</button>
          </view>
        </template>
        <template v-else>
          <view class="hero-title">{{ current.profile.name }}</view>
          <view class="subtitle">{{ current.profile.region }} · {{ current.profile.rank }}</view>
          <view class="row phase-actions">
            <button class="primary" @tap="openQueue">
              <ScIcon name="queue" color="#113831" :size="18" />匹配控制
            </button>
            <button class="secondary" @tap="previewMatch">体验对局</button>
          </view>
        </template>
      </view>
    </view>
  </template>

  <view class="section">
    <view class="section-head">
      <text class="section-title">常用工具</text>
      <button class="link" @tap="emit('go','tools')">工具箱<ScIcon name="chevron-right" :size="14" /></button>
    </view>
    <view class="panel shortcuts">
      <button class="shortcut" @tap="openRunes">
        <view class="icon row violet"><ScIcon name="rune" :size="23" color="#c6a5ff" /></view>
        符文配置
      </button>
      <button class="shortcut" @tap="equipped ? openWardrobe() : emit('go', 'skins')">
        <view class="icon row jade"><ScIcon name="skins" :size="22" color="#64e4ca" /></view>
        英雄换肤
      </button>
      <button class="shortcut" @tap="openRewards">
        <view class="icon row gold">
          <ScIcon name="gift" :size="22" color="#ffd18d" />
          <text v-if="pendingCount" class="count numeric">{{ pendingCount }}</text>
        </view>
        奖励领取
      </button>
      <button class="shortcut" @tap="openShop">
        <view class="icon row ice"><ScIcon name="shop" :size="22" color="#77bbff" /></view>
        魄罗商店
      </button>
    </view>
  </view>

  <view class="section">
    <view class="section-head">
      <text class="section-title">我的收藏</text>
      <button class="link" @tap="emit('go', 'skins', 'favorites')">全部收藏<ScIcon name="chevron-right" :size="14" /></button>
    </view>
    <view class="gallery">
      <button v-for="s in favorites.slice(0,3)" :key="s.id" class="card" @tap="openSkin(s.id)">
        <image class="skin" :src="splash(s.id)" mode="aspectFill" />
        <view class="fade" />
        <view class="label">
          <view class="truncate">{{ s.name }}</view>
          <view class="hero-name">{{ champion(s.hero) }}</view>
        </view>
      </button>
      <button v-if="favorites.length < 3" class="card add" @tap="emit('go','skins')">
        <ScIcon name="heart" :size="23" />
        <text>去收藏</text>
      </button>
    </view>
  </view>

  <view v-if="current" class="section">
    <view class="section-head">
      <text class="section-title">最近对局</text>
      <button class="link" @tap="openHistory">全部战绩<ScIcon name="chevron-right" :size="14" /></button>
    </view>
    <view class="panel">
      <MatchRow v-for="row in current.history.slice(0,3)" :key="row.id" :match="row" />
    </view>
  </view>
</template>

<script setup>
import { computed } from 'vue'
import { showRelay } from '@/stores/relay.js'
import { current, favorites, phases, liveFeed, equipped, simulate } from '@/stores/companion.js'
import { ready, searching, clock, cancelSearch, returnToLobby } from '@/stores/queue.js'
import { appliedRuneName } from '@/stores/runes.js'
import { pendingCount } from '@/stores/rewards.js'
import { openSkin, openMatch, openRewards, openWardrobe, openQueue, openRunes, openShop, openHistory } from '@/services/navigation.js'
import { splash, champion } from '@/data/catalog.js'
import { participation, teamKills } from '@/data/metrics.js'
import ScIcon from '@/components/ScIcon.vue'
import NoConnection from '@/components/NoConnection.vue'
import MatchRow from '@/components/MatchRow.vue'

const emit = defineEmits(['go'])
const game = computed(() => current.value?.game)
function previewMatch() {
  if (!current.value?.demo || current.value.phase !== 'lobby') return
  simulate('phase', 'playing')
  emit('go', 'battle')
}
</script>

<style scoped>
.actual { width:100%; gap:9px; min-height:44px; padding:0 14px; margin-bottom:14px; color:var(--mint); background:var(--tint); font-size:13px; border-radius:14px; text-align:left; }
.hero { display:block; width:100%; position:relative; border-radius:22px; background:#1a2334; overflow:hidden; text-align:left; }
.cover { position:absolute; width:118%; height:100%; top:0; left:0; }
.veil, .fade { position:absolute; inset:0; }
.veil { background: linear-gradient(0deg, #101827 1%, rgba(14,22,37,.85) 19%, rgba(14,22,37,.06) 64%),linear-gradient(90deg,rgba(9,17,33,.88),rgba(12,19,34,.4) 47%,transparent 82%); }
.hero-body { position:relative; min-height:224px; display:flex; align-items:flex-start; flex-direction:column; padding:18px 18px 17px; border-radius:22px; border:1px solid rgba(212,232,255,.14); }
.live-tag { background:rgba(9,30,40,.82); color:var(--mint); padding:5px 10px; border-radius:20px; font-weight:600; font-size:12px; gap:6px; }
.time { color:#edffff; padding-left:7px; border-left:1px solid #435765; line-height:12px; }
.hero-title { font-size:27px; letter-spacing:1px; font-weight:700; margin:17px 0 4px; line-height:1.3; }
.subtitle { color:#dae1ee; font-size:13px; }
.metrics { margin-top:auto; padding-top:18px; width:100%; }
.metric { width:24%; }
.value { font-size:19px; font-weight:650; line-height:1.45; }
.caption { color:#b7c4d7; font-size:11px; margin-top:2px; }
.cta { background:var(--mint); width:35px; height:35px; flex:none; border-radius:50%; justify-content:center; }
.cover.lobby { width:108%; transform:scaleX(-1); }
.phase-actions { margin-top:auto; gap:10px; padding-top:20px; }
.phase-actions button { min-height:44px; padding:0 16px; border-radius:13px; font-size:14px; }
.phase-actions .secondary { background:rgba(15,23,37,.63); border:1px solid rgba(216,233,255,.24); }
.shortcuts { display:flex; align-items:center; padding:14px 3px; }
.shortcut { flex:1; min-width:0; font-size:13px; font-weight:500; text-align:center; }
.icon { width:42px; height:42px; justify-content:center; margin:0 auto 8px; border-radius:14px; position:relative; }
.violet { background:rgba(198,165,255,.12); }
.jade { background:var(--tint); }
.gold { background:rgba(255,209,141,.12); }
.ice { background:rgba(119,187,255,.12); }
.count { position:absolute; top:-5px; right:-6px; min-width:19px; padding:0 4px; background:#ff9099; color:#29151a; border:2px solid var(--panel); line-height:16px; border-radius:12px; font-size:10px; font-weight:700; }
.gallery { display:grid; grid-template-columns:repeat(3,minmax(0,1fr)); gap:10px; }
.card { position:relative; overflow:hidden; border-radius:15px; text-align:left; height:clamp(126px,36vw,178px); background:var(--panel); isolation:isolate; }
.skin { width:100%; height:100%; }
.fade { background:linear-gradient(0deg,rgba(11,16,27,.98),rgba(11,16,27,.65) 26%,transparent 65%); }
.label { position:absolute; left:10px; right:8px; bottom:9px; font-size:13px; font-weight:600; }
.hero-name { color:#c7d2e3; font-weight:400; font-size:11px; margin-top:2px; }
.add { display:flex; flex-direction:column; align-items:center; justify-content:center; gap:7px; color:var(--muted); font-size:12px; }
@media(max-width:359px){ .hero-body { padding:15px; } .value { font-size:16px; } .gallery { gap:7px; } .label { left:7px; font-size:12px; } }
</style>
