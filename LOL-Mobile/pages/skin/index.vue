<template>
  <view class="screen detail">
    <PageHeader title="皮肤详情" back />
    <template v-if="skin">
      <image class="poster" :src="splash(skin.id)" mode="widthFix" />
      <view class="between identity">
        <view>
          <view class="title">{{ skin.name }}</view>
          <view class="row subtitle">
            <image class="hero" :src="portrait(skin.hero)" mode="aspectFill" />
            <text>{{ champion(skin.hero) }}</text>
            <text v-if="current" class="muted">·</text>
            <text v-if="current" :class="owned ? 'mint' : 'muted'">{{ owned ? '已拥有' : '未拥有' }}</text>
          </view>
        </view>
        <button class="secondary save" @tap="toggleFavorite(skin.id)">
          <ScIcon name="heart" :size="17" :filled="saved" :color="saved ? '#ff8392' : '#e6edf7'" />
          {{ saved ? '已收藏' : '收藏' }}
        </button>
      </view>
      <button v-if="isActiveHero" class="primary launch" @tap="openWardrobe(skin.id)">
        <ScIcon name="skins" color="#113831" :size="18" />
        {{ !owned ? '预览这款皮肤' : equipped?.id === skin.id ? '已选用 · 打开换肤' : current.draftHero ? '前往预选' : '前往本局换肤' }}
      </button>
      <button :class="isActiveHero ? 'secondary' : 'primary'" :disabled="!owned" @tap="togglePreferred(skin.id)">
        <ScIcon v-if="preferred" name="check" :color="isActiveHero ? '#64e4ca' : '#113831'" />
        {{ !current ? '连接后可设置首选' : !owned ? '仅已拥有的皮肤可设为首选' : preferred ? '已设为首选 · 点击取消' : '设为' + champion(skin.hero) + '的首选皮肤' }}
      </button>
      <view class="note">每位英雄可设一款首选。偏好仅保存在本机，不会修改游戏中的皮肤。</view>
      <view class="section">
        <view class="section-head"><text class="section-title">同英雄皮肤</text></view>
        <view class="related">
          <button v-for="s in related" :key="s.id" class="related-item" @tap="changeSkin(s.id)">
            <image mode="aspectFill" :src="splash(s.id)" />
            <view class="truncate">{{ s.name }}</view>
          </button>
        </view>
      </view>
    </template>
    <view v-else class="muted">未找到这款皮肤</view>
  </view>
</template>

<script setup>
import { computed, ref } from 'vue'
import { onLoad } from '@dcloudio/uni-app'
import PageHeader from '@/components/PageHeader.vue'
import ScIcon from '@/components/ScIcon.vue'
import { champion, findSkin, portrait, skins, splash } from '@/data/catalog.js'
import { companion, current, toggleFavorite, togglePreferred, isOwned, activeHero, equipped } from '@/stores/companion.js'
import { openWardrobe } from '@/services/navigation.js'

const id = ref('')
onLoad(params => { id.value = params.id })
const skin = computed(() => findSkin(id.value))
const isActiveHero = computed(() => current.value?.demo && activeHero.value === skin.value?.hero)
const owned = computed(() => isOwned(id.value))
const saved = computed(() => companion.favorites.includes(id.value))
const preferred = computed(() => companion.preferred[skin.value?.hero] === id.value)
const related = computed(() => skins.filter(s => s.hero === skin.value?.hero && s.id !== id.value))
function changeSkin(next) {
  uni.redirectTo({ url: '/pages/skin/index?id=' + encodeURIComponent(next) })
}
</script>

<style scoped>
.launch { margin-bottom:10px; }
.poster { width:100%; border-radius:18px; background:var(--panel); }
.identity { margin:22px 0; }
.title { font-weight:700; font-size:23px; }
.subtitle { gap:7px; margin-top:8px; font-size:13px; }
.hero { width:24px; height:24px; border-radius:50%; }
.save { width:98px; font-size:13px; min-height:42px; }
.related { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:14px 12px; }
.related-item { font-size:13px; text-align:left; }
.related-item image { width:100%; height:clamp(90px,26vw,144px); border-radius:12px; margin-bottom:6px; }
</style>
