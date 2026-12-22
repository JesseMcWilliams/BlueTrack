import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import ScheduledReports from './ScheduledReports.vue'
import ScheduledReportEdit from './ScheduledReportEdit.vue'
import { useRightsStore } from '../stores/rights'
import { confirmDelete } from '../composables/useConfirmDialog'

vi.mock('../composables/useConfirmDialog', () => ({ confirmDelete: vi.fn(() => Promise.resolve(true)) }))

// D-444: the user's scheduled reports, and an administrator's view of everyone's.
const mine = {
  subscriptionKey: 3, ownerUserKey: 1, ownerName: 'Me', subscriptionName: 'Weekly risk', reportTitle: 'Risk Score', exportPath: '/api/reports/risk-score/export',
  query: 'band=High', pagePath: '/reports/risk-score?band=High', format: 'xlsx', frequency: 'Weekly', runTime: '07:00', runDayOfWeek: 1, runDayOfMonth: null,
  recipients: 'me@example.com; team@example.com', isPaused: false, nextRunAt: '2026-12-28T07:00:00', lastRunAt: '2026-12-21T07:00:00', lastResult: 'Sent', lastDetail: 'Sent to 2 recipient(s)'
}
const theirs = { ...mine, subscriptionKey: 8, ownerUserKey: 2, ownerName: 'Pat', subscriptionName: 'Monthly accounts', frequency: 'Monthly', runDayOfWeek: null, runDayOfMonth: 0, isPaused: true, lastResult: 'NoPermission', lastDetail: 'The subscriber no longer has permission to this report.' }

let calls
function mockApi() {
  calls = []
  globalThis.fetch = vi.fn((url, options = {}) => {
    calls.push({ url, method: options.method ?? 'GET', body: options.body ? JSON.parse(options.body) : null })
    if (options.method) return Promise.resolve({ ok: true, status: options.method === 'DELETE' ? 204 : 200, json: () => Promise.resolve(mine) })
    if (url === '/api/report-subscriptions?all=true') return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve([mine, theirs]) })
    if (url === '/api/report-subscriptions/rules') return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve({ allowedDomains: ['example.com'], ownEmail: null, maxAttachmentMb: 10, maxRecipients: 20 }) })
    if (url === '/api/report-subscriptions/3') return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(mine) })
    return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve([mine]) })
  })
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/scheduled-reports', name: 'scheduled-reports', component: { template: '<div />' } },
      { path: '/scheduled-reports/:subscriptionKey', name: 'scheduled-report-edit', component: { template: '<div />' } },
      { path: '/reports/risk-score', component: { template: '<div />' } }
    ]
  })
}

async function mountList(permissions) {
  const router = makeRouter()
  await router.push('/scheduled-reports')
  useRightsStore().permissionNames = permissions
  const wrapper = mount(ScheduledReports, { global: { plugins: [router] } })
  await flushPromises()
  return wrapper
}

const button = (row, text) => row.findAll('button').find(b => b.text() === text)

describe('ScheduledReports.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('lists the user\'s own, with the schedule, last result and actions', async () => {
    mockApi()
    const wrapper = await mountList(['ScheduleReports'])
    expect(calls.map(c => c.url)).toEqual(['/api/report-subscriptions'])
    const row = wrapper.find('.scheduled-reports-mine tbody tr')
    expect(row.text()).toContain('Weekly risk')
    expect(row.text()).toContain('Mondays at 07:00')
    expect(row.text()).toContain('Sent')
    expect(row.find('a[href="/reports/risk-score?band=High"]').text()).toBe('Risk Score')
    expect(row.find('a[href="/scheduled-reports/3"]').exists()).toBe(true)
    expect(wrapper.find('.scheduled-reports-others').exists()).toBe(false)

    await button(row, 'Send now').trigger('click')
    await flushPromises()
    expect(calls.find(c => c.method === 'POST').url).toBe('/api/report-subscriptions/3/send-now')
    expect(wrapper.text()).toContain('Weekly risk will be sent within a minute.')
  })

  it('shows an administrator everyone else\'s, to pause, resume or delete but not edit or send', async () => {
    mockApi()
    const wrapper = await mountList(['ScheduleReports', 'ManageApplicationConfiguration'])
    const row = wrapper.find('.scheduled-reports-others tbody tr')
    expect(row.text()).toContain('Pat')
    expect(row.text()).toContain('Monthly on the last day at 07:00')
    expect(row.text()).toContain('Paused')
    expect(row.text()).toContain('Not sent: no permission')
    expect(row.text()).toContain('no longer has permission')
    expect(row.find('a[href="/scheduled-reports/8"]').exists()).toBe(false)
    expect(button(row, 'Send now')).toBeUndefined()

    await button(row, 'Resume').trigger('click')
    await flushPromises()
    expect(calls.find(c => c.method === 'POST').url).toBe('/api/report-subscriptions/8/resume')

    await button(wrapper.find('.scheduled-reports-others tbody tr'), 'Delete').trigger('click')
    await flushPromises()
    expect(confirmDelete).toHaveBeenCalled()
    expect(calls.find(c => c.method === 'DELETE').url).toBe('/api/report-subscriptions/8')
  })

  it('says how to add one when there are none', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve([]) }))
    const wrapper = await mountList(['ScheduleReports'])
    expect(wrapper.text()).toContain('Use Schedule... beside Export CSV')
  })
})

describe('ScheduledReportEdit.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('changes the name, schedule and recipients, and goes back to the list', async () => {
    mockApi()
    const router = makeRouter()
    await router.push('/scheduled-reports/3')
    const wrapper = mount(ScheduledReportEdit, { props: { subscriptionKey: '3' }, global: { plugins: [router] } })
    await flushPromises()
    expect(wrapper.find('input[name="subscriptionName"]').element.value).toBe('Weekly risk')
    expect(wrapper.find('select[name="runDayOfWeek"]').element.value).toBe('1')
    expect(wrapper.text()).toContain('at @example.com')

    await wrapper.find('input[name="subscriptionName"]').setValue('Daily risk')
    await wrapper.find('select[name="frequency"]').setValue('Daily')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.find(c => c.method === 'PUT')).toEqual({
      url: '/api/report-subscriptions/3',
      method: 'PUT',
      body: { subscriptionName: 'Daily risk', format: 'xlsx', frequency: 'Daily', runTime: '07:00', runDayOfWeek: 1, runDayOfMonth: null, recipients: 'me@example.com; team@example.com' }
    })
    expect(router.currentRoute.value.name).toBe('scheduled-reports')
  })
})
