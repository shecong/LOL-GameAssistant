<template>
  <view>
    <button v-if="current?.demo && equipped" class="row wearing" @tap="openWardrobe()">
      <image class="headshot" :src="portrait(activeHero)" mode="aspectFill" />
      <view class="grow">
        <view class="wearing-title truncate">{{ champion(activeHero) }} · {{ equipped.name }}</view>
        <view class="small muted">{{ current.draftHero ? '本局预选' : '本局使用中' }}</view>
      </view>
      <view class="row swap">换肤<ScIcon name="chevron-right" color="#64e4ca" :size="14" /></view>
    </button>
    <view class="row search">
      <ScIcon name="search" :size="19" />
      <input v-model="query" class="grow field" placeholder="搜索英雄或皮肤" placeholder-style="color:#96a5bc" confirm-type="search" />
      <button v-if="query" class="row clear" aria-label="清空搜索" @tap="query = ''"><ScIcon name="clear" :size="18" /></button>
    </view>
    <view class="row filters">
      <button v-for="tab in tabs" :key="tab.id" class="chip" :class="{active: active === tab.id}"
        @tap="active = tab.id">{{ tab.title }}</button>
    </view>
    <view class="between hint small muted">
      <text>{{ active === 'draft' && activeHero ? champion(activeHero) + ' · ' : '' }}共 {{ results.length }} 款</text>
      <text>{{ current ? '演示库存' : '离线图鉴' }}</text>
    </view>
    <view v-if="results.length" class="grid">
      <view class="panel tile" v-for="skin in results" :key="skin.id">
        <button class="open" @tap="openSkin(skin.id)">
          <image class="art" mode="aspectFill" :src="splash(skin.id)" />
          <view class="info">
            <view class="name truncate">{{ skin.name }}</view>
            <view class="between small muted">
              <text>{{ champion(skin.hero) }}</text>
              <text v-if="skin.id === equipped?.id" class="mint">{{ current?.draftHero ? '预选' : '使用中' }}</text>
              <text v-else-if="companion.preferred[skin.hero] === skin.id" class="gold">首选</text>
              <text v-else-if="isOwned(skin.id)" class="mint">已拥有</text>
            </view>
          </view>
        </button>
        <button class="heart row" :aria-label="saved(skin) ? '移出收藏' : '加入收藏'" @tap="toggleFavorite(skin.id)">
          <ScIcon name="heart" :size="17" :filled="saved(skin)" :color="saved(skin) ? '#ff8a9c' : '#ffffff'" />
        </button>
      </view>
    </view>
    <view v-else class="empty muted">
      <ScIcon :name="query ? 'search' : 'heart'" :size="30" />
      <view>{{ query ? '没有找到对应的英雄或皮肤' : '这里还没有皮肤' }}</view>
      <button class="secondary" @tap="reset">浏览全部皮肤</button>
    </view>
  </view>
</template>

<script setup>
import { computed, ref, watch } from 'vue'
import ScIcon from '@/components/ScIcon.vue'
import { champion, skins, splash, portrait } from '@/data/catalog.js'
import { companion, current, toggleFavorite, isOwned, equipped, activeHero } from '@/stores/companion.js'
import { openSkin, openWardrobe } from '@/services/navigation.js'

const props = defineProps({ filter: { type: String, default: 'all' } })
const active = ref(props.filter)
const query = ref('')
const saved = skin => companion.favorites.includes(skin.id)
const tabs = computed(() => [
  { id: 'all', title: '全部' },
  ...(current.value ? [{ id: 'owned', title: '已拥有' }] : []),
  { id: 'favorites', title: '收藏' }, { id: 'preferred', title: '首选' },
  ...(activeHero.value ? [{ id: 'draft', title: champion(activeHero.value) }] : [])
])
watch(tabs, list => {
  if (!list.some(t => t.id === active.value)) active.value = 'all'
}, { immediate: true })
const results = computed(() => {
  const word = query.value.trim().toLowerCase()
  return skins.filter(s => {
    if (active.value === 'owned' && !isOwned(s.id)) return false
    if (active.value === 'favorites' && !saved(s)) return false
    if (active.value === 'preferred' && companion.preferred[s.hero] !== s.id) return false
    if (active.value === 'draft' && s.hero !== activeHero.value) return false
    return (champion(s.hero) + ' ' + s.name + ' ' + s.hero).toLowerCase().includes(word)
  })
})
function reset() {
  query.value = ''
  active.value = 'all'
}
</script>

<style scoped>
.wearing { padding:14px; width:100%; gap:12px; margin-bottom:14px; border-radius:16px; background:linear-gradient(110deg,#193636,#18212e); border:1px solid rgba(100,228,202,.16); text-align:left; }
.wearing-title { font-size:15px; font-weight:600; margin-bottom:3px; }
.headshot { height:44px; width:44px; border-radius:14px; }
.swap { gap:3px; font-weight:600; color:var(--mint); }
.search { background:var(--panel); border:1px solid var(--line); border-radius:14px; padding:0 14px; gap:9px; }
.field { height:44px; min-height:44px; font-size:15px; }
.clear { min-width:34px; justify-content:center; height:42px; margin-right:-10px; }
.filters { margin-top:15px; gap:7px; flex-wrap:wrap; }
.filters .chip { padding:0 12px; }
.hint { margin:16px 2px 10px; }
.grid { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:14px 12px; }
.tile { position:relative; border-radius:16px; }
.open { display:block; width:100%; text-align:left; }
.art { width:100%; height:clamp(124px,38vw,202px); }
.info { padding:11px 12px 12px; }
.name { font-weight:650; margin-bottom:5px; font-size:15px; }
.gold { color:var(--gold); }
.heart { position:absolute; right:7px; top:7px; width:36px; height:36px; justify-content:center; border-radius:50%; background:rgba(12,18,28,.72); }
.empty { text-align:center; padding:55px 0; }
.empty view { margin:12px 0; }
.secondary { margin:24px auto 0; max-width:180px; }
</style>
