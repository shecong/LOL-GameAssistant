import { readFileSync } from 'node:fs'
import { registerHooks } from 'node:module'

export const mobile = new URL('../../../LOL-Mobile/', import.meta.url)
export const mayhem = new URL('features/mayhem/', mobile)

// uni-app 允许直接导入 JSON。只为手机端源码适配 Node 22.15+/24 的加载方式。
registerHooks({
  load(url, context, next) {
    if (url.startsWith(mayhem.href) && url.endsWith('.json')) {
      const data = JSON.parse(readFileSync(new URL(url), 'utf8'))
      return { format: 'module', shortCircuit: true, source: 'export default ' + JSON.stringify(data) }
    }
    if (url.startsWith(mobile.href) && url.endsWith('.js')) {
      return next(url, { ...context, format: 'module' })
    }
    return next(url, context)
  }
})

export async function loadMayhem() {
  const names = ['catalog', 'heroes', 'gearRules', 'interactions', 'affinity', 'planner', 'session']
  return Object.assign({}, ...await Promise.all(names.map(name => import(new URL(name + '.js', mayhem)))))
}
