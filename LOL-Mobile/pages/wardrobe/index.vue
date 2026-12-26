<template>
  <view class="screen detail">
    <PageHeader title="英雄换肤" back />
    <NoConnection v-if="!current" />
    <view v-else-if="!activeHero || !equipped || !current.demo" class="panel idle">
      <ScIcon name="skins" color="#64e4ca" :size="38" />
      <view class="section-title">等待选择英雄</view>
      <text class="muted">在演示选人或对局阶段可以切换当前英雄的皮肤。</text>
      <button v-if="current.demo" class="secondary" @tap="openDevice">切换演示阶段</button>
    </view>
    <template v-else-if="preview">
      <view class="panel showcase">
        <image class="artwork" :src="splash(preview.id)" mode="aspectFill" />
        <view class="shade" />
        <view class="row hero">
          <image class="portrait" :src="portrait(activeHero)" />
          {{ champion(activeHero) }} · {{ draft ? '选人阶段' : '对局中' }}
        </view>
        <view class="art-label">
          <view class="small" :class="same ? 'mint' : 'label'">{{ same ? (draft ? '已预选' : '使用中') : '预览' }}</view>
          <view class="name">{{ preview.name }}</view>
        </view>
      </view>
      <view class="between status">
        <view class="grow truncate">
          <text class="muted">{{ draft ? '本局预选' : '当前皮肤' }}</text>
          <text class="current-name">{{ equipped.name }}</text>
        </view>
        <button class="row restore" :disabled="equipped.id === baseId" @tap="apply(baseId)">恢复原皮</button>
      </view>
      <button class="primary" :disabled="!canApply" @tap="apply(preview.id)">
        <ScIcon v-if="same || !owned" :name="same ? 'check' : 'lock'" :size="17" />
        {{ actionText }}
      </button>
      <view class="note">只更改手机演示的首页和对局展示，不会修改游戏客户端。</view>
      <view class="section">
        <view class="section-head">
          <view class="section-title">选择皮肤</view>
          <view class="muted small">可用 {{ usable }} / {{ options.length }}</view>
        </view>
        <view class="wardrobe-grid">
          <button v-for="skin in options" :key="skin.id" class="tile"
            :class="{ picked: preview.id === skin.id }" :aria-pressed="preview.id === skin.id"
            @tap="previewId = skin.id">
            <image :src="splash(skin.id)" mode="aspectFill" class="thumb" />
            <view class="thumb-fade" />
            <view v-if="skin.id === equipped.id" class="badge">{{ draft ? '预选' : '使用中' }}</view>
            <view v-else-if="!isOwned(skin.id)" class="badge muted-badge">未拥有</view>
            <text class="skin-title truncate">{{ skin.name }}</text>
          </button>
        </view>
      </view>
    </template>
  </view>
</template>

<script setup>
import { computed, ref, watch } from 'vue'
import { onLoad, onShow } from '@dcloudio/uni-app'
import PageHeader from '@/components/PageHeader.vue'
import NoConnection from '@/components/NoConnection.vue'
import ScIcon from '@/components/ScIcon.vue'
import { current, activeHero, equipped, equipSkin, isOwned, refreshLive } from '@/stores/companion.js'
import { champion, portrait, skins, splash } from '@/data/catalog.js'
import { openDevice } from '@/services/navigation.js'

const previewId = ref('')
onLoad(query => { previewId.value = query?.id || '' })
onShow(refreshLive)
watch(activeHero, () => { previewId.value = '' })
const draft = computed(() => current.value?.phase === 'draft')
const baseId = computed(() => activeHero.value + '_0')
const options = computed(() => skins.filter(s => s.hero === activeHero.value))
const usable = computed(() => options.value.filter(s => isOwned(s.id)).length)
const preview = computed(() => options.value.find(s => s.id === previewId.value) || equipped.value)
const owned = computed(() => isOwned(preview.value?.id))
const same = computed(() => preview.value?.id === equipped.value?.id)
const canApply = computed(() => owned.value && !same.value)
const actionText = computed(() => {
  if (!owned.value) return '未拥有，仅可预览'
  if (same.value) return draft.value ? '本局已预选' : '当前正在使用'
  if (preview.value.id === baseId.value) return '恢复原皮'
  return draft.value ? '预选这款皮肤' : '应用到本局'
})
function apply(id) {
  if (!equipSkin(id)) {
    uni.showToast({ title: '当前英雄或皮肤状态已变化', icon: 'none' })
    return
  }
  previewId.value = id
  const title = id === baseId.value ? '已恢复原皮' : draft.value ? '已预选，进入演示对局后使用' : '已切换本局演示皮肤'
  uni.showToast({ title, icon: 'none' })
}
</script>

<style scoped>
.showcase { position:relative; height:clamp(184px,56vw,294px); border-radius:22px; }
.artwork { width:100%; height:100%; }
.shade { position:absolute; inset:0; background:linear-gradient(0deg,rgba(7,13,24,.94),transparent 55%); }
.hero { position:absolute; top:12px; left:12px; gap:6px; border-radius:20px; padding:5px 10px 5px 5px; background:rgba(12,18,32,.8); font-size:12px; }
.portrait { width:24px; height:24px; border-radius:50%; }
.art-label { position:absolute; bottom:16px; left:18px; }
.label { color:#c9d5e7; }
.name { font-weight:700; font-size:25px; line-height:1.35; margin-top:2px; }
.status { min-height:62px; gap:6px; font-size:13px; }
.current-name { margin-left:9px; font-weight:600; }
.restore { color:var(--mint); min-height:44px; flex:none; }
.wardrobe-grid { display:grid; grid-template-columns:repeat(3,minmax(0,1fr)); gap:10px; }
.tile { position:relative; border-radius:14px; height:clamp(98px,29vw,140px); overflow:hidden; }
.thumb { width:100%; height:100%; }
.thumb-fade { position:absolute; inset:0; background:linear-gradient(0deg,rgba(5,10,17,.95),transparent 64%); border-radius:14px; }
.picked .thumb-fade { border:2px solid var(--mint); }
.badge { position:absolute; left:6px; top:6px; background:#16362f; color:var(--mint); font-size:10px; padding:2px 6px; border-radius:7px; }
.muted-badge { color:#dfdfeb; background:rgba(17,25,40,.87); }
.skin-title { position:absolute; left:8px; right:6px; bottom:9px; text-align:left; font-size:12px; }
.picked .skin-title { color:var(--mint); font-weight:600; }
.idle { padding:36px 20px; text-align:center; }
.idle .section-title { margin:14px 0 6px; }
.secondary { margin:24px auto 0; max-width:220px; }
</style>
