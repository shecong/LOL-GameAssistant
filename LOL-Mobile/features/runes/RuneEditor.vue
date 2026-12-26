<template>
  <view class="panel editor">
    <view v-for="(key, index) in ['primary', 'secondary']" :key="key" class="group">
      <view class="between">
        <button class="row tree" :style="{ color: runeStyle(model[key]).color }" @tap="chooseStyle(key)">
          <text>{{ index ? '副系' : '主系' }} · {{ runeStyle(model[key]).name }}</text>
          <view class="row down"><ScIcon name="chevron-right" :size="15" :color="runeStyle(model[key]).color" /></view>
        </button>
        <view class="hint muted">{{ index ? '不同排各选 1 枚' : '基石 + 3 枚符文' }}</view>
      </view>
      <view class="row perks">
        <button v-for="i in index ? [4, 5] : [0, 1, 2, 3]" :key="i" class="grow perk" @tap="pickRune(i)">
          <image class="rune" :src="runeIcon(model.runes[i])" mode="aspectFit" />
          <view class="small truncate">{{ runeNames[model.runes[i]] }}</view>
        </button>
      </view>
    </view>
    <view class="group">
      <view class="label">属性碎片</view>
      <view class="row segments">
        <button v-for="(id, i) in model.shards" :key="i" class="grow shard truncate"
          @tap="pickShard(i)">{{ shardNames[id] }}</button>
      </view>
    </view>
    <view class="group">
      <view class="between">
        <text class="label">召唤师技能</text>
        <button class="link" @tap="model.spells.reverse()">交换 D / F</button>
      </view>
      <view class="row segments">
        <button v-for="(id, i) in model.spells" :key="i" class="row spell grow" @tap="pickSpell(i)">
          <image class="icon" :src="spellIcon(id)" />
          <text>{{ spellNames[id] }}</text>
          <text class="muted hotkey">{{ i === 0 ? 'D' : 'F' }}</text>
        </button>
      </view>
    </view>
    <view class="group">
      <view class="between">
        <text class="label">装备路线</text>
        <text class="hint muted">按购买顺序排列</text>
      </view>
      <view class="row path">
        <button v-for="(id, i) in model.items" :key="i" class="grow gear" :aria-label="itemNames[id]" @tap="pickItem(i)">
          <image class="item" :src="itemIcon(id)" />
          <text class="slot">{{ i+1 }}</text>
        </button>
      </view>
    </view>
  </view>
</template>

<script setup>
import { computed } from 'vue'
import ScIcon from '@/components/ScIcon.vue'
import { runeIcon, spellIcon, itemIcon } from '@/data/catalog.js'
import {
  styles, runeStyle, examplesFor, perkOptions, runeNames, shardRows, shardNames,
  spellOptions, spellNames, itemOptions, itemNames
} from '@/data/runes.js'

const props = defineProps({ plan: { type: Object, required: true } })
const emit = defineEmits(['choose'])
// 父页传入编辑副本，应用与持久化均须单独确认。
const model = computed(() => props.plan)
function chooseStyle(key) {
  const primary = key === 'primary'
  const other = primary ? 'secondary' : 'primary'
  const plan = model.value
  const choices = styles.filter(s => s.id !== plan[other]).map(s => ({
    id: s.id, name: s.name, icon: runeIcon(s.rows[0][0])
  }))
  emit('choose', {
    title: primary ? '更换主系' : '更换副系',
    note: '主副系不能相同。更换时会载入对应示例符文。',
    choices, selected: plan[key], pick(id) {
      const template = examplesFor(plan.position).find(example => example[key] === id)
      plan[key] = id
      if (primary) plan.runes.splice(0, 4, ...template.runes.slice(0, 4))
      else plan.runes.splice(4, 2, ...template.runes.slice(4))
    }
  })
}

function select(title, note, list, index, ids, labels, icon, swap = false) {
  const choices = ids.map(id => ({ id, name: labels[id], icon: icon?.(id) }))
  emit('choose', {
    title, note, choices, selected: list[index], pick(id) {
      const old = list.indexOf(id)
      if (swap && old !== -1) list[old] = list[index]
      list[index] = id
    }
  })
}
function pickRune(i) {
  const plan = model.value
  const title = ['选择基石', '主系第一排', '主系第二排', '主系第三排', '副系符文一', '副系符文二'][i]
  select(title, i < 4 ? '' : '已排除另一枚副系符文所在的整排。', plan.runes, i,
    perkOptions(plan, i), runeNames, runeIcon)
}
function pickShard(i) {
  select(['进攻碎片', '灵活碎片', '防御碎片'][i], '', model.value.shards, i, shardRows[i], shardNames)
}
function pickSpell(i) {
  const plan = model.value
  const hint = plan.position === '打野' ? '打野演示固定携带闪现与惩戒。' : '选择另一栏的技能可交换快捷键。'
  select('召唤师技能 ' + (i ? 'F' : 'D'), hint, plan.spells, i, spellOptions(plan.position), spellNames, spellIcon, true)
}
function pickItem(i) {
  select('第 ' + (i + 1) + ' 件装备', i < 2 ? '选择该栏的装备。' : '选择路线中的其他装备可交换购买顺序。',
    model.value.items, i, itemOptions(i), itemNames, itemIcon, true)
}
</script>

<style scoped>
.editor { padding: 0 15px; }
.group { padding: 13px 0; }
.group + .group { border-top: 1px solid var(--line); }
.label, .tree { font-weight: 600; }
.tree { gap: 6px; min-height: 40px; margin: -7px 0; }
.down { transform: rotate(90deg); }
.hint { font-size: 11px; }
.perks { margin: 8px -6px 0; }
.perk { padding: 2px 2px 3px; text-align: center; }
.rune { width: 42px; height: 42px; margin: 0 auto 6px; }
.segments { gap: 7px; margin-top: 10px; }
.shard, .spell { border-radius: 10px; background: var(--surface); font-size: 13px; }
.shard { padding: 0 3px; min-height: 40px; text-align: center; font-size: 12px; }
.spell { gap: 8px; padding: 6px 10px 6px 6px; }
.icon { width: 33px; height: 33px; border-radius: 7px; }
.hotkey { margin-left: auto; font-size: 12px; }
.path { margin: 12px -4px 2px; }
.gear { position: relative; display: flex; justify-content: center; }
.item { width: clamp(35px, 10vw, 45px); height: clamp(35px, 10vw, 45px); border: 1px solid #425068; border-radius: 9px; }
.slot { position: absolute; bottom: -4px; left: 50%; margin-left: -7px; width: 14px; line-height: 14px; border-radius: 6px; font-size: 10px; background: #0b1019; text-align: center; }
@media(max-width: 359px) {
  .editor { padding: 0 12px; }
  .rune { width: 38px; height: 38px; }
  .perk .small { font-size: 11px; }
  .shard { font-size: 11px; }
}
</style>
