<script setup>
// D-425: Previous and Next on a record's page, through the rows the list it came from last showed (its current page,
// in its filter and sort: stores/listState.js). Shown only when the record is one of them.
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { getActivePinia } from 'pinia'
import { useListStateStore } from '../stores/listState'

const props = defineProps({
  list: { type: String, required: true },        // the list's route name
  routeName: { type: String, required: true },   // this page's route name
  param: { type: String, required: true },       // its key parameter
  recordKey: { type: [Number, String], required: true }
})
const { t } = useI18n()
// Nothing, not an error, outside an app with a store (a page mounted alone in a test).
const listState = getActivePinia() ? useListStateStore() : null
const order = computed(() => listState?.orderFor(props.list) ?? [])
const index = computed(() => order.value.indexOf(String(props.recordKey)))
const to = (key) => ({ name: props.routeName, params: { [props.param]: key } })
</script>

<template>
  <nav v-if="index !== -1 && order.length > 1" class="record-pager" :aria-label="t('common.recordPager')">
    <router-link v-if="index > 0" :to="to(order[index - 1])" rel="prev">{{ t('common.previousRecord') }}</router-link>
    <span>{{ t('common.recordPosition', { position: index + 1, count: order.length }) }}</span>
    <router-link v-if="index < order.length - 1" :to="to(order[index + 1])" rel="next">{{ t('common.nextRecord') }}</router-link>
  </nav>
</template>

<style scoped>
.record-pager {
  display: flex;
  gap: 1em;
  align-items: baseline;
}
</style>
