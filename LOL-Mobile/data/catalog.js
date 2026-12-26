// 静态资源与英雄标识，不记录任何账号的拥有状态。
const names = {
  Ahri: '阿狸', Gwen: '格温', LeeSin: '李青', Jinx: '金克丝', Thresh: '锤石',
  Aatrox: '亚托克斯', Viego: '佛耶戈', Yasuo: '亚索', Kaisa: '卡莎', Lux: '拉克丝'
}
export const champion = key => names[key] || '未知英雄'
export const portrait = key => '/static/champions/' + key + '.png'
export const splash = id => '/static/skins/' + id + '.jpg'
export const itemIcon = id => '/static/items/' + id + '.png'
export const runeIcon = id => '/static/runes/' + id + '.png'
export const spellIcon = id => '/static/spells/' + id + '.png'

export const skins = [
  ['Ahri_27', '灵魂莲华'], ['Jinx_4', '星之守护者'],
  ['Yasuo_9', '黑夜使者'], ['Ahri_15', 'K/DA'],
  ['Lux_7', '大元素使'], ['Ahri_28', 'K/DA ALL OUT'],
  ['Jinx_2', '神龙烈焰'], ['Ahri_14', '星之守护者'],
  ['Lux_6', '星之守护者'], ['Yasuo_2', '源计划：风'],
  ['Ahri_7', '电玩女神'], ['Ahri_17', '永恒之森'], ['Ahri_0', '基础皮肤']
].map(([id, name]) => ({ id, hero: id.split('_')[0], name }))
export const findSkin = id => skins.find(s => s.id === id)
