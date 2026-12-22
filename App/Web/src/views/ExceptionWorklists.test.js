import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import RiskExceptionsApprovalWorklist from './RiskExceptionsApprovalWorklist.vue'
import RiskExceptionsOverdueWorklist from './RiskExceptionsOverdueWorklist.vue'
import ReportExportButtons from '../components/ReportExportButtons.vue'
import { useRightsStore } from '../stores/rights'

// D-421: both worklists use GET /api/risk-exceptions with a fixed status, so they get its filter, sort, paging and export.
const stub = { template: '<div />' }
function makeRouter() {
  return createRouter({ history: createMemoryHistory(), routes: [{ path: '/:p(.*)*', name: 'any', component: stub },
    { path: '/a/:accountKey', name: 'account-progress-detail', component: stub },
    { path: '/e/:exceptionKey', name: 'risk-exception-edit', component: stub }] })
}
const row = { exceptionKey: 1, exceptionID: 'EX-1', scopeType: 'Application', scopeName: 'Payroll', justification: 'x', approvedByName: 'Pat', reviewDate: '2026-12-01' }
function mockFetch() {
  globalThis.fetch = vi.fn(() => Promise.resolve({ ok: true, status: 200, headers: { get: () => '1' }, json: () => Promise.resolve([row]) }))
}
// D-438: the filters' choices load too; these are the list's own calls.
const urls = () => globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/risk-exceptions'))

describe('exception worklists', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('the approval worklist asks for the exceptions awaiting my approval, shows Requested By, and exports the same set', async () => {
    useRightsStore().permissionNames = ['ApproveExceptions']
    mockFetch()
    const wrapper = mount(RiskExceptionsApprovalWorklist, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    // D-426: Pending, not requested or approved by the signed-in user.
    expect(urls()[0]).toMatch(/^\/api\/risk-exceptions\?status=AwaitingMe&page=1&pageSize=\d+$/)
    expect(wrapper.findAll('th').map(th => th.text())).toContain('Requested By')
    const buttons = wrapper.findComponent(ReportExportButtons)
    expect(buttons.props('path')).toBe('/api/risk-exceptions/export')
    expect(buttons.props('params')).toMatchObject({ status: 'AwaitingMe' })
  })

  it('the approval worklist needs ApproveExceptions and does not load without it', async () => {
    mockFetch()
    const wrapper = mount(RiskExceptionsApprovalWorklist, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toBe('You do not have the ApproveExceptions permission.')
    expect(globalThis.fetch).not.toHaveBeenCalled()
  })

  it('the overdue worklist asks for Overdue, oldest review first, and the scope filter reloads from page 1', async () => {
    mockFetch()
    const wrapper = mount(RiskExceptionsOverdueWorklist, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(urls()[0]).toContain('status=Overdue')
    expect(urls()[0]).toContain('sort=reviewDate%3Aasc')
    expect(wrapper.findAll('th').map(th => th.text())).not.toContain('Approved By')
    expect(wrapper.findComponent(ReportExportButtons).props('params')).toMatchObject({ status: 'Overdue', sort: 'reviewDate:asc' })

    await wrapper.find('select').setValue('Account')
    await flushPromises()
    expect(urls().at(-1)).toContain('scopeType=Account')
    expect(urls().at(-1)).toContain('page=1')
  })
})
