// tools/resources/generate-mobile-mayhem.ps1 从桌面资源与 Data Dragon 中文物品表生成。
import rows from './augments.json'
import items from './items.json'

export const augments = rows.map(([id, name, rarity, description]) => ({ id, name, rarity, description }))
const index = new Map(augments.map(a => [a.id, a]))
export const augment = id => index.get(id) || { id, name: '强化 #' + id, rarity: null, description: '' }

// 16.24.1 的极地大乱斗配方与标价只作估算，物品名优先显示电脑端实际读数。
const stock = new Map(items.map(([id, name, gold, parts]) => [id, { id, name, gold, parts }]))
export const item = id => stock.get(id)
