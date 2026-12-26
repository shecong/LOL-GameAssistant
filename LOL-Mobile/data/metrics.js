export const teamKills = team => team.reduce((sum, p) => sum + p.kills, 0)
export const participation = (player, total) =>
  total ? Math.round((player.kills + player.assists) * 100 / total) + '%' : '—'
