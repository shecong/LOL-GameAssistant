import { computed, shallowRef } from 'vue'
import { currencies, products } from '@/data/shop.js'
import { companion } from './companion.js'
import { available, claimed, scanRewards } from './rewards.js'

const storageKey = 'sc.companion.demo.shop.v1'
const findProduct = id => products.find(item => item.id === id)

// 结算、历史和库存使用同一份订单明细，余额不单独写入存储。
function summarize(lines) {
  const cost = { silver: 0, gold: 0 }
  const items = lines.map(({ id, count }) => {
    const product = findProduct(id)
    if (!product || !Number.isInteger(count) || count <= 0 || count > product.limit) {
      throw new Error('商品或数量已变化，请刷新商店')
    }
    cost[product.currency] += product.price * count
    return { ...product, count }
  })
  if (!items.length || new Set(items.map(item => item.id)).size !== items.length) {
    throw new Error('请重新选择商品')
  }
  return { items, cost }
}

function restore() {
  try {
    const stored = uni.getStorageSync(storageKey)
    if (!Array.isArray(stored)) return []
    const used = {}
    const spent = { silver: 0, gold: 0 }
    for (const order of stored) {
      if (!Number.isSafeInteger(order.time) || order.time <= 0 || order.time > 8640000000000000) return []
      const { items, cost } = summarize(order.lines)
      for (const item of items) {
        used[item.id] = (used[item.id] || 0) + item.count
        if (used[item.id] > item.limit) return []
      }
      spent.silver += cost.silver
      spent.gold += cost.gold
    }
    return spent.silver <= currencies.silver.initial + 20 && spent.gold <= currencies.gold.initial ? stored : []
  } catch { return [] }
}

const orders = shallowRef(restore())
export const receipts = computed(() => available.value
  ? orders.value.map(order => ({ time: order.time, ...summarize(order.lines) })) : [])
export const signedIn = computed(() => claimed.value.some(reward => reward.id === 'poro'))
export const wallet = computed(() => {
  if (!available.value) return { silver: 0, gold: 0 }
  const money = { silver: currencies.silver.initial + (signedIn.value ? 20 : 0), gold: currencies.gold.initial }
  for (const order of receipts.value) {
    money.silver -= order.cost.silver
    money.gold -= order.cost.gold
  }
  // 演示礼包可以单独重置，已经花掉的签到赏银不能重复兑换。
  money.silver = Math.max(0, money.silver)
  return money
})
export const stock = computed(() => {
  const remaining = {}
  for (const item of products) remaining[item.id] = item.limit
  for (const order of receipts.value) {
    for (const item of order.items) remaining[item.id] -= item.count
  }
  return remaining
})

export function refreshShop() {
  scanRewards()
  orders.value = restore()
}

export function quote(counts) {
  const lines = Object.entries(counts).map(([id, count]) => ({ id, count }))
  const { items, cost } = summarize(lines)
  if (items.some(item => stock.value[item.id] < item.count)) throw new Error('剩余次数不足，请重新选择')
  const after = { silver: wallet.value.silver - cost.silver, gold: wallet.value.gold - cost.gold }
  return { lines, items, cost, after, total: items.reduce((sum, item) => sum + item.count, 0) }
}

export function reviewShop(counts) {
  if (!available.value) throw new Error('请先连接演示电脑')
  const bill = counts ? quote(counts) : null
  if (bill && (bill.after.silver < 0 || bill.after.gold < 0)) throw new Error('余额不足，请调整商品数量')
  return {
    session: companion.session, snapshot: orders.value, bonus: signedIn.value,
    expires: Date.now() + 60000, bill
  }
}

// 确认时复核本机记录、签到赏银与会话。保存成功后替换订单快照，使同一次确认立即失效。
export function commitShop(review) {
  scanRewards()
  if (!available.value || companion.session !== review.session || orders.value !== review.snapshot
    || signedIn.value !== review.bonus || Date.now() >= review.expires
    || JSON.stringify(restore()) !== JSON.stringify(orders.value)) {
    throw new Error('确认已过期，请刷新商店')
  }
  const { bill } = review
  let next = []
  if (bill) {
    const counts = {}
    for (const line of bill.lines) counts[line.id] = line.count
    const fresh = reviewShop(counts).bill
    if (JSON.stringify(fresh) !== JSON.stringify(bill)) throw new Error('订单已变化，请重新确认')
    next = [{ time: Date.now(), lines: fresh.lines }, ...orders.value]
  }
  try { uni.setStorageSync(storageKey, next) }
  catch { throw new Error('本机存储不可用，操作未生效') }
  orders.value = next
}
