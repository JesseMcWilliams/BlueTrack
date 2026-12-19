import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import ReportExportButtons from '../../components/ReportExportButtons.vue'
import CyberArkApplicationDetail from './CyberArkApplicationDetail.vue'

// D-412: one CyberArk Application's page: its details, its methods, and the Safes it can retrieve from.
const stub = { template: '<div />' }
function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: stub },
      { path: '/safes/:safeKey', name: 'safe-detail', component: stub },
      { path: '/accounts', name: 'account-progress-list', component: stub }
    ]
  })
}
const mountIt = (appKey = '1') => mount(CyberArkApplicationDetail, { props: { appKey }, global: { plugins: [makeRouter()] } })

function jsonResponse(body, { status = 200 } = {}) {
  return { ok: status < 400, status, headers: { get: () => null }, json: () => Promise.resolve(body) }
}

const DETAIL = {
  application: {
    cyberArkApplicationKey: 1, appId: 'APP_Pay', description: 'Payroll', location: '\\Applications', disabled: false, expirationDate: null,
    accessPermittedFrom: 8, accessPermittedTo: 18, businessOwnerName: 'Olga Ray', businessOwnerEmail: 'o@example.com', businessOwnerPhone: null,
    isDeletedInSource: false, accountCount: 5, safeCount: 2, highestRiskScore: 820, riskFactorPercent: 65, applicationRiskScore: 533,
    authentications: [{ authType: 'machineAddress', authValue: '192.0.2.10', comment: 'app server' }, { authType: 'hash', authValue: null }]
  },
  safes: [
    { safeKey: 7, safeName: 'WIN_Prod', accountCount: 3, highestRiskScore: 820, accessPaths: 'Direct' },
    { safeKey: 8, safeName: 'LIN_Test', accountCount: 2, highestRiskScore: null, accessPaths: 'Via Vault group: App Readers' }
  ]
}

describe('CyberArkApplicationDetail.vue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('shows the application, how it authenticates, and its Safes with their risk and how it reaches them', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve(jsonResponse(DETAIL)))
    const wrapper = mountIt()
    await flushPromises()

    expect(globalThis.fetch).toHaveBeenCalledWith('/api/reports/cyberark-applications/1')
    expect(wrapper.find('h2').text()).toBe('APP_Pay')
    expect(wrapper.text()).toContain('8:00 to 18:00')
    expect(wrapper.text()).toContain('Olga Ray, o@example.com')
    expect(wrapper.findAll('.methods li').map(li => li.text())).toEqual(['machineAddress: 192.0.2.10 (app server)', 'hash'])
    expect(wrapper.find('.app-risk').text()).toBe('820')
    expect(wrapper.find('.app-score').text()).toBe('533: 65% of 820, after its authentication methods (Admin > Risk Score > Defaults)')
    const rows = wrapper.findAll('tbody tr').map(r => r.findAll('td').map(td => td.text()))
    expect(rows).toEqual([['WIN_Prod', '3', '820', 'Direct'], ['LIN_Test', '2', '', 'Via Vault group: App Readers']])
    const links = wrapper.findAll('tbody tr')[0].findAll('a').map(a => a.attributes('href'))
    expect(links).toEqual(['/safes/7', '/accounts?safe=7'])
    // D-419: its Safes export.
    expect(wrapper.findComponent(ReportExportButtons).props('path')).toBe('/api/reports/cyberark-applications/1/safes/export')
  })

  it('says when no account it can reach is scored, and when it reaches no Safe', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve(jsonResponse({ application: { ...DETAIL.application, highestRiskScore: null, applicationRiskScore: null, isDeletedInSource: true, authentications: [] }, safes: [] })))
    const wrapper = mountIt()
    await flushPromises()
    expect(wrapper.find('.app-risk').text()).toBe('None of its accounts is scored')
    expect(wrapper.find('.app-status').text()).toBe('Deleted in CyberArk')
    expect(wrapper.find('.app-score').exists()).toBe(false)
    expect(wrapper.find('.no-methods').text()).toContain('CyberArk advises against')
    expect(wrapper.text()).toContain("It can't retrieve from any Safe.")
    expect(wrapper.findComponent(ReportExportButtons).exists()).toBe(false)
  })

  it('says when there is no such application', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve(jsonResponse(null, { status: 404 })))
    const wrapper = mountIt('99')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('No such CyberArk Application.')
  })
})
