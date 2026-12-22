import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import SafesList from './SafesList.vue'
import ReportExportButtons from '../components/ReportExportButtons.vue'
import { useListColumnsStore } from '../stores/listColumns'

// D-423: the Safes list.
const stub = { template: '<div />' }
function makeRouter() {
  return createRouter({ history: createMemoryHistory(), routes: [
    { path: '/safes', name: 'safes', component: SafesList },
    { path: '/safes/:safeKey', name: 'safe-detail', component: stub },
    { path: '/:p(.*)*', component: stub }
  ] })
}

const rows = [
  { safeKey: 7, safeName: 'APP-Payroll', source: 'SELFHOSTED', applicationKey: 3, applicationCode: 'PAY', applicationName: 'Payroll', accountCount: 12, highestRiskScore: 85, highestRiskBandName: 'High', managingCPM: 'PasswordManager', memberCount: 4, policyName: 'Standard', policyResult: 'Failing' },
  { safeKey: 8, safeName: 'Unowned', source: 'PRIVCLOUD', applicationKey: null, applicationCode: null, applicationName: null, accountCount: 0, highestRiskScore: null, highestRiskBandName: null, managingCPM: null, memberCount: 0, policyName: null, policyResult: 'NotChecked' }
]

function mockFetch() {
  globalThis.fetch = vi.fn((url) => Promise.resolve(url === '/api/safe-list/sources'
    ? { ok: true, status: 200, json: () => Promise.resolve(['PRIVCLOUD', 'SELFHOSTED']) }
    : { ok: true, status: 200, headers: { get: () => '2' }, json: () => Promise.resolve(rows) }))
}
const listUrls = () => globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/safe-list?'))

async function mountAt(path) {
  const router = makeRouter()
  await router.push(path)
  const wrapper = mount({ template: '<router-view />' }, { global: { plugins: [router] } })
  await flushPromises()
  return { wrapper, router }
}

describe('SafesList.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('shows each Safe with its Application, counts, risk and policy result, and links the Safe to its page', async () => {
    mockFetch()
    const { wrapper } = await mountAt('/safes')

    const cells = wrapper.findAll('tbody tr')[0].findAll('td').map(td => td.text())
    expect(cells).toEqual(['APP-Payroll', 'SELFHOSTED', 'Payroll (PAY)', '12', '85 (High)', 'PasswordManager', '4', 'Failing (Standard)'])
    expect(wrapper.find('tbody a').attributes('href')).toBe('/safes/7')
    expect(wrapper.findAll('tbody tr')[1].findAll('td').at(-1).text()).toBe('Not checked yet')
    expect(wrapper.findComponent(ReportExportButtons).props('path')).toBe('/api/safe-list/export')
  })

  // D-441
  it('shows the columns the user chose, in their order, and the export still has every column', async () => {
    mockFetch()
    useListColumnsStore().loadFromServer({ 'Columns.safes': JSON.stringify(['safeName', 'memberCount', 'source']) })
    const { wrapper } = await mountAt('/safes')

    expect(wrapper.findAll('thead th').map(th => th.text().replace(/[▲▼]\d?/g, '').trim())).toEqual(['Safe', 'Members', 'Source'])
    expect(wrapper.findAll('tbody tr')[0].findAll('td').map(td => td.text())).toEqual(['APP-Payroll', '4', 'SELFHOSTED'])
    expect(wrapper.findComponent(ReportExportButtons).props('params')).not.toHaveProperty('columns')
  })

  it('reads its filters and sort from the address, sends them, and exports the same set', async () => {
    mockFetch()
    const { wrapper } = await mountAt('/safes?policy=Failing&unassigned=true&sort=accountCount:desc&search=APP')

    const url = listUrls()[0]
    expect(url).toContain('search=APP')
    expect(url).toContain('policyResult=Failing')
    expect(url).toContain('unassigned=true')
    expect(url).toContain('sort=accountCount%3Adesc')
    expect(wrapper.findComponent(ReportExportButtons).props('params')).toMatchObject({ search: 'APP', policyResult: 'Failing', unassigned: 'true', sort: 'accountCount:desc' })
  })

  it('a filter change reloads from page 1 and is written to the address', async () => {
    mockFetch()
    const { wrapper, router } = await mountAt('/safes?page=2')
    expect(listUrls()[0]).toContain('page=2')

    const policy = wrapper.findAll('select').find(sel => sel.find('option[value="Compliant"]').exists())
    await policy.setValue('Compliant')
    await flushPromises()
    expect(listUrls().at(-1)).toContain('policyResult=Compliant')
    expect(listUrls().at(-1)).toContain('page=1')
    expect(router.currentRoute.value.query).toMatchObject({ policy: 'Compliant' })
    expect(router.currentRoute.value.query.page).toBeUndefined()
  })
})
