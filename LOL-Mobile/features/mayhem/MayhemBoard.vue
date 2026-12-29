<template>
  <view v-if="state" class="mayhem numeric">
    <view class="section-head">
      <view class="row section-title"><ScIcon name="rune" color="#64e4ca" />海克斯大乱斗</view>
      <text class="small muted" :class="{ gold: m.stale }">
        {{ m.stale ? '同步暂停' : draft ? '选人阶段' : m.age ? m.age + ' 秒前更新' : '刚刚更新' }}
      </text>
    </view>
    <view class="panel overview">
      <view v-if="!draft" class="between score">
        <view class="row blue">我方 <text>{{ stat(game.allyKills) }}</text></view>
        <text class="clock">{{ clock }}</text>
        <view class="row red"><text>{{ stat(game.enemyKills) }}</text> 敌方</view>
      </view>
      <view class="between hero">
        <view class="row identity">
          <text class="bold">{{ game.champion || (state.championId ? '英雄 #' + state.championId : '等待选择英雄') }}</text>
          <text v-if="!draft" class="muted small">{{ stat(game.level) }} 级</text>
        </view>
        <view v-if="!draft" class="row gold coins">
          <ScIcon name="coins" color="#ffd18d" :size="16" />{{ stat(game.gold) }} 金
        </view>
      </view>
      <template v-if="!draft">
        <view class="row metrics small muted">
          <text>K / D / A　{{ kda }}</text>
          <text>补刀 {{ stat(game.cs) }}</text>
          <text v-if="state.isDead" class="red">{{ state.respawnSeconds > 0 ? Math.ceil(state.respawnSeconds) + ' 秒复活' : '等待复活' }}</text>
        </view>
        <view class="row items">
          <text class="muted small">已购</text>
          <view class="grow">{{ equipment }}</view>
        </view>
        <view class="row items">
          <text class="muted small">已选</text>
          <view v-if="m.picked.length" class="row grow picks">
            <button v-for="id in m.picked" :key="id" class="row pick mint"
              :aria-label="'撤销记录 ' + m.augment(id).name" :disabled="m.stale" @tap="m.remove(id)">
              {{ m.augment(id).name }}<ScIcon name="clear" :size="14" color="#64e4ca" />
            </button>
          </view>
          <text v-else class="muted small">还没有记录</text>
        </view>
      </template>
      <view v-else class="note">先选玩法和强化偏好，进入对局后可按实际选项调整。</view>
    </view>

    <view class="between heading">
      <text class="bold">预选偏好</text>
      <button class="row shortcut mint" :disabled="!state.championId" @tap="sheet = 'manage'">
        管理预选<ScIcon name="chevron-right" color="#64e4ca" :size="15" />
      </button>
    </view>
    <button class="panel between style-toggle" :aria-expanded="showStyles" @tap="showStyles = !showStyles">
      <view class="row mint bold">{{ currentStyle }}<ScIcon class="arrow" :class="{ open: showStyles }" name="chevron-right" color="#64e4ca" :size="14" /></view>
      <text class="small muted">{{ preferenceSummary }}</text>
    </button>
    <view v-if="showStyles" class="styles">
      <button v-for="s in m.styles" :key="s.id" :class="{ selected: s.id === m.style }"
        :aria-pressed="s.id === m.style" @tap="changeStyle(s.id)">{{ s.label }}</button>
    </view>
    <view v-if="!state.championId" class="note">同步英雄后即可保存个人偏好。</view>
    <view v-if="m.warning" class="note gold" role="status">{{ m.warning }}</view>

    <view v-if="m.trial.length" class="panel trial">
      <view class="between">
        <text class="bold blue">临时试配</text>
        <button class="shortcut muted" @tap="m.unpin()">退出试配</button>
      </view>
      <view class="row picks">
        <button v-for="id in m.trial" :key="id" class="row pick blue" :aria-label="'移除试配 ' + m.augment(id).name"
          @tap="m.unpin(id)">{{ m.augment(id).name }}<ScIcon name="clear" :size="14" /></button>
      </view>
      <view class="small muted">可继续点选强化比较组合，试配不会写入本局记录。</view>
    </view>

    <view class="between heading">
      <view class="row">
        <text class="bold">{{ m.offers.length ? '本轮候选' : m.recorded ? '本轮已记' : '预选参考' }}</text>
        <text v-if="m.offers.length" class="small muted">识别剩余 {{ m.remaining }} 秒</text>
      </view>
      <button v-if="!draft && !m.trial.length" class="row shortcut mint" :disabled="m.stale" @tap="sheet = 'manual'">
        <ScIcon name="edit" :size="15" color="#64e4ca" />手动补录
      </button>
    </view>
    <template v-if="m.offers.length">
      <button v-for="(card, i) in m.offers" :key="card.position" class="row panel offer"
        :class="{ selected: card.id && card.id === m.preview }" :aria-pressed="!!card.id && card.id === m.preview"
        :disabled="m.stale" @tap="selectCard(card.id)">
        <text class="order">{{ card.id ? '0' + (i + 1) : '—' }}</text>
        <view class="grow">
          <view class="row card-name">
            <text class="bold">{{ card.id ? m.augment(card.id).name : '未识别' }}</text>
            <text v-if="card.id" class="small muted" :class="'rarity-' + m.augment(card.id).rarity">{{ tiers[m.augment(card.id).rarity] }}</text>
          </view>
          <view class="small muted" :class="card.kind">{{ card.id ? card.reason : '点此手动搜索' }}</view>
        </view>
        <text class="position muted small">{{ positionLabel(card.position) }}</text>
      </button>
    </template>
    <view v-else-if="m.recorded" class="between panel recorded">
      <view class="row mint grow"><ScIcon name="check" color="#64e4ca" :size="16" />{{ m.augment(m.recorded).name }}</view>
      <button class="shortcut" :disabled="m.stale" @tap="m.remove(m.recorded)">撤销并更正</button>
    </view>
    <template v-else>
      <view v-if="m.suggestions.length" class="row suggestions">
        <button v-for="(id, index) in suggested" :key="id" class="row chip" :class="{ active: id === m.preview }"
          :aria-pressed="id === m.preview" @tap="m.select(id, true)">
          <text class="small">{{ index + 1 }}</text>
          <ScIcon v-if="m.priorities[id] === 'prefer'" name="star" color="#ffd18d" :size="13" filled />
          {{ m.augment(id).name }}
        </button>
        <button v-if="m.suggestions.length > 4" class="shortcut muted" @tap="allSuggestions = !allSuggestions">{{ allSuggestions ? '收起' : '更多' }}</button>
      </view>
      <view v-if="!m.trial.length" class="small muted">
        {{ draft ? '点选强化可预览装备，加入试配后可继续比较多项联动。' : '可手动补录，或用电脑侧边栏扫描。收起侧边栏时可在电脑「手机伴侣」开启独立识别。' }}
      </view>
    </template>

    <view class="panel plan" aria-live="polite">
      <view class="between">
        <text class="bold mint">{{ preview ? '搭配预览' : m.trial.length ? '试配出装' : draft ? '出装参考' : '当前出装路线' }}</text>
        <view v-if="preview" class="row tools">
          <button v-if="state.championId && knownPreview" class="row shortcut gold"
            :aria-pressed="preferred" @tap="m.setPriority(m.preview, preferred ? '' : 'prefer')">
            <ScIcon name="star" color="#ffd18d" :size="15" :filled="preferred" />{{ preferred ? '取消优先' : '设为优先' }}
          </button>
          <button class="shortcut muted" @tap="m.select(0)">取消预览</button>
        </view>
        <text v-else-if="!draft && !m.trial.length" class="small muted">下次可购物时</text>
      </view>
      <view v-if="preview" class="combination">
        <view class="bold">{{ combination }}</view>
        <view v-if="preview.description" class="small muted">{{ preview.description }}</view>
        <view v-if="previewReason" class="small mint">{{ previewReason }}</view>
        <view v-if="routeComparison" class="small blue">{{ routeComparison }}</view>
      </view>
      <view v-if="m.notes.length" class="relations">
        <view v-for="(note, index) in visibleNotes" :key="index" class="relation small">
          <view :class="note.kind">{{ label[note.kind] }} · {{ note.ids.map(id => m.augment(id).name).join(' ＋ ') }}</view>
          <view>{{ note.reason }}</view>
        </view>
        <button v-if="m.notes.length > 2" class="shortcut mint" @tap="allNotes = !allNotes">
          {{ allNotes ? '收起说明' : '查看全部 ' + m.notes.length + ' 条说明' }}
        </button>
      </view>
      <button v-if="m.canPin" class="secondary try" @tap="m.pin()">加入试配，继续比较</button>
      <view v-for="(build, i) in m.builds" :key="i" class="build">
        <view class="small muted">{{ build.title }}</view>
        <view class="row route">
          <view v-for="(item, j) in build.items" :key="item.id" class="row">
            <ScIcon v-if="j" name="arrow" :size="14" />{{ item.name }}
          </view>
        </view>
        <view class="small muted">{{ build.reason }}</view>
      </view>
      <view v-if="!m.builds.length" class="note">暂时没有匹配的装备路线。</view>
      <view v-else-if="!draft && state.items" class="note">合成价格按 16.24.1 估算，以游戏商店为准。</view>
      <template v-if="preview && !draft && !m.trial.length">
        <button class="primary confirm" :disabled="!m.canConfirm" @tap="m.confirm()">记为已选 · {{ preview.name }}</button>
        <view class="small muted guidance">{{ confirmationHint }}</view>
      </template>
    </view>
    <AugmentSheet v-if="sheet" :model="m" :manage="sheet === 'manage'" :tiers="tiers" :levels="levels"
      @close="sheet = ''" @preview="previewFromSheet" />
  </view>
</template>

<script setup>
import { computed, ref, watch } from 'vue'
import ScIcon from '@/components/ScIcon.vue'
import AugmentSheet from './AugmentSheet.vue'
import { item as localItem } from './catalog.js'
import { useMayhem } from './useMayhem.js'

const m = useMayhem()
const game = computed(() => m.game)
const state = computed(() => game.value?.mayhem)
const draft = computed(() => game.value?.phase === 'draft')
const sheet = ref('')
const showStyles = ref(draft.value)
const allSuggestions = ref(false)
const allNotes = ref(false)
const label = { conflict: '效果冲突', caution: '注意条件', synergy: '搭配收益' }
const visibleNotes = computed(() => allNotes.value ? m.notes : m.notes.slice(0, 2))
const tiers = ['白银', '黄金', '棱彩']
const levels = { prefer: '优先', backup: '备选', ignore: '忽略' }
const currentStyle = computed(() => m.styles.find(s => s.id === m.style)?.label || '选择玩法')
const suggested = computed(() => allSuggestions.value ? m.suggestions : m.suggestions.slice(0, 4))
const preview = computed(() => m.preview ? m.augment(m.preview) : null)
const previewReason = computed(() => m.notes.some(note => note.ids.includes(m.preview))
  ? '' : m.details[m.preview]?.reason)
const knownPreview = computed(() => m.augments.some(a => a.id === m.preview))
const preferred = computed(() => m.priorities[m.preview] === 'prefer')
const combination = computed(() => [...m.planned, m.preview].map(id => m.augment(id).name).join(' ＋ '))
const routeComparison = computed(() => {
  const before = m.baseBuilds[0]?.items
  const after = m.builds[0]?.items
  if (!before?.length || !after?.length) return ''
  if (before.length === after.length && before.every((item, i) => item.id === after[i].id)) return '首选出装顺序不变'
  return '原路线　' + before.map(item => item.name).join(' → ')
})
const preferenceSummary = computed(() => {
  const values = Object.values(m.priorities)
  return Object.entries(levels).map(([key, label]) =>
    label + ' ' + values.filter(v => v === key).length).join(' · ')
})
const confirmationHint = computed(() => {
  if (m.stale) return '同步恢复后再记录'
  if (m.picked.includes(m.preview)) return '这项强化已记录'
  if (m.picked.length >= 6 && m.preview !== 12317) return '已记录 6 项，点击已选项可撤销'
  if (!m.canConfirm) return '等待本局数据同步'
  if (m.preview === 12317) return '记录后按重抽结果重新补录。补录前撤销可恢复原组合。'
  return '仅在手机记录，请在游戏内自行选择'
})
const stat = value => Number.isFinite(value) ? Math.floor(value) : '—'
const kda = computed(() => [game.value.kills, game.value.deaths, game.value.assists].map(stat).join(' / '))
const clock = computed(() => {
  const seconds = game.value.gameSeconds
  if (!Number.isFinite(seconds)) return '—'
  return [Math.floor(seconds / 60), seconds % 60].map(n => String(n).padStart(2, '0')).join(':')
})
const equipment = computed(() => {
  const items = state.value.items
  if (!items) return '暂未同步'
  return items.map(x => {
    const name = x.name || localItem(x.id)?.name || '装备 #' + x.id
    return x.count > 1 ? name + ' ×' + x.count : name
  }).join(' · ') || '尚未购买'
})
function positionLabel(position) {
  return state.value.offer?.cards?.length === 3 ? ['左卡', '中卡', '右卡'][position - 1] : '第 ' + position + ' 张'
}
function selectCard(id) {
  if (id) m.select(id)
  else sheet.value = 'fill'
}
function changeStyle(id) {
  m.setStyle(id)
  showStyles.value = false
}
function previewFromSheet(id) {
  m.select(id, true, sheet.value === 'fill')
  sheet.value = ''
}
watch(() => m.offerKey, () => {
  if (sheet.value === 'fill') sheet.value = ''
})
watch(() => m.preview, () => { allNotes.value = false })
watch([() => state.value?.matchKey, () => state.value?.championId, draft], () => {
  sheet.value = ''
  allSuggestions.value = false
  showStyles.value = draft.value
})
</script>

<style scoped>
.mayhem { margin-top:16px; }
.section-title,.hero,.identity,.heading,.score .row,.recorded .row { gap:7px; }
.bold { font-weight:650; font-size:15px; }
.gold,.rarity-1 { color:var(--gold); }
.rarity-2 { color:#c9afff; }
.blue { color:var(--blue); }
.red { color:var(--red); }
.overview,.plan { padding:13px 14px; }
.overview { background:linear-gradient(112deg,#1d314b,#192231 45%,#201f2c 68%,#30222f); }
.score { padding-bottom:8px; margin-bottom:10px; border-bottom:1px solid var(--line); }
.score .row text { font-size:24px; font-weight:700; }
.clock { font-size:20px; font-weight:650; }
.identity,.metrics,.picks,.items,.suggestions,.card-name,.route { flex-wrap:wrap; }
.coins,.position,.shortcut { flex:none; }
.coins,.pick,.chip,.card-name,.route,.route .row,.tools .row { gap:5px; }
.tools { gap:12px; }
.metrics { margin-top:4px; gap:4px 12px; }
.items { margin-top:9px; gap:10px; font-size:13px; }
.picks,.suggestions { gap:6px; }
.pick { min-height:34px; padding:4px 8px; background:var(--tint); border-radius:9px; }
.heading { margin-top:10px; min-height:43px; }
.heading .row,.style-toggle .row { gap:5px; }
.shortcut { min-height:40px; font-size:13px; }
.style-toggle { width:100%; padding:0 13px; min-height:46px; gap:6px; }
.style-toggle .bold { font-size:14px; }
.arrow { transform:rotate(90deg); }
.arrow.open { transform:rotate(-90deg); }
.styles { margin-top:7px; display:grid; grid-template-columns:repeat(3,1fr); gap:5px; }
.styles button { min-height:40px; font-size:13px; border-radius:10px; text-align:center; background:var(--panel); }
.styles .selected { color:var(--mint); background:var(--tint); }
.offer { width:100%; gap:10px; padding:9px 12px; border-radius:14px; }
.offer + .offer { margin-top:6px; }
.offer.selected { border-color:var(--mint); background:var(--tint); }
.order { color:var(--muted); font-size:15px; font-weight:600; }
.selected .order { color:var(--mint); }
.suggestions { margin-bottom:8px; }
.recorded { padding:4px 12px; }
.plan { margin-top:14px; }
.trial { margin-top:12px; padding:2px 13px 12px; }
.trial .picks { margin-bottom:7px; }
.trial .pick { background:rgba(122,174,255,.1); }
.relations { margin-top:10px; }
.relation { line-height:1.55; padding:8px 10px; background:var(--surface); border-radius:10px; }
.relation + .relation { margin-top:5px; }
.relation view:first-child { font-weight:600; margin-bottom:2px; }
.try { min-height:40px; width:100%; margin-top:10px; font-size:14px; }
.conflict { color:var(--red); }
.caution { color:var(--gold); }
.synergy { color:var(--mint); }
.combination { margin-top:4px; }
.combination .small,.route { margin-top:4px; }
.route { margin-bottom:4px; font-weight:600; }
.build { padding-top:10px; margin-top:10px; border-top:1px solid var(--line); }
.confirm { margin-top:13px; width:100%; min-height:44px; padding:5px; }
.guidance { text-align:center; margin-top:7px; }
@media (max-width:359px) {
  .overview,.plan,.style-toggle { padding-left:10px; padding-right:10px; }
  .offer { gap:7px; padding:9px; }
  .style-toggle .small { font-size:11px; }
}
</style>
