import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import { createPinia } from 'pinia'
import Dashboard from './Dashboard.vue'
import { useRightsStore } from '../stores/rights'

// UI review W2-1: the stage counts open the accounts behind them.
function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

const summary = [
  { stageOrder: 1, stageName: 'Discovery', statusName: 'Not Started', accountCount: 30 },
  { stageOrder: 1, stageName: 'Discovery', statusName: 'Complete', accountCount: 12 },
  { stageOrder: 2, stageName: 'Planning', statusName: 'Not Started', accountCount: 0 },
  { stageOrder: 2, stageName: 'Planning', statusName: 'Complete', accountCount: 0 },
  { stageOrder: 3, stageName: 'Onboarded to Vault', statusName: 'Complete', accountCount: 1234 }
]

function makeRouter() {
  const page = { template: '<div />' }
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'dashboard', component: page },
      { path: '/accounts', name: 'account-progress-list', component: page },
      { path: '/reports/stage-status-summary', name: 'reports-stage-status-summary', component: page },
      { path: '/reports/kpi-summary', name: 'reports-kpi-summary', component: page },
      { path: '/reports/overdue', name: 'reports-overdue-worklist', component: page },
      { path: '/exceptions/overdue', name: 'risk-exceptions-overdue-worklist', component: page },
      { path: '/exceptions/approvals', name: 'risk-exceptions-approval-worklist', component: page },
      { path: '/reports/trends', name: 'reports-trends', component: page },
      { path: '/reports/goals', name: 'reports-goals', component: page }
    ]
  })
}

async function mountDashboard() {
  const router = makeRouter()
  await router.push('/')
  const pinia = createPinia()
  const rights = useRightsStore(pinia)
  rights.loaded = true
  rights.permissionNames = []
  const wrapper = mount(Dashboard, { global: { plugins: [router, pinia] } })
  await flushPromises()
  return { wrapper, router }
}

describe('Dashboard.vue', () => {
  beforeEach(() => {
    globalThis.fetch = vi.fn((url) => {
      if (url === '/api/reports/stage-status-summary') return Promise.resolve(jsonResponse(summary))
      if (url.startsWith('/api/reports/kpi-summary')) return Promise.resolve(jsonResponse(null, false, 500))
      return Promise.resolve(jsonResponse([]))
    })
  })
  afterEach(() => {
    vi.restoreAllMocks()
  })

  // D-443: the Goals card, only when there are goals.
  it('shows each goal with where it stands, linking to Trends', async () => {
    const goals = [
      { goalKey: 3, goalName: 'Payroll compliant', targetPercent: 90, targetDate: '2027-03-01', progress: { currentPercent: 50, projectedDate: '2027-04-01', status: 'AtRisk' } },
      { goalKey: 4, goalName: 'Finance managed', targetPercent: 75, targetDate: '2027-06-30', progress: { currentPercent: 80, projectedDate: null, status: 'Met' } }
    ]
    const fallback = globalThis.fetch
    globalThis.fetch = vi.fn(url => (url === '/api/goals' ? Promise.resolve(jsonResponse(goals)) : fallback(url)))
    const { wrapper } = await mountDashboard()

    const card = wrapper.get('.dash-goals')
    const items = card.findAll('li')
    expect(items).toHaveLength(2)
    expect(items[0].text()).toContain('Payroll compliant')
    expect(items[0].text()).toContain('50% of 90% by')
    expect(items[0].text()).toContain('At risk')
    expect(items[0].text()).toContain('(projected')
    expect(items[0].get('a').attributes('href')).toBe('/reports/trends?goal=3')
    expect(items[1].text()).toContain('Met')
    expect(items[1].text()).not.toContain('projected')
    expect(card.findAll('a').at(-1).attributes('href')).toBe('/reports/goals')
  })

  it('has no Goals card when there are no goals', async () => {
    const { wrapper } = await mountDashboard()
    expect(wrapper.find('.dash-goals').exists()).toBe(false)
  })

  it('links each stage count to the Accounts list filtered to that stage', async () => {
    const { wrapper } = await mountDashboard()

    const link = wrapper.findAll('a').find(a => a.attributes('aria-label') === 'Show the 42 accounts in Discovery')
    expect(link.text()).toBe('42')
    expect(link.attributes('href')).toBe('/accounts?stage=Discovery')
    const big = wrapper.findAll('a').find(a => a.attributes('aria-label')?.includes('Onboarded to Vault'))
    expect(big.attributes('href')).toBe('/accounts?stage=Onboarded+to+Vault')
  })

  it('keys the pie colours with a legend that names each slice (D-330)', async () => {
    const { wrapper } = await mountDashboard()

    const legend = wrapper.get('.pie-legend')
    expect(legend.attributes('aria-hidden')).toBe('true')
    const items = legend.findAll('li')
    expect(items.map(li => li.text())).toEqual(wrapper.findAll('.stage-funnel-pie title').map(t => t.text()))
    const slices = wrapper.findAll('.stage-funnel-pie path')
    expect(items.map(li => li.get('.pie-swatch').attributes('style'))).toEqual(slices.map(p => `background: ${p.attributes('fill')};`))
  })

  it('shows what needs attention before the charts (D-330)', async () => {
    const { wrapper } = await mountDashboard()

    const headings = wrapper.findAll('h2').map(h => h.text())
    expect(headings.indexOf('Overdue / At-Risk Accounts')).toBeLessThan(headings.indexOf('Accounts by Stage'))
  })

  it('shows a stage with no accounts as plain 0, with nothing to open', async () => {
    const { wrapper } = await mountDashboard()

    const planning = wrapper.findAll('tbody tr').find(r => r.text().startsWith('Planning'))
    expect(planning.text()).toContain('0')
    expect(planning.find('a').exists()).toBe(false)
  })

  // D-438 (step 14b)
  it('compares the KPI percentages with 7 days earlier, and carries another choice to KPI Summary', async () => {
    const counts = { totalAccounts: 100, inScopeAccounts: 80, onboardedAccounts: 40, managedAccounts: 20, compliantAccounts: 10, archivedAccounts: 0, discoveredAccounts: 100 }
    globalThis.fetch = vi.fn(url => {
      if (url === '/api/reports/stage-status-summary') return Promise.resolve(jsonResponse(summary))
      if (url.startsWith('/api/reports/kpi-summary')) {
        return Promise.resolve(jsonResponse({ ...counts, comparison: { days: 7, snapshotDate: '2026-12-15', ...counts, onboardedAccounts: 20 } }))
      }
      return Promise.resolve(jsonResponse([]))
    })
    const { wrapper, router } = await mountDashboard()

    expect(globalThis.fetch.mock.calls.map(c => c[0])).toContain('/api/reports/kpi-summary?compare=7')
    const onboarded = wrapper.findAll('tbody tr').find(r => r.text().startsWith('Onboarded vs.'))
    expect(onboarded.text()).toContain('+25 pts')

    await wrapper.find('select').setValue('30')
    await flushPromises()
    expect(router.currentRoute.value.query.compare).toBe('30')
    expect(globalThis.fetch.mock.calls.at(-1)[0]).toBe('/api/reports/kpi-summary?compare=30')
    expect(wrapper.find('a[href^="/reports/kpi-summary"]').attributes('href')).toBe('/reports/kpi-summary?compare=30')
  })

  it('following the link lands on the list with the stage in the address', async () => {
    const { wrapper, router } = await mountDashboard()

    await wrapper.findAll('a').find(a => a.attributes('aria-label') === 'Show the 42 accounts in Discovery').trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.name).toBe('account-progress-list')
    expect(router.currentRoute.value.query).toEqual({ stage: 'Discovery' })
  })
})
