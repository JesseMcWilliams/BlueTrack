import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import KpiSummary from './KpiSummary.vue'
import ReportExportButtons from '../../components/ReportExportButtons.vue'

// D-438: a page with the dashboard's filters in its address sends them to the API, its export and its links, and
// leaves out what filters can't apply to (untracked accounts).
const stub = { template: '<div />' }
function makeRouter() {
  return createRouter({ history: createMemoryHistory(), routes: [
    { path: '/kpi', name: 'reports-kpi-summary', component: stub },
    { path: '/accounts', name: 'account-progress-list', component: stub }] })
}
const summary = { totalAccounts: 4, inScopeAccounts: 3, onboardedAccounts: 2, managedAccounts: 1, compliantAccounts: 1, archivedAccounts: 0, discoveredAccounts: 4, untrackedAdCandidates: 0, untrackedDnaAccounts: 0 }

describe('pages with the dashboard filters', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('KPI Summary sends the address\'s filters, exports and links with them, and drops the Discovered row', async () => {
    globalThis.fetch = vi.fn(url => Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(url.startsWith('/api/reports/kpi-summary') ? summary : url.startsWith('/api/reports/kpi-breakdown') ? [] : { applications: [], businessUnits: [], safes: [] }) }))
    const router = makeRouter()
    await router.push('/kpi?application=5&businessUnit=Ops')
    const wrapper = mount(KpiSummary, { global: { plugins: [router] } })
    await flushPromises()

    expect(globalThis.fetch.mock.calls.map(c => c[0])).toContain('/api/reports/kpi-summary?compare=7&application=5&businessUnit=Ops')
    expect(wrapper.findComponent(ReportExportButtons).props('params')).toEqual({ application: ['5'], businessUnit: ['Ops'], compare: 7 })
    expect(wrapper.find('a[href^="/accounts?kpi=total"]').attributes('href')).toBe('/accounts?kpi=total&application=5&businessUnit=Ops')
    expect(wrapper.text()).not.toContain('All accounts / Discovered')
  })
})
