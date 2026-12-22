// D-438: a page's dashboard filters, kept in its address (utils/scopeFilter), for a page that has no other address
// state (Dashboard, KPI Summary, Stage/Status Summary; a page with useAddressState adds the scope to that instead).
// Changing them replaces the address (the page's other query keys stay) and calls onChange; Back, Forward or a new
// link sets them from the address again. Outside a router (a test mounting the page alone) the address is left alone.
import { ref, watch, inject } from 'vue'
import { routeLocationKey, routerKey } from 'vue-router'
import { readScope, replaceScope, scopeQuery } from '../utils/scopeFilter'

export const sameScope = (a, b) => JSON.stringify(scopeQuery(a)) === JSON.stringify(scopeQuery(b))

export function useRouteScope(onChange) {
  const route = inject(routeLocationKey, null)
  const router = inject(routerKey, null)
  const scope = ref(readScope(route?.query))

  watch(scope, value => {
    if (route && router && !sameScope(value, readScope(route.query))) router.replace({ query: replaceScope(route.query, value) })
    onChange?.()
  })

  if (route) {
    watch(() => route.query, query => {
      const next = readScope(query)
      if (!sameScope(next, scope.value)) scope.value = next
    })
  }

  return scope
}
