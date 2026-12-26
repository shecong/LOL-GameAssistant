// 所有玩家、设备、库存与对局均为本地示例。英雄和装备沿用 Data Dragon 标识。
export const profile = { name: '晚风入峡谷', region: '艾欧尼亚', rank: '璀璨钻石 II', lp: 68 }
export const owned = ['Ahri_0', 'Ahri_27', 'Jinx_4', 'Yasuo_9', 'Ahri_15', 'Lux_7', 'Ahri_14', 'Ahri_17']

const positions = ['上路', '打野', '中路', '下路', '辅助']
function team(rows) {
  return rows.map(([hero, level, kills, deaths, assists, cs], index) =>
    ({ hero, level, kills, deaths, assists, cs, role: positions[index] }))
}
const allies = team([
  ['Gwen', 12, 3, 2, 5, 152], ['LeeSin', 11, 4, 3, 9, 113],
  ['Ahri', 13, 6, 2, 8, 168], ['Jinx', 11, 5, 4, 6, 163], ['Thresh', 9, 0, 3, 13, 24]
])
const rivals = team([
  ['Aatrox', 12, 2, 3, 3, 141], ['Viego', 10, 5, 4, 5, 109],
  ['Yasuo', 11, 3, 5, 2, 145], ['Kaisa', 11, 3, 3, 5, 158], ['Lux', 9, 1, 3, 7, 19]
])
export const live = {
  time: '18:42', queue: '单双排位', map: '召唤师峡谷', skinId: 'Ahri_27',
  me: { ...allies[2], title: '九尾妖狐' }, gold: 862, allies, rivals,
  equipment: [
    [6655, '卢登的回声'], [3020, '法师之靴'], [4645, '影焰'],
    [1058, '无用大棒'], [2055, '控制守卫'], [3340, '侦察守卫']
  ]
}

export const history = [
  ['m01','Ahri',true,'排位','今天 12:35','32:02',8,3,11,204,12350,28712,28],
  ['m02','Jinx',false,'排位','今天 11:48','27:46',4,6,7,180,11042,19300,19],
  ['m03','Yasuo',true,'匹配','昨天 22:15','28:09',9,2,8,227,14605,26331,26],
  ['m04','Lux',true,'大乱斗','昨天 21:22','17:30',7,5,23,45,10940,31055,41],
  ['m05','Gwen',true,'排位','昨天 20:19','35:06',6,4,9,264,15129,27264,31],
  ['m06','Ahri',false,'排位','周三 21:13','25:53',3,4,5,171,10724,17792,13],
  ['m07','Kaisa',true,'匹配','周三 20:28','32:17',11,4,5,246,15418,27994,32],
  ['m08','Lux',false,'大乱斗','周二 22:01','22:35',9,8,18,41,13557,34901,33],
  ['m09','LeeSin',false,'排位','周二 21:21','27:46',3,6,4,140,9271,15290,15],
  ['m10','Ahri',true,'排位','周一 19:47','34:25',10,3,13,259,15679,31592,35]
].map(([id, hero, win, mode, when, duration, kills, deaths, assists, cs, gold, damage, teamKills]) =>
  ({ id, hero, win, mode, when, duration, kills, deaths, assists, cs, gold, damage, teamKills }))
