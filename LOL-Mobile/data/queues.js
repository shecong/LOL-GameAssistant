export const queues = [
  { name: '单双排位', caption: '单排 / 双排' },
  { name: '灵活排位', caption: '灵活组排' },
  { name: '匹配', caption: '非排位' }
]
export const positions = [
  { name: '上路', icon: 'top' }, { name: '打野', icon: 'jungle' },
  { name: '中路', icon: 'middle' }, { name: '下路', icon: 'bottom' },
  { name: '辅助', icon: 'support' }
]
export const defaultSelection = { queue: '单双排位', position: '中路', alternate: '上路' }
export function validSelection(selection) {
  return queues.some(q => q.name === selection?.queue)
    && positions.some(p => p.name === selection.position)
    && positions.some(p => p.name === selection.alternate)
    && selection.position !== selection.alternate
}
