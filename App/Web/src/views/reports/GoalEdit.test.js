import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import GoalEdit from './GoalEdit.vue'

vi.mock('../../composables/useFlash', () => ({ flash: vi.fn(), savedMessage: (t, name) => `Saved ${name}` }))

// D-443: adding and changing a goal.
const reference = {
  dim_blueprint_stage: [{ key: 1, name: 'Discovered' }, { key: 5, name: 'Managed' }],
  dim_progress_status: [{ key: 2, name: 'In Progress' }, { key: 4, name: 'Complete' }, { key: 5, name: 'Risk Accepted / Excluded' }]
}
const scopeOptions = { applications: [{ applicationKey: 7, applicationName: 'Payroll' }], businessUnits: ['Finance', 'HR'], safes: [] }
const saved = {
  goalKey: 4, goalName: 'Finance managed', measure: 'Stage', stageKey: 5, statusKey: null, applicationKey: null, businessUnit: 'Finance',
  targetPercent: 75.5, targetDate: '2027-06-30'
}

let requests
function mockApi() {
  requests = []
  globalThis.fetch = vi.fn((url, options = {}) => {
    requests.push({ url, method: options.method ?? 'GET', body: options.body ? JSON.parse(options.body) : null })
    if (url === '/api/account-progress/reference-data') return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(reference) })
    if (url === '/api/reports/scope-filter-options') return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(scopeOptions) })
    return Promise.resolve({ ok: true, status: options.method === 'POST' ? 201 : 200, json: () => Promise.resolve(saved) })
  })
}

async function mountEdit(goalKey = null) {
  const page = { template: '<div />' }
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/', name: 'home', component: page }, { path: '/reports/goals', name: 'reports-goals', component: page }] })
  await router.push('/')
  const wrapper = mount(GoalEdit, { props: { goalKey }, global: { plugins: [router] } })
  await flushPromises()
  return { wrapper, router }
}

describe('GoalEdit.vue', () => {
  afterEach(() => vi.restoreAllMocks())

  it('adds a status goal for one Application, offering only statuses in scope', async () => {
    mockApi()
    const { wrapper, router } = await mountEdit()
    expect(wrapper.get('h2').text()).toBe('New Goal')
    await wrapper.get('input[maxlength="200"]').setValue('Payroll in progress')
    await wrapper.get('select[name="measure"]').setValue('Status')
    const statusOptions = wrapper.get('select[name="statusKey"]').findAll('option').map(o => o.text())
    expect(statusOptions).toEqual(['Choose...', 'In Progress', 'Complete'])
    await wrapper.get('select[name="statusKey"]').setValue('2')
    await wrapper.get('select[name="scope"]').setValue('application')
    await wrapper.get('select[name="applicationKey"]').setValue('7')
    await wrapper.get('input[type="number"]').setValue('60')
    await wrapper.get('input[type="date"]').setValue('2027-01-31')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const post = requests.find(r => r.method === 'POST')
    expect(post.url).toBe('/api/goals')
    expect(post.body).toEqual({
      goalName: 'Payroll in progress', measure: 'Status', stageKey: null, statusKey: 2, applicationKey: 7, businessUnit: null,
      targetPercent: 60, targetDate: '2027-01-31'
    })
    expect(router.currentRoute.value.name).toBe('reports-goals')
  })

  it('loads a goal to change and saves it back', async () => {
    mockApi()
    const { wrapper } = await mountEdit('4')
    expect(wrapper.get('h2').text()).toBe('Edit Goal')
    expect(wrapper.get('select[name="measure"]').element.value).toBe('Stage')
    expect(wrapper.get('select[name="stageKey"]').element.value).toBe('5')
    expect(wrapper.get('select[name="scope"]').element.value).toBe('businessUnit')
    expect(wrapper.get('input[name="businessUnit"]').element.value).toBe('Finance')
    expect(wrapper.findAll('datalist option').map(o => o.attributes('value'))).toEqual(['Finance', 'HR'])

    await wrapper.get('form').trigger('submit')
    await flushPromises()
    const put = requests.find(r => r.method === 'PUT')
    expect(put.url).toBe('/api/goals/4')
    expect(put.body).toMatchObject({ measure: 'Stage', stageKey: 5, statusKey: null, applicationKey: null, businessUnit: 'Finance', targetPercent: 75.5 })
  })

  it('shows the refusal the API gives', async () => {
    mockApi()
    const { wrapper } = await mountEdit()
    globalThis.fetch = vi.fn(() => Promise.resolve({ ok: false, status: 409, json: () => Promise.resolve({ detail: 'Another goal already has this name.' }) }))
    await wrapper.get('input[maxlength="200"]').setValue('Dup')
    await wrapper.get('input[type="date"]').setValue('2027-01-31')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toBe('Another goal already has this name.')
  })
})
