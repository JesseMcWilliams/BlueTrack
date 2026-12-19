<script setup>
// D-424: a record's name, linked to its page when the user may open that page (the router's own canOpen, so the
// link and the route agree), plain text otherwise or when the record has no key.
import { computed, inject } from 'vue'
import { routerKey } from 'vue-router'
import { getActivePinia } from 'pinia'
import { useRightsStore } from '../stores/rights'
import { canOpen } from '../router/routePermissions'

const ROUTES = {
  account: ['account-progress-detail', 'accountKey'],
  safe: ['safe-detail', 'safeKey'],
  exception: ['risk-exception-edit', 'exceptionKey'],
  target: ['target-edit', 'targetKey'],
  accessGroup: ['access-group-edit', 'accessGroupKey'],
  application: ['admin-application-edit', 'applicationKey'],
  cyberArkApplication: ['cyberark-application-detail', 'appKey']
}

const props = defineProps({
  kind: { type: String, required: true },   // a key of ROUTES
  recordKey: { type: [Number, String], default: null },
  label: { type: [String, Number], default: '' }
})
// Plain text, not an error, outside an app with a router and a store (a page mounted alone in a test).
const router = inject(routerKey, null)
const rights = getActivePinia() ? useRightsStore() : null
const target = computed(() => {
  const [name, param] = ROUTES[props.kind] ?? []
  if (!name || !router?.hasRoute(name) || !rights || !canOpen(rights, name)) return null
  if (props.recordKey === null || props.recordKey === undefined || props.recordKey === '') return null
  return { name, params: { [param]: props.recordKey } }
})
</script>

<template>
  <router-link v-if="target" :to="target">{{ label }}</router-link>
  <span v-else>{{ label }}</span>
</template>
