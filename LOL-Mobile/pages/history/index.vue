<template>
  <view class="screen detail">
    <PageHeader title="近期战绩" back />
    <HistoryView v-if="current" />
    <NoConnection v-else />
  </view>
</template>
<script setup>
import PageHeader from '@/components/PageHeader.vue'
import HistoryView from '@/features/history/HistoryView.vue'
import NoConnection from '@/components/NoConnection.vue'
import { current } from '@/stores/companion.js'
</script>
