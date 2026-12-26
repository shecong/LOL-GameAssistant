<template>
  <view class="sc-icon" aria-hidden="true" :style="{ width: size + 'px', height: size + 'px', backgroundImage: icon }" />
</template>

<script setup>
import { computed } from 'vue'
import { paths } from '@/components/icons.js'

const props = defineProps({
  name: { type: String, required: true },
  size: { type: Number, default: 20 },
  color: { type: String, default: '#9ba9be' },
  filled: Boolean
})

// App-vue 与 H5 都通过 WebView 绘制，不依赖外部字体或原生图标包。
const icon = computed(() => {
  const svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="' +
    (props.filled ? props.color : 'none') + '" stroke="' + props.color +
    '" stroke-linecap="round" stroke-linejoin="round" stroke-width="1.85"><path d="' +
    (paths[props.name] || '') + '"/></svg>'
  return 'url("data:image/svg+xml,' + encodeURIComponent(svg) + '")'
})
</script>

<style scoped>
.sc-icon { display:inline-block; flex:none; background-repeat:no-repeat; background-size:contain; vertical-align:middle; }
</style>
