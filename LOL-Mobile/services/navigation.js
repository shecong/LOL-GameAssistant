// 在匹配、选人和装备页之间往返时复用已有页面，避免反复压栈。
function toolPage(name) {
  const route = 'pages/' + name + '/index'
  const pages = getCurrentPages()
  const depth = pages.slice().reverse().findIndex(page => page.route === route)
  if (depth > 0) uni.navigateBack({ delta: depth })
  else if (depth < 0) uni.navigateTo({ url: '/' + route })
}

export const openQueue = () => toolPage('queue')
export const openRunes = () => toolPage('runes')
export const openShop = () => toolPage('shop')
export const openHistory = () => toolPage('history')
export const openBattle = () => uni.reLaunch({ url: '/pages/index/index?tab=battle' })

export function openDevice() {
  toolPage('device')
}

export function openSkin(id) {
  uni.navigateTo({ url: '/pages/skin/index?id=' + encodeURIComponent(id) })
}

export function openWardrobe(id) {
  const query = typeof id === 'string' ? '?id=' + encodeURIComponent(id) : ''
  uni.navigateTo({ url: '/pages/wardrobe/index' + query })
}

export function openRewards() {
  toolPage('rewards')
}

export function openMatch(id) {
  uni.navigateTo({ url: '/pages/match/index?id=' + encodeURIComponent(id) })
}

export function goBack() {
  if (getCurrentPages().length > 1) uni.navigateBack()
  else uni.reLaunch({ url: '/pages/index/index' })
}
