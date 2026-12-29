<template>
  <view class="screen detail">
    <view class="between head">
      <view class="row brand"><image class="logo" src="/static/sc-icon.png" />手机伴侣</view>
      <button v-if="allowPairing" class="link" :disabled="busyPairing || revoking || !!currentCommand" @tap="showDemo">
        演示模式<ScIcon name="chevron-right" :size="15" />
      </button>
    </view>

    <view v-if="!allowPairing" class="panel preview">
      <image class="preview-art" src="/static/skins/Ahri_17.jpg" mode="aspectFill" />
      <view class="intro">
        <view class="row indicator mint"><view class="dot" />本地演示</view>
        <view class="title">体验手机伴侣</view>
        <view class="subtitle">模拟匹配、换肤和实时对局</view>
        <button class="primary" @tap="showDemo">进入演示<ScIcon name="arrow" :size="18" color="#14392f" /></button>
      </view>
    </view>
    <button v-else-if="mayhem && !details" class="panel between connected-banner" @tap="details = true">
      <view class="row indicator grow"><view class="dot mint" /><text class="truncate">{{ title }} · 在线</text></view>
      <text class="small muted">{{ permissionLabel }} · 展开</text>
    </button>
    <view v-else class="panel banner" :class="{ compact: relay.bound }">
      <view class="row indicator"><view class="dot" :class="{ mint: connected }" />{{ connectionText }}</view>
      <view class="row device">
        <view class="computer row"><ScIcon name="desktop" color="#64e4ca" :size="32" /></view>
        <view class="grow">
          <view class="title truncate">{{ title }}</view>
          <view class="small subtitle">{{ subtitle }}</view>
        </view>
      </view>
      <view v-if="relay.bound" class="between host small">
        <text class="truncate grow">{{ relay.server }}</text>
        <text class="row protected" :class="{ mint: hasAccess }">
          <ScIcon :name="hasAccess ? 'shield' : 'lock'" :color="hasAccess ? '#64e4ca' : '#9ba9be'" :size="14" />
          {{ permissionLabel }}
        </text>
      </view>
      <button v-if="mayhem" class="link" @tap="details = false">收起设备详情</button>
    </view>

    <view v-if="relay.notice || relay.storageWarning || pageHint" class="message">
      <view v-if="pageHint && relay.notice !== pageHint">{{ pageHint }}</view>
      <view v-if="relay.notice">{{ relay.notice }}</view>
      <view v-if="relay.storageWarning">{{ relay.storageWarning }}</view>
    </view>

    <template v-if="relay.bound">
      <MayhemBoard v-if="mayhem" :key="mayhem.matchKey + '-' + mayhem.championId" />
      <ControlPanel />
      <LiveBoard v-if="snapshot" :roster-only="!!mayhem" />
      <view v-else class="panel section empty">
        <ScIcon :name="relay.stale ? 'clock' : 'battle'" :size="32" />
        <view class="section-title">{{ waiting }}</view>
        <view class="muted">{{ guidance }}</view>
      </view>
      <view class="section">
        <view class="section-head"><text class="section-title">设备管理</text></view>
        <view class="panel management">
          <button v-if="paused" class="row action mint" @tap="reconnectRelay">
            <ScIcon name="play" color="#64e4ca" />恢复同步
          </button>
          <button v-else class="row action" :disabled="revoking" @tap="pauseRelay">
            <ScIcon name="pause" />断开连接<text class="small muted">保留绑定</text>
          </button>
          <button v-if="!paused" class="row action" :disabled="revoking || !!currentCommand" @tap="reconnectRelay">
            <ScIcon name="refresh" />重新连接
          </button>
          <button v-if="connected || revoking" class="row action danger" :disabled="revoking" @tap="confirmUnbind">
            <ScIcon name="trash" color="#ff8392" />{{ revoking ? '正在解除绑定…' : '解除绑定' }}
          </button>
          <button v-else-if="paused" class="row action danger" @tap="confirmForget">
            <ScIcon name="trash" color="#ff8392" />仅删除本机凭据
          </button>
        </view>
        <view class="note">授权随设备绑定保留，重连后自动同步当前权限。需要收回权限时，可在电脑端关闭对应开关，或在任一端解除绑定。解绑时需连接服务器，电脑可离线。</view>
      </view>
    </template>

    <view v-else-if="busyPairing" class="panel section verification">
      <template v-if="relay.verifyCode">
        <view class="muted">核对码</view>
        <view class="digits numeric">{{ relay.verifyCode }}</view>
        <view class="section-title">{{ relay.stage === 'cancelling' ? '正在取消…' : '等待电脑确认 · ' + relay.expiresIn + ' 秒' }}</view>
        <view class="note">请保持此页面在前台。在电脑核对这四位数字和手机名称，开启需要的对局、换肤权限，再点「数字一致，绑定并保存权限」。授权后可直接用手机操作。</view>
      </template>
      <template v-else>
        <view class="section-title">正在申请绑定…</view>
        <view class="note">等待服务器验证配对码</view>
      </template>
      <button class="secondary cancel" :disabled="relay.stage === 'cancelling'" @tap="cancelPair()">取消配对</button>
    </view>

    <template v-else-if="allowPairing">
      <view class="section">
        <view class="section-head">
          <text class="section-title">配对信息</text>
          <view class="row small muted secure"><ScIcon name="lock" :size="14" />仅连接可信服务器</view>
        </view>
        <view class="panel form">
          <view class="field">
            <view class="caption">服务器地址</view>
            <input v-model="address" type="text" maxlength="256" confirm-type="next"
              placeholder="https://你的服务器域名" placeholder-style="color:#79899f" />
            <view class="small muted">与电脑端相同的 HTTPS 基地址，无需填写接口路径。</view>
          </view>
          <view class="field">
            <view class="caption">手机名称</view>
            <input v-model="phoneName" type="text" maxlength="32" confirm-type="next"
              placeholder="在电脑端显示的名称" placeholder-style="color:#79899f" />
          </view>
          <view class="field">
            <view class="between">
              <text class="caption">电脑配对码</text>
              <text class="small muted">2 分钟内有效</text>
            </view>
            <input v-model="code" class="code numeric" type="text" inputmode="numeric" maxlength="8" confirm-type="done"
              placeholder="8 位数字" placeholder-style="color:#79899f;font-size:16px;letter-spacing:1px"
              @confirm="pair" />
          </view>
          <button class="primary" :disabled="!canPair" @tap="pair">
            申请绑定<ScIcon name="arrow" color="#14392f" :size="18" />
          </button>
        </view>
      </view>
      <view class="note">在电脑同意绑定时可一次授权对局和换肤控制。授权后电脑会执行手机操作并返回结果。凭据保存在本机，请只绑定自己的设备。</view>
    </template>
  </view>
</template>

<script setup>
import { computed, ref } from 'vue'
import ScIcon from '@/components/ScIcon.vue'
import LiveBoard from './LiveBoard.vue'
import ControlPanel from './ControlPanel.vue'
import MayhemBoard from '@/features/mayhem/MayhemBoard.vue'
import { hasMayhem } from '@/features/mayhem/session.js'
import { controlState, currentCommand } from '@/stores/controls.js'
import {
  demoMode, relay, snapshot, busyPairing, requestPair, cancelPair, pauseRelay, pageHint, allowPairing,
  reconnectRelay, unbind, forgetLocal
} from '@/stores/relay.js'

const address = ref(relay.server)
const details = ref(false)
const mayhem = computed(() => hasMayhem(snapshot.value) ? snapshot.value.mayhem : null)
const code = ref('')
const phoneName = ref('手机 App')
// #ifdef H5
phoneName.value = '手机网页'
// #endif
const canPair = computed(() => !!address.value.trim() && !!phoneName.value.trim() && /^\d{8}$/.test(code.value))
const revoking = computed(() => relay.stage === 'revoking')
const paused = computed(() => relay.stage === 'paused')
const connected = computed(() => relay.stage === 'linked')
const hasAccess = computed(() => controlState.value?.matchAllowed || controlState.value?.skinAllowed)
const permissionLabel = computed(() => {
  const controls = controlState.value
  if (!controls) return '控制未就绪'
  if (controls.matchAllowed && controls.skinAllowed) return '对局和换肤已授权'
  if (controls.matchAllowed) return '对局已授权'
  return controls.skinAllowed ? '换肤已授权' : '仅查看'
})
const connectionText = computed(() => ({
  connecting: '正在连接服务器', pending: '配对申请已送达', cancelling: '正在取消申请',
  linked: '中转服务器已连接', revoking: '正在解除绑定', paused: '同步已暂停', retrying: '重新连接中'
})[relay.stage] || (relay.bound ? '等待连接' : '设备未绑定'))
const title = computed(() => relay.bound ? (relay.name || '游戏电脑') : relay.verifyCode ? '核对设备' : '绑定游戏电脑')
const subtitle = computed(() => {
  if (!relay.bound) return relay.verifyCode ? relay.server : '打开电脑端的手机伴侣，生成配对码。'
  if (!connected.value) return '已保存绑定 · 当前未同步'
  return relay.online ? '电脑在线 · 正在同步' : '电脑离线 · 等待上线'
})
const waiting = computed(() => {
  if (paused.value) return '同步已暂停'
  if (!connected.value) return '等待中转连接'
  if (!relay.online) return '等待电脑上线'
  return relay.stale ? '对局数据已过期' : '等待电脑数据'
})
const guidance = computed(() => {
  if (paused.value) return '恢复同步后会重新获取电脑状态。'
  if (!connected.value) return '连接恢复后将自动获取最新状态。'
  if (!relay.online) return '请打开电脑端并启用手机伴侣。'
  if (relay.stale) return '已 ' + relay.age + ' 秒未收到更新，旧数据已清空。'
  return '收到电脑端的第一条状态后将在这里显示。'
})

function pair() {
  if (!canPair.value || busyPairing.value || relay.bound) return
  uni.hideKeyboard()
  requestPair(address.value, code.value, phoneName.value)
  if (busyPairing.value) code.value = ''
}
function showDemo() {
  if (busyPairing.value || revoking.value || currentCommand.value) return
  demoMode.value = true
  uni.pageScrollTo({ scrollTop: 0, duration: 0 })
}
function confirmUnbind() {
  uni.showModal({
    title: '解除设备绑定？',
    content: '解除后即停止同步并撤销这台手机的控制授权。下次使用需要重新配对。',
    confirmText: '解除绑定',
    success: result => { if (result.confirm) unbind() }
  })
}
function confirmForget() {
  uni.showModal({
    title: '仅删除本机凭据？',
    content: '服务器上的绑定将保留。此操作无法恢复，请同时在电脑端解除绑定。',
    confirmText: '仅删除',
    success: result => { if (result.confirm) forgetLocal() }
  })
}
</script>

<style scoped>
.head { height:70px; }
.brand { gap:8px; font-size:22px; font-weight:700; }
.logo { height:34px; width:34px; }
.preview { position:relative; }
.preview-art { width:100%; height:100%; position:absolute; inset:0; transform:scaleX(-1); }
.intro { position:relative; padding:28px 20px; background:linear-gradient(90deg,#101b2e 0%,rgba(16,27,46,.8) 40%,rgba(16,27,46,.15) 95%); }
.intro .indicator { margin-bottom:22px; color:var(--mint); }
.intro .primary { margin-top:32px; padding:0 22px; min-height:44px; }
.banner { padding:19px; background:radial-gradient(ellipse at 10% 50%,#143d40,transparent 77%),linear-gradient(130deg,#1a303d,#192338); }
.indicator { gap:7px; color:#c1d9df; font-size:12px; }
.device { gap:14px; margin-top:16px; }
.computer { flex:none; justify-content:center; width:56px; height:56px; border-radius:18px; background:rgba(100,228,202,.10); border:1px solid rgba(100,228,202,.16); }
.title { font-size:21px; font-weight:650; }
.subtitle { margin-top:4px; color:#c8d9e6; word-break:break-all; }
.host { gap:12px; margin-top:16px; padding-top:12px; border-top:1px solid var(--line); color:#c8d9e6; }
.compact { padding:13px 16px; }
.connected-banner { gap:10px; min-height:42px; padding:8px 14px; width:100%; }
.connected-banner .small { flex:none; }
.compact .device { margin-top:9px; gap:11px; }
.compact .computer { width:46px; height:46px; border-radius:14px; }
.compact .title { font-size:18px; }
.compact .host { margin-top:10px; padding-top:9px; }
.secure,.protected { gap:4px; flex:none; }
.message { margin-top:14px; padding:12px 16px; border-radius:15px; background:rgba(255,209,141,.08); color:var(--gold); font-size:13px; }
.form { padding:17px; }
.field { margin-bottom:17px; }
.caption { margin-bottom:4px; font-weight:600; }
.field input { background:var(--bg); padding:0 14px; height:46px; line-height:46px; border-radius:12px; border:1px solid var(--line); }
.field .code { height:54px; font-size:23px; font-weight:600; letter-spacing:5px; }
.field .muted { line-height:1.7; margin-top:5px; }
.verification { text-align:center; padding:24px; }
.digits { font-size:44px; letter-spacing:10px; padding-left:10px; font-weight:700; color:var(--mint); margin:10px 0 18px; }
.cancel { margin-top:24px; }
.empty { padding:32px 18px; text-align:center; }
.empty .section-title { margin:13px 0 6px; }
.empty .muted { font-size:13px; }
.action { width:100%; min-height:54px; gap:12px; padding:10px 16px; }
.action + .action { border-top:1px solid var(--line); }
.action .muted { margin-left:auto; }
.danger { color:var(--red); }
@media(max-width:359px) { .form,.banner { padding:14px; } .device { gap:10px; } }
</style>
