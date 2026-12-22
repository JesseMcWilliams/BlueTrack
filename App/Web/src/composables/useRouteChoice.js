// D-438 (step 14b): one choice kept in the page address (e.g. KPI Summary's `compare` and `by`), beside the
// dashboard's filters (useRouteScope). The default is left out of the address; a value not in `choices` reads as the
// default. Changing it replaces the address (the other query keys stay) and calls onChange; Back, Forward or a new
// link sets it from the address again. Outside a router (a test mounting the page alone) the address is left alone.
import { ref, watch, inject } from 'vue'
import { routeLocationKey, routerKey } from 'vue-router'

export function useRouteChoice(key, choices, fallback, onChange) {
  const route = inject(routeLocationKey, null)
  const router = inject(routerKey, null)
  const read = query => {
    const raw = query?.[key]
    const value = Array.isArray(raw) ? raw[0] : raw
    return choices.includes(value) ? value : fallback
  }
  const choice = ref(read(route?.query))

  watch(choice, value => {
    if (route && router && read(route.query) !== value) {
      const query = { ...route.query }
      if (value === fallback) delete query[key]
      else query[key] = value
      router.replace({ query })
    }
    onChange?.()
  })

  if (route) {
    watch(() => route.query, query => {
      const next = read(query)
      if (next !== choice.value) choice.value = next
    })
  }

  return choice
}
