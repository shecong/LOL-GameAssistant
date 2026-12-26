import { portrait, splash } from './catalog.js'

// 离线样例，每组商品只使用一种货币。商品 ID 与演示记录共同版本化。
export const currencies = {
  silver: { name: '赏银', color: '#acd5ff', initial: 280 },
  gold: { name: '赏金', color: '#ffd18d', initial: 35 }
}

export const products = [
  { id: 'lotus', name: '灵魂莲华 阿狸', type: '皮肤碎片', art: splash('Ahri_27'), currency: 'silver', price: 120, limit: 1 },
  { id: 'star', name: '星之守护者 金克丝', type: '皮肤碎片', art: splash('Jinx_4'), currency: 'gold', price: 18, limit: 1 },
  { id: 'gwen', name: '格温', type: '英雄碎片', hero: portrait('Gwen'), currency: 'silver', price: 80, limit: 2 },
  { id: 'blue', name: '蓝色精萃 × 100', type: '道具', icon: 'gem', color: '#77bbff', currency: 'silver', price: 20, limit: 3 },
  { id: 'night', name: '黑夜使者 亚索', type: '皮肤碎片', art: splash('Yasuo_9'), currency: 'gold', price: 24, limit: 1 },
  { id: 'kaisa', name: '卡莎', type: '英雄碎片', hero: portrait('Kaisa'), currency: 'silver', price: 60, limit: 2 },
  { id: 'boost', name: '双倍经验卡 · 1 天', type: '道具', icon: 'ticket', color: '#ffd18d', currency: 'gold', price: 8, limit: 3 },
  { id: 'lux', name: '大元素使 拉克丝', type: '皮肤碎片', art: splash('Lux_7'), currency: 'gold', price: 40, limit: 1 }
]
