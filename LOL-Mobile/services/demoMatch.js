import { champion } from '@/data/catalog.js'
import { live, history } from '@/data/demo.js'

const toSeconds = clock => {
  const [min, sec] = clock.split(':').map(Number)
  return min * 60 + sec
}
const twoDigits = value => String(value).padStart(2, '0')
const start = toSeconds(live.time)
const clockAt = elapsed => twoDigits(Math.floor((start + elapsed) / 60)) + ':' + twoDigits((start + elapsed) % 60)
export const duration = toSeconds(history[0].duration) - start

// 一段可重复的样例对局，分别记录时间偏移、击杀者、阵亡者和助攻英雄。
// 由同一份事件生成比分、个人 KDA 和事件列表，刷新或恢复时不会重复计数。
const kills = [
  [6, 'Ahri', 'Yasuo', ['LeeSin', 'Thresh']],
  [22, 'Kaisa', 'Jinx', ['Lux']],
  [42, 'Gwen', 'Aatrox', ['Ahri']],
  [68, 'Viego', 'LeeSin', ['Aatrox']],
  [94, 'Jinx', 'Lux', ['Thresh']],
  [141, 'LeeSin', 'Viego', ['Gwen', 'Jinx']],
  [186, 'Yasuo', 'Ahri', ['Viego']],
  [245, 'Jinx', 'Kaisa', ['Thresh', 'Ahri']],
  [316, 'Ahri', 'Viego', ['LeeSin']],
  [397, 'Aatrox', 'Gwen', ['Viego']],
  [464, 'Gwen', 'Aatrox', ['LeeSin']],
  [530, 'Viego', 'Thresh', ['Yasuo', 'Lux']],
  [609, 'Jinx', 'Kaisa', ['LeeSin', 'Ahri']],
  [712, 'LeeSin', 'Lux', ['Thresh']],
  [778, 'Jinx', 'Yasuo', ['Gwen', 'LeeSin']]
]

export function frameAt(seconds) {
  const elapsed = Math.min(duration, Math.max(0, Math.floor(seconds)))
  const teamAt = team => team.map((p, i) => {
    const extra = p.hero === live.me.hero ? history[0].cs - p.cs : [81, 60, 68, 90, 12][i]
    return {
      ...p,
      cs: p.cs + Math.floor(extra * elapsed / duration),
      level: Math.min(18, p.level + Math.floor(elapsed / (150 + 12 * i)))
    }
  })
  const allies = teamAt(live.allies)
  const rivals = teamAt(live.rivals)
  const players = new Map([...allies, ...rivals].map(p => [p.hero, p]))
  const events = [{ id: 0, at: live.time, text: '开始回放演示对局' }]
  for (const [at, killer, victim, assists] of kills) {
    if (at > elapsed) break
    players.get(killer).kills++
    players.get(victim).deaths++
    assists.forEach(hero => players.get(hero).assists++)
    events.unshift({ id: at, at: clockAt(at), text: champion(killer) + ' 击杀了 ' + champion(victim) })
  }
  const me = { ...live.me, ...players.get(live.me.hero) }
  const gold = live.gold + 2 * elapsed + 18 * (me.cs - live.me.cs) +
    300 * (me.kills - live.me.kills) + 75 * (me.assists - live.me.assists)
  return {
    game: { ...live, time: clockAt(elapsed), allies, rivals, me, gold },
    events: events.slice(0, 5)
  }
}
