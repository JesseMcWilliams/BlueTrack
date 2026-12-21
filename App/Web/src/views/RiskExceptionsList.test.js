import { describe, it, expect, beforeEach, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import RiskExceptionsList from './RiskExceptionsList.vue'
import ReportExportButtons from '../components/ReportExportButtons.vue'
import { useRightsStore } from '../stores/rights'

// D-124 Phase 3: this page had no component-level Vitest coverage before
// this phase -- establishes coverage for the new pager UI and the
// two-count summary, following Targets.test.js/AccessGroups.test.js's own
// D-121 mocking style.
function jsonResponse(body, { ok = true, status = 200, totalCount = null, filteredCount = totalCount } = {}) {
  return {
    ok,
    status,
    headers: {
      get: (name) => {
        if (name === 'X-Total-Count') return totalCount !== null ? String(totalCount) : null
        if (name === 'X-Filtered-Count') return filteredCount !== null ? String(filteredCount) : null
        return null
      }
    },
    json: () => Promise.resolve(body)
  }
}

const sampleException = {
  exceptionKey: 1,
  exceptionID: 'EXC-2026-0001',
  scopeType: 'Account',
  scopeName: 'svc-web01',
  justification: 'Vendor delay',
  approvedByName: 'Jane Analyst',
  approvalDate: '2026-01-01',
  reviewDate: '2026-06-01',
  statusName: 'Active'
}

function mockInitialLoad({ exceptions = [sampleException], totalCount = exceptions.length, filteredCount = totalCount } = {}) {
  globalThis.fetch = vi.fn((url) => {
    if (url.startsWith('/api/risk-exceptions')) return Promise.resolve(jsonResponse(exceptions, { totalCount, filteredCount }))
    return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
  })
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/risk-exceptions/new', name: 'risk-exception-create', component: { template: '<div />' } },
      { path: '/risk-exceptions/overdue', name: 'risk-exceptions-overdue-worklist', component: { template: '<div />' } },
      { path: '/risk-exceptions/approvals', name: 'risk-exceptions-approval-worklist', component: { template: '<div />' } },
      { path: '/risk-exceptions/:exceptionKey', name: 'risk-exception-edit', component: { template: '<div />' } }
    ]
  })
}

describe('RiskExceptionsList.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('loads and renders the exceptions list', async () => {
    mockInitialLoad()
    const wrapper = mount(RiskExceptionsList, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.text()).toContain('EXC-2026-0001')
    expect(wrapper.findComponent(ReportExportButtons).props('path')).toBe('/api/risk-exceptions/export')   // D-420
  })

  // UI review W3-6
  it('links to the overdue worklist for everyone, and to the approval worklist only for approvers', async () => {
    mockInitialLoad()
    const viewer = mount(RiskExceptionsList, { global: { plugins: [makeRouter()] } })
    await flushPromises()
    expect(viewer.findAll('a').map(a => a.text())).toContain('Reviews overdue')
    expect(viewer.findAll('a').map(a => a.text())).not.toContain('Approval worklist')

    useRightsStore().permissionNames = ['ApproveExceptions']
    mockInitialLoad()
    const approver = mount(RiskExceptionsList, { global: { plugins: [makeRouter()] } })
    await flushPromises()
    expect(approver.findAll('a').map(a => a.text())).toContain('Approval worklist')
  })

  it('shows the "Showing N of M matching (of total)" count summary once both headers are known', async () => {
    mockInitialLoad({ exceptions: [sampleException], totalCount: 60, filteredCount: 12 })
    const wrapper = mount(RiskExceptionsList, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.text()).toContain('Showing 1–1 of 12 matching (60 total)')
  })

  it('sends page/pageSize query params on load, defaulting pageSize to 50', async () => {
    mockInitialLoad({ exceptions: [] })
    const wrapper = mount(RiskExceptionsList, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const calls = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/risk-exceptions?'))
    expect(calls.some(u => u.includes('page=1') && u.includes('pageSize=50'))).toBe(true)
  })

  it('clicking Next advances to page 2, and a subsequent filter change resets back to page 1', async () => {
    mockInitialLoad({ exceptions: [sampleException], totalCount: 150, filteredCount: 150 })
    const wrapper = mount(RiskExceptionsList, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const nextButton = wrapper.findAll('.pager button').find(b => b.text().includes('Next'))
    await nextButton.trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('Page 2 of')

    const statusSelect = wrapper.findAll('select')[0]
    await statusSelect.setValue('Revoked')   // D-384: Active is already the default
    await flushPromises()

    const calls = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/risk-exceptions?'))
    expect(calls.at(-1)).toContain('page=1')
    expect(calls.at(-1)).toContain('status=Revoked')
  })

  // D-384: Active by default (revoked exceptions out of the way); All sends no status; Expired means past review.
  it('shows Active exceptions by default, every status with All, and past-review ones with Expired', async () => {
    mockInitialLoad({ exceptions: [sampleException] })
    const wrapper = mount(RiskExceptionsList, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const calls = () => globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/risk-exceptions?'))
    expect(calls().at(-1)).toContain('status=Active')

    const statusSelect = wrapper.findAll('select')[0]
    await statusSelect.setValue('All')
    await flushPromises()
    expect(calls().at(-1)).not.toContain('status=')

    await statusSelect.setValue('Expired')
    await flushPromises()
    expect(calls().at(-1)).toContain('status=Expired')
    expect(statusSelect.text()).toContain('Expired (past review date, or rejected at expiry)')
  })

  // D-426: Pending and Rejected in the status filter; the approvals so far; bulk approve with an optional comment.
  it('filters by Pending, shows the approvals so far, and bulk-approves the selection', async () => {
    useRightsStore().permissionNames = ['ApproveExceptions']
    const pendingRow = { ...sampleException, statusName: 'Pending', approvalDate: null, approvedByName: null, approvalCount: 1, approvalsRequired: 2 }
    mockInitialLoad({ exceptions: [pendingRow] })
    const base = globalThis.fetch.getMockImplementation()
    globalThis.fetch = vi.fn((url, options) => (url === '/api/risk-exceptions/bulk-approve'
      ? Promise.resolve(jsonResponse({ requested: 1, changed: 1, skipped: [] }))
      : base(url, options)))
    const wrapper = mount(RiskExceptionsList, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const statusSelect = wrapper.findAll('select')[0]
    expect(statusSelect.text()).toContain('Pending')
    expect(statusSelect.text()).toContain('Rejected')
    await statusSelect.setValue('Pending')
    await flushPromises()
    expect(globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/risk-exceptions?')).at(-1)).toContain('status=Pending')
    expect(wrapper.find('tbody').text()).toContain('1 of 2')

    await wrapper.findAll('label').find(l => l.text() === 'Select exceptions for bulk actions').find('input').setValue(true)
    await wrapper.find('tbody input[type="checkbox"]').setValue(true)
    await wrapper.findAll('button').find(b => b.text() === 'Approve…').trigger('click')
    await wrapper.find('form.bulk-panel input').setValue('Reviewed together')
    await wrapper.find('form.bulk-panel').trigger('submit')
    await flushPromises()

    const call = globalThis.fetch.mock.calls.find(c => c[0] === '/api/risk-exceptions/bulk-approve')
    expect(JSON.parse(call[1].body)).toEqual({ keys: [1], comment: 'Reviewed together' })
  })
})
