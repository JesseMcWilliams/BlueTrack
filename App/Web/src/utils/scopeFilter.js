// D-438: the dashboard's filters (Application, business unit, Safe, owner; several values each, combined with AND), as
// the page address carries them: application=1&application=2&businessUnit=Sales&safe=7&owner=smith. The Dashboard,
// KPI Summary, Stage/Status Summary, Overdue / At-Risk and the exception worklists read them from the address, send
// them to the API and pass them on in their links, so a figure opens the list behind it with the same filters.

export const SCOPE_KEYS = ['application', 'businessUnit', 'safe', 'owner']
const MAX_VALUES = 200

function list(query, key) {
  const value = query?.[key]
  if (value === undefined || value === null) return []
  return (Array.isArray(value) ? value : [value]).filter(v => typeof v === 'string')
}

function keys(query, key) {
  return [...new Set(list(query, key).filter(v => /^\d{1,9}$/.test(v)).map(Number).filter(n => n > 0))].slice(0, MAX_VALUES)
}

/** The filters in a route's query; anything malformed is dropped. */
export function readScope(query) {
  const units = []
  for (const unit of list(query, 'businessUnit').map(v => v.trim()).filter(Boolean)) {
    if (!units.some(u => u.toLowerCase() === unit.toLowerCase())) units.push(unit)
  }
  const owner = list(query, 'owner')[0]?.trim() ?? ''
  return { application: keys(query, 'application'), businessUnit: units.slice(0, MAX_VALUES), safe: keys(query, 'safe'), owner }
}

export function emptyScope() {
  return { application: [], businessUnit: [], safe: [], owner: '' }
}

export function isScopeEmpty(scope) {
  return !scope || (scope.application.length === 0 && scope.businessUnit.length === 0 && scope.safe.length === 0 && !scope.owner)
}

/** The filters as a router query (empty ones left out), to merge into a link's query. */
export function scopeQuery(scope) {
  const query = {}
  if (!scope) return query
  if (scope.application.length) query.application = scope.application.map(String)
  if (scope.businessUnit.length) query.businessUnit = [...scope.businessUnit]
  if (scope.safe.length) query.safe = scope.safe.map(String)
  if (scope.owner) query.owner = scope.owner
  return query
}

/** Appends the filters to URLSearchParams (for an API call) and returns them. */
export function appendScope(params, scope) {
  for (const [key, value] of Object.entries(scopeQuery(scope))) {
    if (Array.isArray(value)) value.forEach(v => params.append(key, v))
    else params.append(key, value)
  }
  return params
}

/** `path` with the filters added: '/api/reports/kpi-summary?application=1'. */
export function withScope(path, scope) {
  const query = appendScope(new URLSearchParams(), scope).toString()
  if (!query) return path
  return path + (path.includes('?') ? '&' : '?') + query
}

/** The route query with the filters replaced by `scope`, keeping the page's other keys. */
export function replaceScope(query, scope) {
  const rest = Object.fromEntries(Object.entries(query ?? {}).filter(([key]) => !SCOPE_KEYS.includes(key)))
  return { ...rest, ...scopeQuery(scope) }
}
