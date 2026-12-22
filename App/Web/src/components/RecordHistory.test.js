import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import RecordHistory from './RecordHistory.vue'
import { useRightsStore } from '../stores/rights'

// D-442: a record's History loads when it's opened, 50 at a time, and shows who changed what.
const edit = {
  auditEventKey: 31, occurredAt: '2026-12-20T10:00:00Z', eventType: 'FieldEdit', performedBy: 'Pat Analyst', detail: null, reason: 'Moved on',
  part: 'progress', partLabel: null,
  changes: [
    { fieldName: 'CurrentStageKey', oldValue: '1', newValue: '2', oldName: 'Discovery', newName: 'Onboarding' },
    { fieldName: 'Notes', oldValue: null, newValue: 'Checked', oldName: null, newName: null }
  ]
}
const exceptionEvent = {
  auditEventKey: 30, occurredAt: '2026-12-19T10:00:00Z', eventType: 'ExceptionApproved', performedBy: 'Sam Approver', detail: 'Approved',
  reason: null, part: 'exception', partLabel: 'EX-0007', changes: []
}
const snapshot = {
  auditEventKey: null, occurredAt: '2026-12-18T00:00:00', eventType: 'NightlySnapshot', performedBy: null, detail: null, reason: null,
  part: 'snapshot', partLabel: null, changes: [{ fieldName: 'CurrentStatusKey', oldValue: '3', newValue: '4', oldName: 'Not Started', newName: 'In Progress' }]
}

let urls
function mockApi(pages) {
  urls = []
  globalThis.fetch = vi.fn(url => {
    urls.push(url)
    const body = pages[urls.length - 1]
    return Promise.resolve(body ? { ok: true, status: 200, json: () => Promise.resolve(body) } : { ok: false, status: 500, json: () => Promise.resolve(null) })
  })
}

async function mountHistory(permissions = []) {
  const router = createRouter({ history: createMemoryHistory(), routes: [
    { path: '/', name: 'home', component: { template: '<div />' } },
    { path: '/admin/audit-log', name: 'admin-audit-log', component: { template: '<div />' } }
  ] })
  await router.push('/')
  useRightsStore().permissionNames = permissions
  const wrapper = mount(RecordHistory, { props: { kind: 'account', recordKey: 42 }, global: { plugins: [router] } })
  await flushPromises()
  return wrapper
}

async function open(wrapper) {
  const details = wrapper.find('details')
  details.element.open = true
  await details.trigger('toggle')
  await flushPromises()
}

describe('RecordHistory.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('loads nothing until it is opened, then shows who changed what, with names for keys', async () => {
    mockApi([{ entries: [edit, exceptionEvent, snapshot], hasMore: false }])
    const wrapper = await mountHistory()
    expect(urls).toEqual([])
    expect(wrapper.find('table').exists()).toBe(false)

    await open(wrapper)
    expect(urls).toEqual(['/api/history/account/42?page=1&pageSize=50'])
    const rows = wrapper.findAll('tbody tr')
    expect(rows).toHaveLength(3)
    expect(rows[0].text()).toContain('Pat Analyst')
    expect(rows[0].text()).toContain('FieldEdit (progress)')
    expect(rows[0].text()).toContain('Stage: Discovery → Onboarding')
    expect(rows[0].text()).toContain('Notes: (empty) → Checked')
    expect(rows[0].text()).toContain('Reason: Moved on')
    expect(rows[1].text()).toContain('(risk exception: EX-0007)')
    expect(rows[2].text()).toContain('Nightly snapshot')
    expect(rows[2].text()).toContain('Changed overnight')
    expect(rows[2].text()).toContain('Status: Not Started → In Progress')
    expect(wrapper.text()).not.toContain('Show more')
    // No ViewAuditLog: no link to the Audit Log.
    expect(wrapper.text()).not.toContain('Open in the Audit Log')

    // Closing and opening again doesn't load again.
    await open(wrapper)
    expect(urls).toHaveLength(1)
  })

  it('shows more on request, and links to the record in the Audit Log for ViewAuditLog holders', async () => {
    mockApi([{ entries: [edit], hasMore: true }, { entries: [snapshot], hasMore: false }])
    const wrapper = await mountHistory(['ViewAuditLog'])
    await open(wrapper)
    const link = wrapper.find('a')
    expect(link.text()).toBe('Open in the Audit Log')
    expect(link.attributes('href')).toBe('/admin/audit-log?entityName=fact_account_progress&entityKey=42')

    await wrapper.findAll('button').find(b => b.text() === 'Show more').trigger('click')
    await flushPromises()
    expect(urls[1]).toBe('/api/history/account/42?page=2&pageSize=50')
    expect(wrapper.findAll('tbody tr')).toHaveLength(2)
    expect(wrapper.text()).not.toContain('Show more')
  })

  it('says when there is nothing, and when it cannot load', async () => {
    mockApi([{ entries: [], hasMore: false }])
    const empty = await mountHistory()
    await open(empty)
    expect(empty.text()).toContain('No changes recorded.')

    mockApi([])
    const failing = await mountHistory()
    await open(failing)
    expect(failing.find('[role="alert"]').text()).toContain('Request failed: 500')
  })
})
