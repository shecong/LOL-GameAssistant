import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'
import test from 'node:test'
import { mobile } from './load.mjs'

const { chromium } = createRequire(import.meta.url)('playwright')
const root = new URL('unpackage/dist/build/h5/', mobile)
const origin = 'http://127.0.0.1:31856'
const legacy = {
  clientOnline: true, phase: 'playing', champion: '维鲁斯', gameSeconds: 333, gold: 1500,
  players: [{ ally: true, champion: '维鲁斯', self: true }, { ally: false, champion: '安妮' }]
}
const mayhem = { championId: 110, matchKey: 'b'.repeat(32), items: [], shop: [], routes: [], augmentIds: [] }
const format = value => JSON.stringify(value) + '\x1e'

// 不启用本机服务，不使用已有浏览器配置。网页资源和模拟中继都在隔离的浏览器上下文中提供。
test('编译后的 H5 在手机视口切换旧记分板、预选、实选、冲突、重连和结算', async t => {
  const browser = await chromium.launch({ headless: true, executablePath: process.env.MAYHEM_BROWSER })
  t.after(() => browser.close())
  const page = await browser.newPage({ isMobile: true, hasTouch: true, viewport: { width: 360, height: 780 } })
  page.setDefaultTimeout(7000)
  const errors = []
  const requests = []
  page.on('pageerror', error => errors.push(error.message))
  await page.route('**/*', route => {
    const url = new URL(route.request().url())
    if (url.origin !== origin || !(url.pathname === '/' || /^\/assets\/[a-zA-Z0-9_.-]+$/.test(url.pathname))) {
      return route.abort()
    }
    const path = fileURLToPath(new URL(url.pathname.slice(1) || 'index.html', root))
    return route.fulfill({ path })
  })
  await page.addInitScript(server => {
    localStorage.setItem('sc.companion.binding.v1', JSON.stringify({
      type: 'object', data: { server, name: '回归专用', token: 'c'.repeat(64) }
    }))
  }, origin)
  let push
  let frame = legacy
  await page.routeWebSocket('**/*', socket => {
    push = (target, value) => socket.send(format({ type: 1, target, arguments: [value] }))
    socket.onMessage(text => {
      for (const part of text.split('\x1e').filter(Boolean)) {
        const request = JSON.parse(part)
        if (request.protocol === 'json') socket.send(format({}))
        if (request.target) requests.push(request.target)
        if (request.target === 'HelloMobile') {
          socket.send(format({ type: 3, invocationId: request.invocationId, result: true }))
          push('PeerChanged', { online: true, bound: true })
          push('Snapshot', frame)
        }
      }
    })
  })
  const update = fields => { frame = { ...legacy, ...fields }; push('Snapshot', frame) }
  const text = value => page.getByText(value, { exact: true }).first()
  const fit = async () => assert.ok(await page.evaluate(() =>
    document.documentElement.scrollWidth <= window.innerWidth && document.body.scrollWidth <= window.innerWidth))
  await page.goto(origin + '/')
  await text('实时对局').waitFor()
  await text('05:33').waitFor()
  await fit()
  update({ phase: 'draft', mayhem })
  await text('选人阶段').waitFor()
  await text('攻击特效').tap()
  await page.locator('.suggestions .chip').first().tap()
  await text('加入试配，继续比较').tap()
  await text('试配出装').waitFor()
  assert.equal(await page.locator('.confirm').count(), 0)
  update({ mayhem: { ...mayhem, offer: { cards: [1004, 1036, 0], remainingSeconds: 15 } } })
  await text('本轮候选').waitFor()
  await page.locator('.offer').filter({ hasText: '回归基本功' }).tap()
  await page.locator('.confirm').tap()
  await text('本轮已记').waitFor()
  frame = { ...legacy, mayhem: { ...mayhem, offer: { cards: [1088, 1030, 0], remainingSeconds: 15 } } }
  await page.reload()
  await text('本轮候选').waitFor()
  assert.match(await page.locator('.offer').first().innerText(), /尤里卡/)
  assert.match(await page.locator('.offer .conflict').innerText(), /回归基本功/)
  await page.locator('.offer').filter({ hasText: '终极刷新' }).tap()
  await page.locator('.relations .conflict').first().waitFor()
  await fit()
  await page.setViewportSize({ width: 320, height: 640 })
  await fit()
  update({ phase: 'results' })
  await text('对局结算').waitFor()
  assert.equal(await page.evaluate(() => localStorage.getItem('sc.companion.mayhem.round.v1')), null)
  assert.deepEqual(requests, ['HelloMobile', 'HelloMobile'])
  assert.deepEqual(errors, [])
})
