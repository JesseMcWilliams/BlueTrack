import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ScheduleReport from './ScheduleReport.vue'
import { useRightsStore } from '../stores/rights'

// D-444: Schedule... beside the export buttons subscribes to the export with the page's filters.
let calls
function mockApi({ rules = { allowedDomains: ['example.com'], ownEmail: 'me@example.com', maxAttachmentMb: 10, maxRecipients: 20 }, post = { ok: true, status: 201 } } = {}) {
  calls = []
  globalThis.fetch = vi.fn((url, options = {}) => {
    calls.push({ url, method: options.method ?? 'GET', body: options.body ? JSON.parse(options.body) : null })
    if (options.method === 'POST') return Promise.resolve({ ...post, json: () => Promise.resolve(post.body ?? {}) })
    return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(rules) })
  })
}

async function mountAt(path, permissions = ['ScheduleReports'], params = { sort: 'riskScore:desc', band: ['High', 'Critical'], deletedOnly: false }) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/reports/risk-score', name: 'reports-risk-score', meta: { breadcrumb: 'shell.routes.reportsRiskScore' }, component: { template: '<div />' } },
      { path: '/scheduled-reports', name: 'scheduled-reports', component: { template: '<div />' } }
    ]
  })
  await router.push(path)
  useRightsStore().permissionNames = permissions
  const wrapper = mount(ScheduleReport, { props: { path: '/api/reports/risk-score/export', params }, global: { plugins: [router] } })
  await flushPromises()
  return wrapper
}

describe('ScheduleReport.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('shows nothing without ScheduleReports', async () => {
    mockApi()
    const wrapper = await mountAt('/reports/risk-score', [])
    expect(wrapper.find('button').exists()).toBe(false)
  })

  it('subscribes to the export with the page filters, title and address', async () => {
    mockApi()
    const wrapper = await mountAt('/reports/risk-score?band=High&band=Critical&sort=riskScore:desc')
    const toggle = wrapper.find('button.schedule-report-toggle')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    await toggle.trigger('click')
    await flushPromises()
    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(wrapper.find('input[name="subscriptionName"]').element.value).toBe('Risk Score')
    expect(wrapper.find('textarea[name="recipients"]').element.value).toBe('me@example.com')
    expect(wrapper.text()).toContain('at @example.com, or your own (me@example.com)')

    await wrapper.find('select[name="frequency"]').setValue('Monthly')
    expect(wrapper.find('select[name="runDayOfMonth"]').exists()).toBe(true)
    expect(wrapper.find('select[name="runDayOfWeek"]').exists()).toBe(false)
    await wrapper.find('select[name="runDayOfMonth"]').setValue('0')
    await wrapper.find('textarea[name="recipients"]').setValue('me@example.com; team@example.com')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.find(c => c.method === 'POST')).toEqual({
      url: '/api/report-subscriptions',
      method: 'POST',
      body: {
        subscriptionName: 'Risk Score', format: 'xlsx', frequency: 'Monthly', runTime: '07:00', runDayOfWeek: 1, runDayOfMonth: 0,
        recipients: 'me@example.com; team@example.com', reportTitle: 'Risk Score', exportPath: '/api/reports/risk-score/export',
        query: 'sort=riskScore%3Adesc&band=High&band=Critical', pagePath: '/reports/risk-score?band=High&band=Critical&sort=riskScore:desc'
      }
    })
    expect(wrapper.find('form').exists()).toBe(false)
    expect(wrapper.find('[role="status"]').text()).toContain('Scheduled.')
    expect(wrapper.find('[role="status"] a').text()).toBe('Scheduled Reports')
  })

  it('shows the API refusal and keeps the form open', async () => {
    mockApi({ post: { ok: false, status: 403, body: { title: 'No permission', detail: "You don't have permission to this report." } } })
    const wrapper = await mountAt('/reports/risk-score')
    await wrapper.find('button.schedule-report-toggle').trigger('click')
    await flushPromises()
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe("You don't have permission to this report.")
    expect(wrapper.find('form').exists()).toBe(true)
  })

  it('says when only the subscriber can be sent to and BlueTrack lacks their address', async () => {
    mockApi({ rules: { allowedDomains: [], ownEmail: null, maxAttachmentMb: 10, maxRecipients: 20 } })
    const wrapper = await mountAt('/reports/risk-score')
    await wrapper.find('button.schedule-report-toggle').trigger('click')
    await flushPromises()
    expect(wrapper.find('textarea[name="recipients"]').element.value).toBe('')
    expect(wrapper.text()).toContain("BlueTrack doesn't know it")
  })
})
