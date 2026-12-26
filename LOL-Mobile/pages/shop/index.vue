<template>
  <view class="screen detail shop-screen">
    <PageHeader title="魄罗商店" back />
    <NoConnection v-if="!current" />
    <view v-else-if="!available" class="panel empty muted">仅演示账号可体验模拟兑换</view>
    <template v-else>
      <view class="panel purse">
        <view class="between account">
          <text class="truncate">{{ current.profile.name }} · {{ current.profile.region }}</text>
          <button class="row refresh" @tap="rescan"><ScIcon name="refresh" :size="15" />刷新</button>
        </view>
        <view class="row">
          <view v-for="(currency, key) in currencies" :key="key" class="row grow balance">
            <view class="coin row" :style="{ background: currency.color + '20' }">
              <ScIcon name="coins" :size="22" :color="currency.color" />
            </view>
            <view>
              <view class="small" :style="{ color: currency.color }">魄罗{{ currency.name }}</view>
              <view class="numeric number">{{ wallet[key] }}</view>
            </view>
          </view>
        </view>
        <view v-if="signedIn" class="small bonus">好运魄罗签到礼包已计入 20 赏银</view>
        <button v-else class="row small bonus" @tap="openRewards">
          领取签到礼包可得 20 赏银 <text class="mint">去领取</text><ScIcon name="chevron-right" color="#64e4ca" :size="14" />
        </button>
      </view>

      <view class="between toolbar">
        <view class="row tabs">
          <button :class="{ chosen: !history }" @tap="history = false">兑换商品</button>
          <button :class="{ chosen: history }" @tap="history = true">兑换记录 {{ receipts.length }}</button>
        </view>
        <button v-if="!history && bill" class="muted small clear" @tap="counts = {}">清空勾选</button>
      </view>
      <template v-if="!history">
        <view class="row categories">
          <button v-for="type in categories" :key="type" class="chip" :class="{ active: category === type }"
            :aria-pressed="category === type" @tap="category = type">{{ type }}</button>
        </view>
        <view class="goods">
          <view v-for="item in visible" :key="item.id" class="panel product" :class="{ selected: counts[item.id] }">
            <button class="pick" :disabled="!!reason(item)" :aria-pressed="!!counts[item.id]"
              :aria-label="item.name + item.type" @tap="toggle(item)">
              <view class="art row" :class="{ consumable: item.icon }">
                <image v-if="item.art" class="artwork" mode="aspectFill" :src="item.art" />
                <image v-else-if="item.hero" class="portrait" mode="aspectFill" :src="item.hero" />
                <ScIcon v-else :name="item.icon" :size="42" :color="item.color" />
                <text class="tag">{{ item.type }}</text>
                <view v-if="!reason(item)" class="tick row">
                  <ScIcon v-if="counts[item.id]" name="check" color="#0d2a25" :size="15" />
                </view>
              </view>
              <view class="label">{{ item.name }}</view>
              <view class="price row numeric" :style="{ color: currencies[item.currency].color }">
                <ScIcon name="coins" :size="15" :color="currencies[item.currency].color" />
                {{ item.price }} {{ currencies[item.currency].name }}
              </view>
            </button>
            <view class="between adjust">
              <text class="small muted">{{ reason(item) || '剩 ' + stock[item.id] + ' 份' }}</text>
              <view v-if="counts[item.id]" class="row stepper">
                <button class="row step" :aria-label="'减少' + item.name" @tap="change(item, -1)">
                  <ScIcon name="minus" :size="15" color="#f3f6fc" />
                </button>
                <text class="numeric">{{ counts[item.id] }}</text>
                <button class="row step" :disabled="counts[item.id] >= stock[item.id]"
                  :aria-label="'增加' + item.name" @tap="change(item, 1)">
                  <ScIcon name="plus" :size="15" :color="counts[item.id] >= stock[item.id] ? '#9ba9be' : '#f3f6fc'" />
                </button>
              </view>
              <button v-else-if="!reason(item)" class="row add" :aria-label="'选中' + item.name" @tap="toggle(item)">
                <ScIcon name="plus" color="#64e4ca" :size="17" />
              </button>
            </view>
          </view>
        </view>
        <view class="checkout">
          <view class="between checkout-inner">
            <view class="grow">
              <view class="small" :class="shortage ? 'warning' : 'muted'">
                {{ shortage || (bill ? '已选 ' + bill.items.length + ' 种，共 ' + bill.total + ' 份' : '仅在本机模拟，不消耗真实余额') }}
              </view>
              <view v-if="bill" class="numeric total">{{ formatCost(bill.cost) }}</view>
            </view>
            <button class="primary review" :disabled="!bill || !!shortage" @tap="preview(false)">核对兑换</button>
          </view>
        </view>
      </template>

      <template v-else>
        <view v-if="!receipts.length" class="panel empty muted">
          <ScIcon name="history" :size="28" />
          <view>暂无模拟兑换记录</view>
        </view>
        <view v-for="(order, index) in receipts" :key="index" class="panel receipt">
          <view class="between small">
            <text class="muted numeric">{{ formatTime(order.time) }}</text>
            <text class="mint">模拟兑换完成</text>
          </view>
          <view v-for="item in order.items" :key="item.id" class="row line">
            <image v-if="item.hero || item.art" :src="item.hero || item.art" mode="aspectFill" class="thumb" />
            <ScIcon v-else :name="item.icon" :color="item.color" :size="30" />
            <view class="grow">{{ item.name }}<view class="muted small">{{ item.type }}</view></view>
            <text>× {{ item.count }}</text>
          </view>
          <view class="between receipt-cost"><text class="muted small">合计</text>{{ formatCost(order.cost) }}</view>
        </view>
        <button v-if="receipts.length" class="reset muted" @tap="preview(true)">重置演示商店</button>
      </template>

      <view v-if="review" class="shade" @tap.self="review = null">
        <view class="sheet">
          <view class="between">
            <text class="section-title">{{ review.bill ? '核对兑换' : '重置演示商店？' }}</text>
            <button class="row close" aria-label="关闭" @tap="review = null"><ScIcon name="clear" /></button>
          </view>
          <template v-if="review.bill">
            <scroll-view scroll-y class="preview">
              <view v-for="item in review.bill.items" :key="item.id" class="between line">
                <view class="grow">{{ item.name }}<view class="muted small">{{ item.type }} · {{ item.count }} 份</view></view>
                <text class="numeric">{{ item.price * item.count }} {{ currencies[item.currency].name }}</text>
              </view>
            </scroll-view>
            <view class="receipt-cost">
              <view class="between"><text class="muted">合计</text><text class="numeric">{{ formatCost(review.bill.cost) }}</text></view>
              <view class="between after"><text class="muted">兑换后</text><text class="numeric mint">{{ formatCost(review.bill.after, true) }}</text></view>
            </view>
            <view class="note">本次仅模拟扣减余额和限购次数，游戏账号不会收到物品。</view>
          </template>
          <view v-else class="note">将清空本机兑换记录并恢复商品库存和余额，保留奖励中心的领取记录。</view>
          <view class="row actions">
            <button class="secondary grow" @tap="review = null">取消</button>
            <button class="primary grow" @tap="submit">{{ review.bill ? '模拟兑换' : '确认重置' }}</button>
          </view>
        </view>
      </view>
    </template>
  </view>
</template>

<script setup>
import { computed, ref, shallowRef } from 'vue'
import { onBackPress, onHide, onShow } from '@dcloudio/uni-app'
import PageHeader from '@/components/PageHeader.vue'
import ScIcon from '@/components/ScIcon.vue'
import NoConnection from '@/components/NoConnection.vue'
import { products, currencies } from '@/data/shop.js'
import { current } from '@/stores/companion.js'
import { available } from '@/stores/rewards.js'
import { openRewards } from '@/services/navigation.js'
import { wallet, signedIn, stock, receipts, refreshShop, quote, reviewShop, commitShop } from '@/stores/shop.js'

const categories = ['全部', ...new Set(products.map(item => item.type))]
const category = ref('全部')
const history = ref(false)
const counts = ref({})
const review = shallowRef(null)
const visible = computed(() => products.filter(item => category.value === '全部' || item.type === category.value))
const bill = computed(() => available.value && Object.keys(counts.value).length ? quote(counts.value) : null)
const shortage = computed(() => {
  if (!bill.value) return ''
  return Object.keys(currencies).filter(key => bill.value.after[key] < 0)
    .map(key => currencies[key].name + '差 ' + -bill.value.after[key]).join(' · ')
})
function formatCost(cost, includeZero = false) {
  return Object.keys(currencies).filter(key => includeZero || cost[key])
    .map(key => cost[key] + ' ' + currencies[key].name).join(' + ')
}
function formatTime(value) {
  const d = new Date(value)
  const pad = n => String(n).padStart(2, '0')
  return d.getFullYear() + '-' + pad(d.getMonth() + 1) + '-' + pad(d.getDate()) + ' ' + pad(d.getHours()) + ':' + pad(d.getMinutes())
}
function reason(item) {
  if (!stock.value[item.id]) return '已达限购'
  return item.price > wallet.value[item.currency] ? '余额不足' : ''
}
function toggle(item) {
  if (reason(item)) return
  if (counts.value[item.id]) delete counts.value[item.id]
  else counts.value[item.id] = 1
}
function change(item, delta) {
  const quantity = counts.value[item.id] + delta
  if (!quantity) delete counts.value[item.id]
  else if (quantity <= stock.value[item.id]) counts.value[item.id] = quantity
}
const toast = title => uni.showToast({ title, icon: 'none' })
function refresh() {
  counts.value = {}
  review.value = null
  refreshShop()
}
function rescan() {
  refresh()
  toast('余额和商品已刷新')
}
function preview(reset) {
  try { review.value = reviewShop(reset ? null : counts.value) }
  catch (error) { toast(error.message) }
}
function submit() {
  const order = review.value
  if (!order) return
  review.value = null
  try {
    commitShop(order)
    counts.value = {}
    if (!order.bill) history.value = false
    toast(order.bill ? '已模拟兑换 ' + order.bill.total + ' 份' : '演示商店已重置')
  } catch (error) {
    refresh()
    toast(error.message)
  }
}
onShow(refresh)
onHide(() => { review.value = null })
onBackPress(event => {
  if (!review.value || event.from === 'navigateBack') return false
  review.value = null
  return true
})
</script>

<style scoped>
.shop-screen { padding-bottom:calc(112px + env(safe-area-inset-bottom,0px)); }
.purse { padding:4px 16px 13px; background:radial-gradient(ellipse at 5% 0,#264363,transparent 75%),radial-gradient(ellipse at 95% 70%,#3b3027,transparent 65%),var(--panel); }
.account { margin-bottom:6px; color:#cbd7eb; font-size:12px; }
.refresh { gap:5px; min-height:40px; flex:none; padding-left:12px; }
.balance { gap:10px; }
.balance + .balance { padding-left:16px; border-left:1px solid rgba(255,255,255,.14); }
.coin { width:39px; height:39px; justify-content:center; border-radius:50%; }
.number { font-size:25px; line-height:1.25; font-weight:700; }
.bonus { margin-top:15px; padding-top:11px; border-top:1px solid var(--line); color:#c3cddd; }
button.bonus { gap:4px; min-height:40px; width:100%; }
.bonus .mint { margin-left:auto; }
.toolbar { margin:10px 0; }
.tabs { gap:18px; }
.tabs button,.clear { min-height:44px; color:var(--muted); }
.tabs .chosen { position:relative; font-weight:650; color:var(--text); }
.chosen::before { content:""; position:absolute; left:50%; bottom:0; width:22px; height:3px; background:var(--mint); transform:translateX(-50%); border-radius:4px; }
.categories { gap:6px; flex-wrap:wrap; margin-bottom:14px; }
.goods { display:grid; grid-template-columns:repeat(2,minmax(0,1fr)); gap:12px; }
.product { border-radius:15px; display:flex; flex-direction:column; }
.product.selected { border-color:var(--mint); background:#17282c; }
.pick { width:100%; text-align:left; }
.art { height:clamp(92px,27vw,136px); justify-content:center; overflow:hidden; position:relative; background:radial-gradient(circle,#364766,#172339); }
.consumable { background:radial-gradient(circle,#43385d,#242239); }
.artwork { width:100%; height:100%; }
.portrait { width:68px; height:68px; border:2px solid #8eacc7; border-radius:50%; }
.tag,.tick { position:absolute; background:rgba(7,12,22,.78); color:var(--text); }
.tag { left:7px; bottom:7px; font-size:10px; border-radius:6px; padding:3px 6px; }
.tick { right:8px; top:8px; width:21px; height:21px; border:1px solid rgba(255,255,255,.65); border-radius:50%; justify-content:center; }
.selected .tick { background:var(--mint); border-color:var(--mint); }
.label { margin:10px 10px 3px; font-weight:600; font-size:13px; }
.price { margin:0 10px; gap:4px; font-weight:600; font-size:13px; }
.adjust { padding:2px 6px 5px 10px; margin-top:auto; min-height:46px; flex-wrap:wrap; }
.stepper { font-size:13px; border-radius:11px; background:rgba(255,255,255,.06); }
.step,.add { width:34px; height:36px; justify-content:center; }
.add { border-radius:11px; background:var(--tint); }
.checkout,.shade { position:fixed; left:0; right:0; bottom:0; z-index:5; }
.checkout { background:var(--bg); border-top:1px solid var(--line); }
.checkout-inner { margin:auto; max-width:540px; padding:13px 16px calc(13px + env(safe-area-inset-bottom,0px)); gap:8px; }
.warning { color:var(--red); }
.total { font-weight:650; margin-top:3px; }
.review { width:106px; flex:none; min-height:44px; font-size:14px; }
.shade { z-index:10; top:0; background:rgba(3,6,12,.68); display:flex; align-items:flex-end; justify-content:center; }
.sheet { width:100%; max-width:540px; padding:12px 18px calc(18px + env(safe-area-inset-bottom,0px)); border-radius:22px 22px 0 0; background:var(--panel); max-height:90vh; overflow:auto; }
.close { justify-content:center; width:44px; height:44px; margin-right:-10px; }
.preview { max-height:38vh; }
.line { gap:10px; margin:12px 0; font-size:13px; }
.receipt-cost { padding-top:12px; border-top:1px solid var(--line); }
.after { margin-top:8px; font-size:13px; }
.actions { gap:10px; margin-top:16px; }
.receipt { margin-top:12px; padding:16px; }
.thumb { width:38px; height:38px; border-radius:9px; }
.reset { margin:12px auto 0; min-height:48px; padding:0 10px; }
.empty { text-align:center; padding:32px 12px; }
.empty view { margin-top:10px; }
@media (max-width:359px) {
  .categories .chip { padding:0 9px; font-size:12px; }
  .goods { gap:8px; }
  .step { width:30px; }
  .adjust { padding-left:8px; }
  .label { font-size:12px; }
  .tabs { gap:12px; }
}
</style>
