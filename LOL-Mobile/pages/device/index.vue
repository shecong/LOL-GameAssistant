<template>
  <view class="screen detail">
    <PageHeader title="电脑连接" back />
    <button class="secondary actual" @tap="showRelay">
      <ScIcon name="desktop" color="#64e4ca" :size="19" />切换到真实设备连接
      <ScIcon name="chevron-right" :size="15" />
    </button>
    <view class="panel identity">
      <view class="computer row"><ScIcon name="desktop" color="#64e4ca" :size="36" /></view>
      <view class="section-title">{{ companion.session.paired ? deviceName : '绑定演示电脑' }}</view>
      <view class="row state" :class="current ? 'mint' : 'muted'"><view class="dot" />{{ status }}</view>
    </view>
    <template v-if="companion.session.paired">
      <view class="section">
        <view class="section-head"><text class="section-title">游戏阶段</text></view>
        <view class="row phase-bar">
          <button v-for="(label, key) in manualPhases" :key="key" :disabled="!current"
            :class="{ active: current && current.phase === key }" @tap="simulate('phase', key)">
            {{ label }}
          </button>
        </view>
        <view class="note">{{ current ? '当前处于' + phases[current.phase] + '阶段。切换阶段会结束正在进行的匹配。' : '电脑离线，已暂停显示对局和战绩。' }}</view>
      </view>
      <button class="connect" :class="current ? 'secondary' : 'primary'" @tap="simulate(current ? 'disconnect' : 'connect')">
        {{ current ? '模拟电脑离线' : '重新连接演示电脑' }}
      </button>
      <button class="unbind" @tap="unbind">解除绑定</button>
    </template>
    <template v-else-if="!pending">
      <view class="section">
        <view class="section-title">输入配对码</view>
        <view class="note">本机演示码为 {{ demoCode }}，请勿输入真实验证码。</view>
        <input v-model="code" class="code numeric" type="number" maxlength="6" placeholder="6 位演示码"
          placeholder-style="color:#9ba9be;font-size:16px;letter-spacing:1px" confirm-type="done"
          @confirm="requestPair" @input="error = ''" />
        <view v-if="error" class="error">{{ error }}</view>
        <button class="primary" :disabled="code.length !== 6" @tap="requestPair">申请绑定</button>
      </view>
    </template>
    <view v-else class="section">
      <view class="section-title">等待电脑确认</view>
      <view class="note">模拟电脑端确认，授权这台手机查看对局和皮肤库存。</view>
      <button class="primary connect" @tap="approve">模拟电脑同意</button>
      <button class="cancel" @tap="reset">取消配对</button>
    </view>
    <view class="demo-note row">
      <ScIcon name="info" :size="17" />
      <text class="grow">演示模式仅在本机切换状态，未连接实际电脑或服务器。</text>
    </view>
  </view>
</template>

<script setup>
import { ref } from 'vue'
import { showRelay } from '@/stores/relay.js'
import { current, companion, status, simulate, demoCode, phases, manualPhases, deviceName } from '@/stores/companion.js'
import ScIcon from '@/components/ScIcon.vue'
import PageHeader from '@/components/PageHeader.vue'

const code = ref('')
const error = ref('')
const pending = ref(false)
function requestPair() {
  if (code.value !== demoCode) {
    error.value = '演示码不正确，请重新输入'
    return
  }
  pending.value = true
  uni.hideKeyboard()
}
function reset() {
  code.value = ''
  error.value = ''
  pending.value = false
}
function approve() {
  simulate('pair', code.value)
  reset()
}
function unbind() {
  uni.showModal({
    title: '解除演示绑定？',
    content: '对局和战绩将隐藏，本机收藏与首选皮肤会保留。',
    confirmText: '解除绑定',
    success: result => {
      if (result.confirm) {
        reset()
        simulate('unbind')
      }
    }
  })
}
</script>

<style scoped>
.actual { margin-bottom:16px; color:var(--mint); background:var(--tint); }
.identity { padding:32px 16px 28px; background:radial-gradient(ellipse at 50% 0,#20403f,transparent 70%),var(--panel); text-align:center; }
.computer { justify-content:center; width:76px; height:76px; background:rgba(100,228,202,.1); border:1px solid rgba(100,228,202,.2); border-radius:25px; margin:0 auto 16px; }
.state { justify-content:center; font-size:13px; gap:7px; margin-top:6px; }
.phase-bar { padding:5px; border-radius:14px; background:var(--panel); }
.phase-bar button { flex:1; height:40px; text-align:center; color:var(--muted); border-radius:10px; }
.phase-bar .active { color:var(--mint); background:var(--tint); font-weight:600; }
.connect { margin-top:26px; }
.unbind, .cancel { min-height:48px; margin:8px auto 0; padding:0 18px; text-align:center; color:var(--red); }
.cancel { color:var(--muted); }
.code { height:66px; text-align:center; border-radius:14px; background:var(--panel); border:1px solid var(--line); font-size:24px; padding-left:8px; letter-spacing:8px; margin:16px 0; }
.error { font-size:13px; color:var(--red); margin:-5px 0 14px; }
.demo-note { gap:10px; align-items:flex-start; color:var(--muted); margin-top:24px; padding:16px 4px; border-top:1px solid var(--line); font-size:12px; line-height:1.65; }
</style>
