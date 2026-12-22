import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import Goals from './Goals.vue'
import { useRightsStore } from '../../stores/rights'

vi.mock('../../composables/useConfirmDialog', () => ({ confirmDelete: vi.fn(() => Promise.resolve(true)) }))

// D-443: the Goals report: every goal with where it stands; ManageGoals adds, changes and deletes.
const goals = [
  {
    goalKey: 3, goalName: 'Payroll compliant', measure: 'Compliant', applicationKey: 7, applicationName: 'Payroll', businessUnit: null,
    targetPercent: 90, targetDate: '2027-03-01',
    progress: { snapshotDate: '2026-12-20', inScopeAccounts: 40, goalAccounts: 20, currentPercent: 50, pacePerWeek: 2.5, projectedDate: '2027-04-01', status: 'AtRisk' }
  },
  {
    goalKey: 4, goalName: 'Finance managed', measure: 'Stage', stageName: 'Managed', applicationKey: null, businessUnit: 'Finance',
    targetPercent: 75.5, targetDate: '2027-06-30',
    progress: { snapshotDate: '2026-12-20', inScopeAccounts: 10, goalAccounts: 8, currentPercent: 80, pacePerWeek: null, projectedDate: null, status: 'Met' }
  }
]

let calls
function mockApi() {
  calls = []
  globalThis.fetch = vi.fn((url, options = {}) => {
    calls.push({ url, method: options.method ?? 'GET' })
    if (options.method === 'DELETE') return Promise.resolve({ ok: true, status: 204, json: () => Promise.resolve(null) })
    return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(goals) })
  })
}

async function mountGoals(permissions) {
  const page = { template: '<div />' }
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/reports/goals', name: 'reports-goals', component: page },
      { path: '/reports/goals/new', name: 'goal-create', component: page },
      { path: '/reports/goals/:goalKey', name: 'goal-edit', component: page },
      { path: '/reports/trends', name: 'reports-trends', component: page }
    ]
  })
  await router.push('/reports/goals')
  useRightsStore().permissionNames = permissions
  const wrapper = mount(Goals, { global: { plugins: [router] } })
  await flushPromises()
  return wrapper
}

describe('Goals.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('lists each goal with where it stands, each opening on Trends; a Viewer gets no changes', async () => {
    mockApi()
    const wrapper = await mountGoals(['ViewDashboard'])
    const rows = wrapper.findAll('tbody tr')
    expect(rows).toHaveLength(2)
    expect(rows[0].text()).toContain('% Compliant')
    expect(rows[0].text()).toContain('Application Payroll')
    expect(rows[0].text()).toContain('90% by')
    expect(rows[0].text()).toContain('50% (20 of 40)')
    expect(rows[0].text()).toContain('+2.5 pts a week')
    expect(rows[0].get('.goal-status').text()).toBe('At risk')
    expect(rows[0].get('a').attributes('href')).toBe('/reports/trends?goal=3')
    expect(rows[1].text()).toContain('At or past Managed')
    expect(rows[1].text()).toContain('Business unit Finance')
    expect(rows[1].text()).toContain('75.5% by')
    expect(rows[1].get('.goal-status').text()).toBe('Met')
    expect(wrapper.text()).toContain('From the nightly snapshot of')
    expect(wrapper.text()).not.toContain('New goal')
    expect(wrapper.findAll('button')).toHaveLength(0)
  })

  it('lets a ManageGoals holder add, edit and delete', async () => {
    mockApi()
    const wrapper = await mountGoals(['ViewDashboard', 'ManageGoals'])
    expect(wrapper.get('a.btn-primary').attributes('href')).toBe('/reports/goals/new')
    expect(wrapper.find('a[aria-label="Edit Payroll compliant"]').attributes('href')).toBe('/reports/goals/3')
    await wrapper.get('button[aria-label="Delete Payroll compliant"]').trigger('click')
    await flushPromises()
    expect(calls.some(c => c.method === 'DELETE' && c.url === '/api/goals/3')).toBe(true)
  })
})
