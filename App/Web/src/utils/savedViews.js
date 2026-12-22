// D-440: a saved view holds a list's address query with every value as a list ({ stage: ['Discovery'] }), without the
// page number or empty values; the address has single values as strings.

export const LIST_ROUTES = {
  'account-progress-list': 'accounts',
  safes: 'safes',
  'risk-exceptions-list': 'risk-exceptions',
  targets: 'targets',
  'access-groups': 'access-groups'
}

export function viewQueryFromRoute(query) {
  const result = {}
  for (const key of Object.keys(query ?? {}).sort()) {
    if (key === 'page') continue
    const values = (Array.isArray(query[key]) ? query[key] : [query[key]]).filter(v => v !== null && v !== undefined && v !== '').map(String)
    if (values.length) result[key] = values
  }
  return result
}

export function routeQueryFromView(query) {
  const result = {}
  for (const [key, values] of Object.entries(query ?? {})) result[key] = values.length === 1 ? values[0] : [...values]
  return result
}

export const sameViewQuery = (a, b) => JSON.stringify(viewQueryFromRoute(routeQueryFromView(a))) === JSON.stringify(viewQueryFromRoute(routeQueryFromView(b)))
