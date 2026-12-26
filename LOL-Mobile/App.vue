<script>
import { watch } from 'vue'
import { queueForeground } from '@/stores/queue.js'
import { liveForeground } from '@/stores/companion.js'
import { demoMode, relayForeground } from '@/stores/relay.js'

let visible = false
function syncMode() {
  queueForeground(visible && demoMode.value)
  liveForeground(visible && demoMode.value)
  relayForeground(visible && !demoMode.value)
}
watch(demoMode, syncMode, { flush: 'sync' })

export default {
  onShow() {
    visible = true
    syncMode()
  },
  onHide() {
    visible = false
    syncMode()
  }
}
</script>

<style>
@import './styles/base.css';
</style>
