// 仅用于演示。每个 id 代表一组可领一次的奖励，活动目录另列扫描结果。
export const demoRewards = [
  { id: 'daily', source: '商城', title: '每日精粹箱', detail: '免费领取 1 个', icon: 'chest', color: '#77bbff' },
  { id: 'pass', source: '战令', title: '第 12 级奖励', detail: '神话精萃 × 5', icon: 'gem', color: '#c6a5ff' },
  { id: 'poro', source: '好运魄罗', title: '签到 7 天礼包', detail: '魄罗赏银 × 20', icon: 'gift', color: '#64e4ca' },
  {
    id: 'choice', source: '待选礼包', title: '峡谷补给包', detail: '任选 1 项', icon: 'chest', color: '#ffd18d',
    options: ['蓝色精萃 × 500', '橙色精萃 × 100', '海克斯科技钥匙碎片 × 1']
  }
]
