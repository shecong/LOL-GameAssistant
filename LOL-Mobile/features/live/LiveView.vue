<template>
  <NoConnection v-if="!current" />
  <view v-else-if="game" class="numeric">
    <view class="panel score">
      <view class="small muted">{{ game.map }} · {{ game.queue }}</view>
      <view class="row sides">
        <view class="row side ally"><text>我方</text><text class="total">{{ allyKills }}</text></view>
        <view class="clock">
          <view class="row small" :class="paused ? 'gold' : 'mint'">
            <view class="dot" :class="{ active: !paused }" />
            {{ current.demo ? (paused ? '演示暂停' : '本地演示') : '对局中' }}
          </view>
          <view class="timer">{{ game.time }}</view>
        </view>
        <view class="row side rival"><text class="total">{{ rivalKills }}</text><text>敌方</text></view>
      </view>
      <view v-if="allyKills + rivalKills" class="row balance" aria-hidden="true">
        <view v-if="allyKills" class="bar ally" :style="{ flexGrow: allyKills }" />
        <view v-if="rivalKills" class="bar rival" :style="{ flexGrow: rivalKills }" />
      </view>
      <view v-if="current.demo" class="row controls small">
        <view class="row muted grow">
          <ScIcon name="clock" :size="14" />
          <text>{{ lastUpdate }}</text>
        </view>
        <button class="row toggle" @tap="toggleLivePause()">
          <view :class="paused ? 'play-mark' : 'pause-mark'" />
          {{ paused ? '继续演示' : '暂停演示' }}
        </button>
        <button class="refresh mint" @tap="refreshLive()">刷新</button>
      </view>
    </view>

    <view class="panel loadout">
      <view class="row">
        <image class="avatar" :src="portrait(game.me.hero)" mode="aspectFill" />
        <view class="grow">
          <view class="row">
            <text class="name">{{ champion(game.me.hero) }}</text>
            <text class="me">我</text>
          </view>
          <view class="small muted truncate">{{ game.me.role }} · {{ game.me.level }} 级<text v-if="skin"> · {{ skin.name }}</text></view>
        </view>
        <button v-if="current.demo" class="row wardrobe mint" @tap="openWardrobe()">
          <ScIcon name="skins" :size="16" color="#64e4ca" />
          换肤
        </button>
      </view>
      <view class="row stats">
        <view class="grow">
          <view class="value">{{ game.me.kills }} / {{ game.me.deaths }} / {{ game.me.assists }}</view>
          <text class="small muted">K / D / A</text>
        </view>
        <view class="stat">
          <view class="value">{{ game.me.cs }}</view>
          <text class="small muted">补刀</text>
        </view>
        <view class="stat">
          <view class="value">{{ participation(game.me, allyKills) }}</view>
          <text class="small muted">参团率</text>
        </view>
        <view class="stat gold-count">
          <view class="value gold">{{ game.gold }}</view>
          <text class="small muted">可用金币</text>
        </view>
      </view>
      <view v-if="game.equipment.length" class="row slots">
        <button v-for="(item, index) in game.equipment" :key="index" class="slot" :aria-label="item[1]"
          @tap="inspect(item[1])">
          <image class="item" :src="itemIcon(item[0])" mode="aspectFill" />
        </button>
      </view>
      <view v-else class="small muted">尚未购买装备</view>
      <button class="row loadout-link" @tap="openRunes">
        <image v-if="appliedRune" class="keystone" :src="runeIcon(appliedRune.runes[0])" mode="aspectFit" />
        <ScIcon v-else name="rune" color="#c6a5ff" :size="20" />
        <text class="grow truncate">本局符文 · {{ appliedRune?.name || '默认配置' }}</text>
        <image v-for="spell in appliedRune?.spells || []" :key="spell" class="spell" :src="spellIcon(spell)" />
        <ScIcon name="chevron-right" :size="14" />
      </button>
    </view>

    <view v-if="current.demo && liveFeed.events.length" class="panel events">
      <view class="between event-title">
        <text>对局动态</text>
        <button v-if="liveFeed.events.length > 1" class="link" @tap="expanded = !expanded">
          {{ expanded ? '收起' : '展开' }}
          <view class="row caret" :class="{ expanded }"><ScIcon name="chevron-right" :size="14" /></view>
        </button>
      </view>
      <view v-for="event in visibleEvents" :key="event.id" class="event row">
        <text class="small muted">{{ event.at }}</text>
        <view class="dot" />
        <text class="grow">{{ event.text }}</text>
      </view>
    </view>

    <view v-for="side in teams" :key="side.label" class="panel table">
      <view class="row columns small muted">
        <text class="grow" :class="side.style">{{ side.label }} · {{ side.kills }} 击杀</text>
        <text class="kda">K / D / A</text>
        <text class="cs">补刀</text>
      </view>
      <view v-for="p in side.players" :key="p.role" class="row player" :class="{ self: side.ours && p.role === game.me.role }">
        <view class="face">
          <image class="headshot" :src="portrait(p.hero)" mode="aspectFill" />
          <text class="level">{{ p.level }}</text>
        </view>
        <view class="grow">
          <view class="row"><text class="who truncate">{{ champion(p.hero) }}</text><text v-if="side.ours && p.role === game.me.role" class="me">我</text></view>
          <text class="small muted">{{ p.role }}</text>
        </view>
        <view class="kda">{{ p.kills }} <text class="slash">/</text> {{ p.deaths }} <text class="slash">/</text> {{ p.assists }}</view>
        <text class="cs">{{ p.cs }}</text>
      </view>
    </view>
  </view>
  <view v-else class="panel inactive">
    <image v-if="current.draftHero" class="draft-avatar" :src="portrait(current.draftHero)" />
    <ScIcon v-else :name="current.result ? 'history' : searching || ready ? 'queue' : 'battle'" color="#64e4ca" :size="36" />
    <view class="section-title numeric">{{ stageTitle }}</view>
    <view v-if="current.result">
      <view class="muted">{{ champion(current.result.hero) }} · {{ current.result.win ? '胜利' : '失败' }}</view>
      <button class="primary" @tap="openMatch(current.result.id)">查看结算数据</button>
      <button class="secondary" @tap="returnToLobby">返回大厅</button>
    </view>
    <view v-else-if="current.draftHero">
      <view class="muted">{{ champion(current.draftHero) }} · {{ current.position }} · {{ appliedRune?.name || '默认符文' }}</view>
      <view class="row shortcuts">
        <button class="secondary grow" @tap="openRunes">符文配置</button>
        <button class="secondary grow" @tap="openWardrobe()">英雄换肤</button>
      </view>
      <button class="primary" @tap="enterMatch">进入演示对局</button>
    </view>
    <view v-else-if="searching || ready">
      <view class="muted">{{ current.queue }} · 首选{{ current.position }} · 次选{{ current.alternate }}</view>
      <button class="primary" @tap="openQueue">查看匹配</button>
      <button v-if="searching" class="secondary" @tap="cancelSearch">取消匹配</button>
    </view>
    <view v-else>
      <view class="muted">进入对局后，这里会显示双方记分板。</view>
      <button class="primary" @tap="openQueue">匹配控制</button>
    </view>
  </view>
</template>

<script setup>
import { computed, ref } from 'vue'
import { champion, portrait, itemIcon, runeIcon, spellIcon, findSkin } from '@/data/catalog.js'
import { teamKills, participation } from '@/data/metrics.js'
import { current, liveFeed, refreshLive, toggleLivePause } from '@/stores/companion.js'
import { ready, searching, clock, cancelSearch, enterMatch, returnToLobby } from '@/stores/queue.js'
import { appliedRune } from '@/stores/runes.js'
import { openQueue, openRunes, openMatch, openWardrobe } from '@/services/navigation.js'
import ScIcon from '@/components/ScIcon.vue'
import NoConnection from '@/components/NoConnection.vue'

const game = computed(() => current.value?.game)
const stageTitle = computed(() => {
  if (searching.value) return '匹配中 · ' + clock.value
  return ({ ready: '找到对局', draft: '选人准备', results: '本局已结束' })[current.value?.phase] || '当前在大厅'
})
const skin = computed(() => findSkin(game.value?.skinId))
const allyKills = computed(() => teamKills(game.value?.allies || []))
const rivalKills = computed(() => teamKills(game.value?.rivals || []))
const teams = computed(() => game.value ? [
  { label: '我方', style: 'ally', ours: true, players: game.value.allies, kills: allyKills.value },
  { label: '敌方', style: 'rival', players: game.value.rivals, kills: rivalKills.value }
] : [])
const paused = computed(() => current.value?.demo && liveFeed.paused)
const expanded = ref(false)
const visibleEvents = computed(() => expanded.value ? liveFeed.events : liveFeed.events.slice(0, 1))
const lastUpdate = computed(() => {
  if (!liveFeed.updatedAt) return '等待更新'
  const stamp = new Date(liveFeed.updatedAt)
  const parts = [stamp.getHours(), stamp.getMinutes(), stamp.getSeconds()]
  return parts.map(part => String(part).padStart(2, '0')).join(':') + ' 更新'
})

function inspect(name) {
  uni.showToast({ title: name, icon: 'none', duration: 1400 })
}
</script>

<style scoped>
.score { text-align:center; padding:14px 16px; background:linear-gradient(110deg,#1c3048,#171f2e 46%,#211f2b 55%,#3b232f); }
.sides { justify-content:space-around; margin:7px -8px 0; }
.side { flex:1; justify-content:center; gap:12px; font-size:13px; font-weight:600; }
.ally { color:var(--blue); }
.rival { color:var(--red); }
.total { font-size:34px; line-height:46px; font-weight:750; }
.clock { min-width:76px; }
.clock .row { gap:5px; justify-content:center; }
.clock .active { box-shadow:0 0 0 3px rgba(100,228,202,.12); }
.timer { font-weight:600; font-size:16px; margin-top:2px; }
.balance { gap:4px; margin-top:12px; }
.bar { height:4px; border-radius:4px; background:currentColor; transition:flex-grow .25s ease-out; }
.controls { margin:5px -6px -11px 0; }
.controls .grow, .toggle { gap:6px; }
.toggle, .refresh { min-height:42px; padding:0 10px; }
.pause-mark { width:8px; height:10px; border-left:3px solid currentColor; border-right:3px solid currentColor; }
.play-mark { border-left:8px solid currentColor; border-top:5px solid transparent; border-bottom:5px solid transparent; }
.refresh { padding-right:6px; font-weight:600; }
.loadout { margin-top:12px; padding:14px 16px 12px; }
.avatar { width:40px; height:40px; margin-right:10px; border-radius:12px; }
.name, .event-title { font-size:15px; font-weight:600; }
.wardrobe { flex:none; justify-content:center; gap:5px; margin-left:8px; background:var(--tint); font-size:13px; height:36px; padding:0 12px; border-radius:18px; }
.stats { margin:13px 0 10px; }
.stat { flex:none; width:21%; text-align:center; }
.gold-count { text-align:right; }
.value { font-size:17px; font-weight:650; line-height:25px; }
.gold { color:var(--gold); }
.slots { margin:0 -4px; justify-content:space-between; }
.slot { flex:1; display:flex; justify-content:center; align-items:center; height:44px; }
.item { width:clamp(34px,10vw,44px); height:clamp(34px,10vw,44px); border:1px solid #425068; border-radius:9px; }
.loadout-link { width:100%; margin-top:10px; padding-top:10px; gap:8px; border-top:1px solid var(--line); font-size:13px; text-align:left; min-height:44px; }
.keystone { width:28px; height:28px; }
.spell { width:22px; height:22px; border-radius:5px; }
.events { margin-top:12px; padding:12px 16px; }
.event-title .link { font-weight:400; }
.caret { transform:rotate(90deg); }
.caret.expanded { transform:rotate(-90deg); }
.event { align-items:flex-start; gap:10px; margin-top:7px; font-size:13px; line-height:20px; }
.event .dot { width:6px; height:6px; margin-top:7px; color:var(--muted); }
.event-title + .event .dot { color:var(--mint); }
.table { margin-top:12px; }
.columns, .player { padding:0 15px; }
.columns { height:40px; font-weight:500; }
.player { min-height:55px; border-top:1px solid var(--line); }
.self { background:rgba(100,228,202,.065); }
.face { position:relative; margin-right:12px; }
.headshot { width:36px; height:36px; border-radius:50%; }
.level { position:absolute; right:-4px; bottom:-2px; font-size:9px; line-height:14px; min-width:15px; text-align:center; background:#0e1421; border:1px solid #425068; border-radius:8px; }
.who { font-size:14px; font-weight:500; }
.me { color:var(--mint); font-size:10px; margin-left:5px; background:var(--tint); padding:0 4px; border-radius:4px; }
.kda { width:32%; text-align:center; white-space:nowrap; }
.slash { color:#79899f; }
.cs { width:16%; text-align:right; }
.inactive { padding:36px 20px; text-align:center; }
.inactive .section-title { margin:14px 0 6px; }
.inactive button { margin:12px auto 0; max-width:260px; }
.inactive .muted { margin-bottom:18px; }
.draft-avatar { width:66px; height:66px; border-radius:50%; margin:auto; border:2px solid var(--mint); }
.shortcuts { max-width:260px; margin:0 auto; gap:10px; }
.shortcuts button { margin-top:0; }
@media(max-width:359px) {
  .score, .loadout, .events, .columns, .player { padding-left:12px; padding-right:12px; }
  .side { gap:8px; }
  .total { font-size:30px; }
  .value { font-size:15px; }
  .wardrobe { padding:0 10px; }
  .kda { font-size:13px; }
  .face { margin-right:10px; }
}
</style>
