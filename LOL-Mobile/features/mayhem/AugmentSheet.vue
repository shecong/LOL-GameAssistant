<template>
  <view class="shade" @tap.self="$emit('close')">
    <view class="sheet" role="dialog" aria-modal="true" :aria-label="title">
      <view class="between">
        <text class="section-title">{{ title }}</text>
        <button class="row close" aria-label="关闭" @tap="$emit('close')"><ScIcon name="clear" /></button>
      </view>
      <view class="small muted">
        {{ manage ? '按当前英雄和玩法保存到本机，再点一次可取消。' : '点选后查看搭配，在预览里确认实际选择。' }}
      </view>
      <view v-if="model.warning" class="small warning" role="status">{{ model.warning }}</view>
      <view class="row search">
        <ScIcon name="search" :size="18" />
        <input v-model="query" class="grow" maxlength="36" placeholder="搜索强化名称或编号"
          placeholder-style="color:#9ba9be" confirm-type="search" />
        <button v-if="query" aria-label="清空搜索" class="row close" @tap="query = ''">
          <ScIcon name="clear" :size="16" />
        </button>
      </view>
      <view class="row filters">
        <button v-for="(label, index) in filters" :key="label" class="grow"
          :class="{ active: filter === index }" :aria-pressed="filter === index" @tap="filter = index">
          {{ label }}
        </button>
      </view>
      <scroll-view :key="listKey" class="results" scroll-y @scrolltolower="more">
        <view v-for="a in visible" :key="a.id" class="result">
          <button class="row entry" :disabled="model.planned.includes(a.id)" @tap="$emit('preview', a.id)">
            <view class="grow">
              <view class="row label">
                <text class="tier small" :class="'rarity-' + a.rarity">{{ tiers[a.rarity] || '未知' }}</text>
                <text>{{ a.name }}</text>
                <text v-if="!manage && model.priorities[a.id]" class="mint small">{{ levels[model.priorities[a.id]] }}</text>
              </view>
              <view v-if="a.description" class="description muted small">{{ a.description }}</view>
              <view v-if="model.details[a.id]?.kind && !model.planned.includes(a.id)"
                class="description small" :class="model.details[a.id].kind">{{ model.details[a.id].reason }}</view>
            </view>
            <text v-if="model.picked.includes(a.id)" class="small muted">已记录</text>
            <text v-else-if="model.trial.includes(a.id)" class="small muted">试配中</text>
            <view v-else class="small mint row">预览<ScIcon name="chevron-right" color="#64e4ca" :size="14" /></view>
          </button>
          <view v-if="manage" class="row choices">
            <button v-for="(label, key) in levels" :key="key" class="grow"
              :aria-pressed="model.priorities[a.id] === key" :class="{ active: model.priorities[a.id] === key }"
              :aria-label="a.name + ' ' + label" @tap="model.setPriority(a.id, model.priorities[a.id] === key ? '' : key)">
              {{ label }}
            </button>
          </view>
        </view>
        <view v-if="!results.length" class="empty muted">{{ emptyText }}</view>
        <button v-else-if="visible.length < results.length" class="more mint" @tap="more">查看更多</button>
      </scroll-view>
      <button class="secondary" @tap="$emit('close')">{{ manage ? '完成' : '返回对局' }}</button>
    </view>
  </view>
</template>

<script setup>
import { computed, ref, watch } from 'vue'
import ScIcon from '@/components/ScIcon.vue'

const props = defineProps({
  model: { type: Object, required: true },
  manage: Boolean,
  levels: { type: Object, required: true },
  tiers: { type: Array, required: true }
})
defineEmits(['close', 'preview'])
const title = computed(() => props.manage ? '预选强化符文' : '手动补录')
const filters = ['全部', ...props.tiers, '联动', '已设']
const comboIndex = filters.length - 2
const savedIndex = filters.length - 1
const query = ref('')
const filter = ref(0)
const listKey = computed(() => filter.value + '/' + query.value)
const emptyText = computed(() => {
  if (query.value) return '没有匹配的强化符文'
  if (filter.value === savedIndex) return '还没有设置预选偏好'
  if (filter.value === comboIndex) return props.model.planned.length
    ? '暂无已知联动，可以从全部强化中继续比较' : '先记录强化或将一项强化加入试配'
  return '没有匹配的强化符文'
})
const results = computed(() => {
  const term = query.value.trim().toLowerCase()
  return props.model.augments.filter(a => {
    if (filter.value === savedIndex && !props.model.priorities[a.id]) return false
    if (filter.value === comboIndex && (props.model.planned.includes(a.id) || props.model.details[a.id]?.kind !== 'synergy')) return false
    if (filter.value > 0 && filter.value < comboIndex && a.rarity !== filter.value - 1) return false
    return !term || a.name.toLowerCase().includes(term) || String(a.id).includes(term)
  })
})
// 限制首次打开时 WebView 需要绘制的按钮数量。
const limit = ref(20)
const visible = computed(() => results.value.slice(0, limit.value))
watch(listKey, () => { limit.value = 20 })
function more() { limit.value = Math.min(limit.value + 20, results.value.length) }
</script>

<style scoped>
.shade { position:fixed; inset:0; z-index:15; display:flex; align-items:flex-end; justify-content:center; background:rgba(3,6,12,.7); }
.sheet { width:100%; max-width:540px; padding:8px 16px calc(12px + env(safe-area-inset-bottom,0px)); border-radius:22px 22px 0 0; background:var(--panel); max-height:90vh; overflow-y:auto; overscroll-behavior:contain; }
.close { justify-content:center; width:44px; height:44px; margin-right:-10px; }
.warning { color:var(--gold); }
.conflict { color:var(--red); }
.caution { color:var(--gold); }
.synergy { color:var(--mint); }
.search { background:var(--bg); border-radius:12px; padding:0 12px; gap:8px; margin:12px 0 8px; }
.search input { height:44px; font-size:16px; }
.filters,.choices { gap:5px; }
.filters button,.choices button { font-size:13px; text-align:center; border-radius:10px; min-height:38px; color:var(--muted); }
.choices button { background:var(--surface); }
.filters .active,.choices .active { background:var(--tint); color:var(--mint); font-weight:600; }
.results { height:48vh; margin:6px 0 12px; overscroll-behavior:contain; }
.result { border-top:1px solid var(--line); }
.entry { width:100%; min-height:54px; gap:8px; padding:10px 0; }
.label { flex-wrap:wrap; gap:5px; font-weight:600; }
.tier { font-weight:400; color:#c3cfdf; }
.rarity-1 { color:var(--gold); }
.rarity-2 { color:#c9afff; }
.description { margin-top:3px; display:-webkit-box; -webkit-line-clamp:2; -webkit-box-orient:vertical; overflow:hidden; }
.choices { margin-bottom:11px; }
.more,.empty { width:100%; text-align:center; padding:18px 0; }
</style>
