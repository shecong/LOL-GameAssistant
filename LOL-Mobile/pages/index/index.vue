<template>
  <RelayView v-if="!demoMode" />
  <view v-else class="screen shell">
    <PageHeader :title="active === 'home' ? '对局助手' : activeTab.title" :brand="active === 'home'" />
    <HomeView v-if="active === 'home'" @go="switchView" />
    <LiveView v-else-if="active === 'battle'" />
    <SkinsView v-else-if="active === 'skins'" :filter="skinFilter" />
    <ToolboxView v-else-if="active === 'tools'" @go="switchView" />
    <AccountView v-else @go="switchView" />

    <view class="nav">
      <view class="nav-inner">
        <button v-for="item in tabs" :key="item.key" class="nav-item"
          :class="{ selected: item.key === active }" :aria-label="item.label"
          @tap="switchView(item.key)">
          <ScIcon :name="item.key" :size="23" :color="item.key === active ? '#64e4ca' : '#8c9ab0'" />
          <text>{{ item.label }}</text>
        </button>
      </view>
    </view>
  </view>
</template>

<script setup>
import { computed, ref, watch } from 'vue'
import { onLoad, onShow, onHide, onUnload } from '@dcloudio/uni-app'
import { setLiveVisible } from '@/stores/companion.js'
import { demoMode } from '@/stores/relay.js'
import RelayView from '@/features/relay/RelayView.vue'
import PageHeader from '@/components/PageHeader.vue'
import ScIcon from '@/components/ScIcon.vue'
import HomeView from '@/features/home/HomeView.vue'
import LiveView from '@/features/live/LiveView.vue'
import SkinsView from '@/features/skins/SkinsView.vue'
import ToolboxView from '@/features/tools/ToolboxView.vue'
import AccountView from '@/features/account/AccountView.vue'

const tabs = [
  { key: 'home', label: '首页' },
  { key: 'battle', label: '对局', title: '实时对局' },
  { key: 'skins', label: '换肤', title: '换肤中心' },
  { key: 'tools', label: '工具箱', title: '工具箱' },
  { key: 'user', label: '我的', title: '我的' }
]
const active = ref('home')
const activeTab = computed(() => tabs.find(t => t.key === active.value))
const skinFilter = ref('all')
const foreground = ref(false)
onLoad(query => {
  if (tabs.some(tab => tab.key === query?.tab)) active.value = query.tab
})
onShow(() => { foreground.value = true })
onHide(() => { foreground.value = false })
onUnload(() => setLiveVisible(false))
watch(() => demoMode.value && foreground.value && ['home', 'battle'].includes(active.value), setLiveVisible,
  { immediate: true, flush: 'sync' })
function switchView(tab, filter = 'all') {
  if (!tabs.some(t => t.key === tab)) return
  if (tab !== active.value) {
    skinFilter.value = filter
    active.value = tab
  }
  uni.pageScrollTo({ scrollTop: 0, duration: 0 })
}
</script>

<style scoped>
.shell { padding-bottom:calc(90px + env(safe-area-inset-bottom,0px)); }
.nav { position:fixed; bottom:0; left:0; right:0; z-index:10; background:#131923; padding-bottom:env(safe-area-inset-bottom,0px); border-top:1px solid var(--line); }
.nav-inner { margin:0 auto; max-width:540px; display:flex; height:66px; padding:0 6px; }
.nav-item { flex:1; display:flex; flex-direction:column; gap:4px; align-items:center; justify-content:center; color:#9ba9be; font-size:12px; position:relative; }
.selected { color:var(--mint); font-weight:600; }
.nav-item.selected::before { content:""; width:23px; height:3px; border-radius:0 0 4px 4px; background:var(--mint); position:absolute; top:0; }
</style>
