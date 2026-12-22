import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import KpiSummary from './KpiSummary.vue'

// D-143: covers the four ratio computations and the zero-denominator guard
// (a brand new environment with no accounts onboarded yet shouldn't divide
// by zero and show NaN%/Infinity%).
function jsonResponse(body) {
  return { ok: true, json: () => Promise.resolve(body) }
}

// D-438: the page asks for the comparison (7 days by default) and the breakdown as well.
function mockSummary(summary, breakdown = null) {
  globalThis.fetch = vi.fn((url) => {
    if (url.startsWith('/api/reports/kpi-summary')) return Promise.resolve(jsonResponse(summary))
    if (breakdown && url.startsWith('/api/reports/kpi-breakdown')) return Promise.resolve(jsonResponse(breakdown))
    return Promise.resolve({ ok: false, status: 404 })
  })
}

function makeRouter() {
  return createRouter({ history: createMemoryHistory(), routes: [
    { path: '/kpi', name: 'reports-kpi-summary', component: { template: '<div />' } },
    { path: '/accounts', name: 'account-progress-list', component: { template: '<div />' } }] })
}

describe('KpiSummary.vue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('renders each ratio as a percentage of the correct denominator', async () => {
    mockSummary({
      totalAccounts: 100,
      inScopeAccounts: 80,
      onboardedAccounts: 40,
      managedAccounts: 20,
      compliantAccounts: 10
    })
    const wrapper = mount(KpiSummary, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const text = wrapper.text()
    expect(text).toContain('80%') // In Scope / Total = 80/100
    expect(text).toContain('50%') // Onboarded / In Scope = 40/80
    expect(text).toContain('20 / 40')
    expect(text).toContain('10 / 20')
    expect(text).toContain('100 account(s) total.')
  })

  // UI review W7-1
  it('links each count to the accounts behind it, and leaves a zero as plain text', async () => {
    mockSummary({ totalAccounts: 100, inScopeAccounts: 80, onboardedAccounts: 40, managedAccounts: 20, compliantAccounts: 0, discoveredAccounts: 150 })
    const wrapper = mount(KpiSummary, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    // D-326: everything discovered (150) has no list on Accounts, so it isn't a link.
    const links = wrapper.findAll('tbody a').map(a => `${a.text()}=${a.attributes('href')}`)
    expect(links).toEqual([
      '100=/accounts?kpi=total',
      '80=/accounts?kpi=inScope', '100=/accounts?kpi=total',
      '40=/accounts?kpi=onboarded', '80=/accounts?kpi=inScope',
      '20=/accounts?kpi=managed', '40=/accounts?kpi=onboarded',
      '20=/accounts?kpi=managed'
    ])
  })

  it('shows N/A instead of dividing by zero when a denominator is empty', async () => {
    mockSummary({
      totalAccounts: 0,
      inScopeAccounts: 0,
      onboardedAccounts: 0,
      managedAccounts: 0,
      compliantAccounts: 0
    })
    const wrapper = mount(KpiSummary)
    await flushPromises()

    expect(wrapper.text()).toContain('N/A')
    expect(wrapper.text()).not.toContain('NaN')
    expect(wrapper.text()).not.toContain('Infinity')
  })

  // D-438 (step 14b)
  it('compares with the snapshot 7 days earlier by default, and the address can choose 30 or none', async () => {
    const counts = { totalAccounts: 100, inScopeAccounts: 80, onboardedAccounts: 40, managedAccounts: 20, compliantAccounts: 10 }
    mockSummary({ ...counts, comparison: { days: 7, snapshotDate: '2026-12-15', totalAccounts: 100, inScopeAccounts: 80, onboardedAccounts: 20, managedAccounts: 20, compliantAccounts: 10 } })
    const router = makeRouter()
    await router.push('/kpi')
    const wrapper = mount(KpiSummary, { global: { plugins: [router] } })
    await flushPromises()

    expect(globalThis.fetch.mock.calls.map(c => c[0])).toContain('/api/reports/kpi-summary?compare=7')
    expect(wrapper.find('thead').text()).toContain('Change since')
    const onboarded = wrapper.findAll('tbody tr').find(r => r.text().startsWith('Accounts Onboarded'))
    expect(onboarded.text()).toContain('+20 (+25 pts)')   // 20/80 -> 40/80
    expect(wrapper.find('select').element.value).toBe('7')

    await wrapper.find('select').setValue('off')
    await flushPromises()
    expect(router.currentRoute.value.query.compare).toBe('off')
    expect(globalThis.fetch.mock.calls.at(-2)[0]).toBe('/api/reports/kpi-summary')
  })

  it('says so when no snapshot is old enough to compare with', async () => {
    mockSummary({ totalAccounts: 1, inScopeAccounts: 1, onboardedAccounts: 0, managedAccounts: 0, compliantAccounts: 0, comparison: null })
    const router = makeRouter()
    await router.push('/kpi?compare=30')
    const wrapper = mount(KpiSummary, { global: { plugins: [router] } })
    await flushPromises()
    expect(globalThis.fetch.mock.calls.map(c => c[0])).toContain('/api/reports/kpi-summary?compare=30')
    expect(wrapper.text()).toContain('No nightly snapshot from 30 days ago or earlier yet')
    expect(wrapper.find('thead').text()).not.toContain('Change since')
  })

  it('breaks the counts down by Application or business unit, each name opening its accounts', async () => {
    mockSummary({ totalAccounts: 3, inScopeAccounts: 3, onboardedAccounts: 0, managedAccounts: 0, compliantAccounts: 1 }, [
      { key: '5', name: 'Payroll', totalAccounts: 2, inScopeAccounts: 2, onboardedAccounts: 0, managedAccounts: 0, compliantAccounts: 1, archivedAccounts: 0 },
      { key: null, name: null, totalAccounts: 1, inScopeAccounts: 1, onboardedAccounts: 0, managedAccounts: 0, compliantAccounts: 0, archivedAccounts: 0 }
    ])
    const router = makeRouter()
    await router.push('/kpi?safe=7')
    const wrapper = mount(KpiSummary, { global: { plugins: [router] } })
    await flushPromises()

    expect(globalThis.fetch.mock.calls.map(c => c[0])).toContain('/api/reports/kpi-breakdown?by=application&safe=7')
    const rows = wrapper.findAll('table.kpi-breakdown tbody tr')
    expect(rows[0].find('a').attributes('href')).toBe('/accounts?kpi=total&application=5&safe=7')
    expect(rows[0].text()).toContain('50%')
    expect(rows[1].text()).toContain('(No Application)')
    expect(rows[1].find('a').exists()).toBe(false)

    await wrapper.findAll('select').at(1).setValue('businessUnit')
    await flushPromises()
    expect(router.currentRoute.value.query.by).toBe('businessUnit')
    expect(globalThis.fetch.mock.calls.at(-1)[0]).toBe('/api/reports/kpi-breakdown?by=businessUnit&safe=7')
  })

  it('shows an error message when the request fails', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve({ ok: false, status: 500 }))
    const wrapper = mount(KpiSummary)
    await flushPromises()

    expect(wrapper.find('[role="alert"]').exists()).toBe(true)
  })
})
