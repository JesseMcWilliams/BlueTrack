import { describe, it, expect } from 'vitest'
import { readScope, scopeQuery, withScope, replaceScope, isScopeEmpty, emptyScope } from './scopeFilter'

// D-438: the dashboard's filters in the page address.
describe('scopeFilter', () => {
  it('reads several values of each, dropping malformed and repeated ones', () => {
    const scope = readScope({ application: ['5', 'x', '5', '0', '6'], businessUnit: [' Sales ', 'sales', ''], safe: '7', owner: ['  smith ', 'other'] })
    expect(scope).toEqual({ application: [5, 6], businessUnit: ['Sales'], safe: [7], owner: 'smith' })
    expect(isScopeEmpty(readScope({}))).toBe(true)
    expect(isScopeEmpty(emptyScope())).toBe(true)
    expect(isScopeEmpty(scope)).toBe(false)
  })

  it('writes a query, an API path and a page address that keeps its other keys', () => {
    const scope = { application: [5, 6], businessUnit: ['Sales, East'], safe: [], owner: 'smith' }
    expect(scopeQuery(scope)).toEqual({ application: ['5', '6'], businessUnit: ['Sales, East'], owner: 'smith' })
    expect(withScope('/api/reports/kpi-summary', scope)).toBe('/api/reports/kpi-summary?application=5&application=6&businessUnit=Sales%2C+East&owner=smith')
    expect(withScope('/api/risk-exceptions?status=Overdue', { ...emptyScope(), safe: [7] })).toBe('/api/risk-exceptions?status=Overdue&safe=7')
    expect(withScope('/api/x', emptyScope())).toBe('/api/x')
    expect(replaceScope({ page: '2', application: '9', safe: ['1'] }, { ...emptyScope(), safe: [3] })).toEqual({ page: '2', safe: ['3'] })
  })
})
