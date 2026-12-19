import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import { createPinia, setActivePinia } from 'pinia'
import RiskScoreAdmin from './RiskScoreAdmin.vue'
import RiskAlgorithm from './RiskAlgorithm.vue'
import RiskItemScores from './RiskItemScores.vue'
import { useRightsStore } from '../../stores/rights'
import RiskScoreDefaults from './RiskScoreDefaults.vue'
import RiskFindings from './RiskFindings.vue'

// D-349: Admin > Risk Score: Bands, Defaults and Findings. D-414: Algorithm, Scores, and links to the related pages.

function jsonResponse(body, ok = true, status = 200) {
  return Promise.resolve({ ok, status, json: () => Promise.resolve(body) })
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/admin/risk-score-bands', name: 'admin-risk-score-bands', component: RiskScoreAdmin },
      { path: '/admin/risk-score-bands/new', name: 'admin-risk-score-band-create', component: { template: '<div />' } },
      { path: '/admin/risk-score-bands/:riskScoreBandKey', name: 'admin-risk-score-band-edit', component: { template: '<div />' } },
      { path: '/targets/:targetKey', name: 'target-edit', component: { template: '<div />' } },
      { path: '/access-groups/:accessGroupKey', name: 'access-group-edit', component: { template: '<div />' } },
      { path: '/admin/data-sources', name: 'admin-data-sources', component: { template: '<div />' } },
      { path: '/admin/target-match-review', name: 'admin-target-match-review', component: { template: '<div />' } },
      { path: '/admin/import-mapping-profiles', name: 'admin-import-mapping-profiles', component: { template: '<div />' } },
      { path: '/reports/risk-score', name: 'reports-risk-score', component: { template: '<div />' } },
      { path: '/accounts/:accountKey', name: 'account-progress-detail', component: { template: '<div />' } }
    ]
  })
}

const defaults = () => ({
  defaultAddressTargetRiskScore: 0, defaultTargetRiskScore: 0, defaultAccessGroupRiskScore: 0,
  findingTypes: [
    { findingType: 'DnaHardCodedSecret', displayName: 'Hard-coded secret', description: 'd1', riskValue: 300, isEnabled: true },
    { findingType: 'DnaPassTheHash', displayName: 'Pass-the-Hash vulnerable', description: 'd2', riskValue: 400, isEnabled: true }
  ],
  authMethodDiscounts: [
    { methodKind: 'machineAddress', displayName: 'Allowed machines', description: 'm1', discountPercent: 15 },
    { methodKind: 'hash', displayName: 'Hash', description: 'm2', discountPercent: 20 }
  ],
  applicationRiskFloorPercent: 40
})

function grant(...permissionNames) {
  useRightsStore().$patch({ loaded: true, authenticated: true, permissionNames })
}

describe('RiskScoreAdmin.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  afterEach(() => {
    vi.restoreAllMocks()
    delete globalThis.fetch
  })

  it('opens on Bands, and a tab is kept in the address', async () => {
    globalThis.fetch = vi.fn(url => {
      if (url === '/api/admin/risk-score-bands') return jsonResponse([])
      if (url === '/api/admin/risk-score/defaults') return jsonResponse(defaults())
      throw new Error(`Unexpected fetch: ${url}`)
    })
    const router = makeRouter()
    router.push('/admin/risk-score-bands')
    await router.isReady()
    const wrapper = mount(RiskScoreAdmin, { global: { plugins: [router] } })
    await flushPromises()

    expect(wrapper.find('h2').text()).toBe('Risk Score')
    const tabs = wrapper.findAll('[role="tab"]')
    expect(tabs.map(t => t.text())).toEqual(['Bands', 'Defaults', 'Algorithm', 'Scores', 'Findings'])
    expect(tabs[0].attributes('aria-selected')).toBe('true')

    await tabs[1].trigger('click')
    await flushPromises()
    expect(router.currentRoute.value.query.tab).toBe('defaults')
    expect(wrapper.findComponent(RiskScoreDefaults).exists()).toBe(true)
  })
})

describe('RiskScoreDefaults.vue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    delete globalThis.fetch
  })

  it('saves the default scores and the finding values, and says when scores will recalculate', async () => {
    const calls = []
    globalThis.fetch = vi.fn((url, options) => {
      calls.push({ url, options })
      if (url === '/api/admin/risk-score/defaults' && !options) return jsonResponse(defaults())
      if (url === '/api/admin/risk-score/defaults') return jsonResponse({ defaults: defaults(), rescore: true })
      throw new Error(`Unexpected fetch: ${url}`)
    })
    const wrapper = mount(RiskScoreDefaults)
    await flushPromises()

    const numbers = wrapper.findAll('input[type="number"]')
    await numbers[1].setValue(150)
    await wrapper.find('input[aria-label="Risk value for Pass-the-Hash vulnerable"]').setValue(500)
    await wrapper.find('input[aria-label="Hard-coded secret counts"]').setValue(false)
    await wrapper.find('input[aria-label="Discount for Hash"]').setValue(30)
    await wrapper.find('input[name="applicationRiskFloorPercent"]').setValue(35)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const put = calls.find(c => c.options?.method === 'PUT')
    expect(JSON.parse(put.options.body)).toEqual({
      defaultAddressTargetRiskScore: 0, defaultTargetRiskScore: 150, defaultAccessGroupRiskScore: 0,
      findingTypes: [
        { findingType: 'DnaHardCodedSecret', riskValue: 300, isEnabled: false },
        { findingType: 'DnaPassTheHash', riskValue: 500, isEnabled: true }
      ],
      authMethodDiscounts: [{ methodKind: 'machineAddress', discountPercent: 15 }, { methodKind: 'hash', discountPercent: 30 }],
      applicationRiskFloorPercent: 35
    })
    expect(wrapper.find('[role="status"]').text()).toContain('marked to recalculate')
  })

  it('shows the API\'s reason when the values are refused', async () => {
    globalThis.fetch = vi.fn((url, options) => (options
      ? jsonResponse({ detail: 'Default scores are 0 to 1,000.' }, false, 400)
      : jsonResponse(defaults())))
    const wrapper = mount(RiskScoreDefaults)
    await flushPromises()
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('Default scores are 0 to 1,000.')
  })
})

describe('RiskFindings.vue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    delete globalThis.fetch
  })

  const finding = (overrides = {}) => ({
    findingType: 'DnaHardCodedSecret', findingName: 'Hard-coded secret', riskValue: 300, isEnabled: true,
    targetKey: 5, targetName: 'SRV01', accountKey: null, accountName: null, userName: null, address: null, safeName: null, findingCount: 2,
    ...overrides
  })

  it('lists each finding on its target or account, filters by kind, and refreshes from DNA', async () => {
    const calls = []
    globalThis.fetch = vi.fn((url, options) => {
      calls.push({ url, options })
      if (url === '/api/admin/risk-score/findings') {
        return jsonResponse({
          total: 2, max: 2000,
          findings: [finding(), finding({ findingType: 'DnaPassTheHash', findingName: 'Pass-the-Hash vulnerable', isEnabled: false, targetKey: null, targetName: null, accountKey: 9, userName: 'svc', address: 'db01', safeName: 'Apps', findingCount: 1 })]
        })
      }
      if (url === '/api/admin/risk-score/findings/refresh') return jsonResponse({ total: 2 })
      throw new Error(`Unexpected fetch: ${url}`)
    })
    const router = makeRouter()
    const wrapper = mount(RiskFindings, { global: { plugins: [router] } })
    await flushPromises()

    const rows = wrapper.findAll('tbody tr').map(r => r.text())
    expect(rows[0]).toContain('Target SRV01')
    expect(rows[0]).toContain('300')
    expect(rows[1]).toContain('Account svc at db01')
    expect(rows[1]).toContain('Not counted')

    await wrapper.find('select').setValue('DnaPassTheHash')
    expect(wrapper.findAll('tbody tr')).toHaveLength(1)

    await wrapper.findAll('button').find(b => b.text() === 'Refresh from DNA').trigger('click')
    await flushPromises()
    expect(calls.find(c => c.url === '/api/admin/risk-score/findings/refresh').options.method).toBe('POST')
    expect(wrapper.find('[role="status"]').text()).toContain('Findings refreshed')
  })
})

describe('RiskScoreAdmin.vue, D-414', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  afterEach(() => {
    vi.restoreAllMocks()
    delete globalThis.fetch
  })

  async function open(tab) {
    const router = makeRouter()
    router.push({ path: '/admin/risk-score-bands', query: tab ? { tab } : {} })
    await router.isReady()
    const wrapper = mount(RiskScoreAdmin, { global: { plugins: [router] } })
    await flushPromises()
    return wrapper
  }

  it('links the related pages a user may open, and no others', async () => {
    globalThis.fetch = vi.fn(() => jsonResponse([]))
    grant('ManageRiskScoreBands', 'ViewRiskReport', 'ManageTargets')
    const wrapper = await open()
    expect(wrapper.findAll('.risk-related a').map(a => a.text())).toEqual(['Reports > Risk Score', 'Target Match Review', 'Import Mapping Profiles'])
  })

  it('saves the algorithm and says when scores will recalculate', async () => {
    const calls = []
    globalThis.fetch = vi.fn((url, options) => {
      calls.push({ url, options })
      if (url === '/api/admin/risk-score/algorithm' && !options) return jsonResponse({ activeRiskAlgorithm: 'DominantPlusTail' })
      if (url === '/api/admin/risk-score/algorithm') return jsonResponse({ activeRiskAlgorithm: 'CombinedExposure', rescore: true })
      throw new Error(`Unexpected fetch: ${url}`)
    })
    grant('ManageRiskScoreBands')
    const wrapper = await open('algorithm')
    expect(wrapper.findComponent(RiskAlgorithm).exists()).toBe(true)
    expect(wrapper.find('input[value="DominantPlusTail"]').element.checked).toBe(true)

    await wrapper.find('input[value="CombinedExposure"]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    const put = calls.find(c => c.options?.method === 'PUT')
    expect(JSON.parse(put.options.body)).toEqual({ activeRiskAlgorithm: 'CombinedExposure' })
    expect(wrapper.find('[role="status"]').text()).toContain('marked to recalculate')
  })

  it('lists every item\'s base score, links those the user may edit, and narrows by kind', async () => {
    const urls = []
    globalThis.fetch = vi.fn(url => {
      urls.push(url)
      return jsonResponse({
        total: 3, max: 500,
        items: [
          { kind: 'DiscoveryOu', itemKey: 4, name: 'OU=Admins,DC=company,DC=com', score: 900, detail: 'company.com' },
          { kind: 'AccessGroup', itemKey: 2, name: 'Domain Admins', score: 850, detail: 'Domain' },
          { kind: 'Target', itemKey: 7, name: 'DC01', score: 800, detail: 'Server' }
        ]
      })
    })
    grant('ManageRiskScoreBands', 'ManageTargets')
    const wrapper = await open('scores')
    expect(wrapper.findComponent(RiskItemScores).exists()).toBe(true)
    expect(urls).toEqual(['/api/admin/risk-score/item-scores'])
    const rows = wrapper.findAll('tbody tr')
    expect(rows.map(r => r.findAll('td').map(td => td.text()))).toEqual([
      ['900', 'Discovery OU', 'OU=Admins,DC=company,DC=com', 'company.com'],
      ['850', 'Access group', 'Domain Admins', 'Domain'],
      ['800', 'Target', 'DC01', 'Server']
    ])
    // Only the target is linked: this user may edit targets, not access groups or data sources.
    expect(wrapper.findAll('tbody a').map(a => a.attributes('href'))).toEqual(['/targets/7'])

    await wrapper.find('select[name="kind"]').setValue('Target')
    await flushPromises()
    expect(urls.at(-1)).toBe('/api/admin/risk-score/item-scores?kind=Target')
  })
})
