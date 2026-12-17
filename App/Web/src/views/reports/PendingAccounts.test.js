import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import PendingAccounts from './PendingAccounts.vue'
import { useRightsStore } from '../../stores/rights'

// D-391: CyberArk's Pending Accounts list: when it was read, filters, the BlueTrack account each one is, and tracking.
function jsonResponse(body, { total = null, filtered = total } = {}) {
  return {
    ok: true,
    status: 200,
    headers: { get: (name) => (name === 'X-Total-Count' ? (total === null ? null : String(total)) : name === 'X-Filtered-Count' ? (filtered === null ? null : String(filtered)) : null) },
    json: () => Promise.resolve(body)
  }
}

const SUMMARY = { readAt: '2026-12-17T09:30:00', accountCount: 2, trackedCount: 1, platformTypes: ['Windows Domain', 'Windows Server Local'], isOn: true }
const ROWS = [
  {
    pendingAccountKey: 1, userName: 'adm.john', address: 'Company.com', platformType: 'Windows Domain', accountType: 'Domain', isPrivileged: true,
    privilegedCriteria: 'Domain Admins', isEnabled: true, osGroups: 'Administrators', userDisplayName: 'John Smith (Admin)',
    organizationalUnit: 'OU=Admins,DC=Company,DC=com', lastLogonAt: null, passwordLastSetAt: '2026-10-21T23:28:41', passwordNeverExpires: true,
    discoveredAt: '2026-10-15T08:00:00', dependencyCount: 0, trackedAccountKey: 7, trackedAccountName: 'adm.john@Company.com',
    trackedSource: 'CyberArk Pending Accounts', trackedBy: 'Jesse'
  },
  {
    pendingAccountKey: 2, userName: 'administrator', address: 'srv01.company.com', platformType: 'Windows Server Local', isPrivileged: false,
    isEnabled: false, osGroups: null, dependencyCount: 3, trackedAccountKey: null
  }
]

const router = () => createRouter({ history: createMemoryHistory(), routes: [{ path: '/', component: { template: '<div />' } }, { path: '/accounts/:accountKey', name: 'account-progress-detail', component: { template: '<div />' } }] })
const listCalls = () => globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/reports/pending-accounts?'))

function respond({ summary = SUMMARY, rows = ROWS, track = null } = {}) {
  globalThis.fetch = vi.fn((url, init) => {
    if (url === '/api/reports/pending-accounts/summary') return Promise.resolve(jsonResponse(summary))
    if (url === '/api/reports/pending-accounts/track') return Promise.resolve(track ?? jsonResponse({ tracked: JSON.parse(init.body).pendingAccountKeys.length, linked: 0 }))
    return Promise.resolve(jsonResponse(rows, { total: rows.length }))
  })
}

describe('PendingAccounts.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('says when the list was read, and lists each account with the BlueTrack account it is', async () => {
    respond()
    const wrapper = mount(PendingAccounts, { global: { plugins: [router()] } })
    await flushPromises()

    expect(wrapper.find('.read-at').text()).toContain('2 accounts, 1 in BlueTrack')
    expect(wrapper.find('.not-on').exists()).toBe(false)
    const rows = wrapper.findAll('tbody tr')
    expect(rows).toHaveLength(2)
    expect(rows[0].text()).toContain('John Smith (Admin)')
    expect(rows[0].text()).toContain('Domain Admins')
    expect(rows[0].text()).toContain('never expires')
    expect(rows[0].find('.in-bluetrack a').attributes('href')).toBe('/accounts/7')
    expect(rows[0].find('.in-bluetrack').text()).toContain('tracked by Jesse')
    expect(rows[1].find('.in-bluetrack').text()).toBe('No')
  })

  it('says when the pull is not set to read the list', async () => {
    respond({ summary: { readAt: null, accountCount: 0, trackedCount: 0, platformTypes: [], isOn: false }, rows: [] })
    const wrapper = mount(PendingAccounts, { global: { plugins: [router()] } })
    await flushPromises()

    expect(wrapper.find('.not-on').text()).toContain('Read the Pending Accounts list')
    expect(wrapper.find('.read-at').exists()).toBe(false)
    expect(wrapper.text()).toContain('No pending accounts have been read.')
  })

  it('filters by platform type, privileged, enabled and tracked, and sorts by a heading', async () => {
    respond()
    const wrapper = mount(PendingAccounts, { global: { plugins: [router()] } })
    await flushPromises()

    const selects = wrapper.findAll('select')
    expect(selects[0].findAll('option').map(o => o.element.value)).toEqual(['', 'Windows Domain', 'Windows Server Local'])
    await selects[0].setValue('Windows Domain')
    await selects[1].setValue('true')
    await selects[2].setValue('false')
    await selects[3].setValue('false')
    await flushPromises()
    let query = new URLSearchParams(listCalls().at(-1).split('?')[1])
    expect([query.get('platformType'), query.get('privileged'), query.get('enabled'), query.get('tracked')]).toEqual(['Windows Domain', 'true', 'false', 'false'])

    await wrapper.findAll('th button').find(b => b.text().startsWith('Discovered')).trigger('click')
    await flushPromises()
    query = new URLSearchParams(listCalls().at(-1).split('?')[1])
    expect(query.get('sort')).toBe('DiscoveredAt:desc')
  })

  it('tracks the chosen untracked accounts, for someone who may', async () => {
    respond()
    useRightsStore().permissionNames = ['ManageDiscoveredAccounts']
    const wrapper = mount(PendingAccounts, { global: { plugins: [router()] } })
    await flushPromises()

    const boxes = wrapper.findAll('tbody input[type="checkbox"]')
    expect(boxes).toHaveLength(1)   // the tracked one has no box
    await boxes[0].setValue(true)
    await wrapper.findAll('button').find(b => b.text().startsWith('Track in BlueTrack')).trigger('click')
    await flushPromises()

    const post = globalThis.fetch.mock.calls.find(([url]) => url === '/api/reports/pending-accounts/track')
    expect(JSON.parse(post[1].body)).toEqual({ pendingAccountKeys: [2] })
    expect(wrapper.text()).toContain('1 account is now tracked in BlueTrack.')
  })

  it('says when an account tracked is already in CyberArk', async () => {
    respond({ track: jsonResponse({ tracked: 1, linked: 1 }) })
    useRightsStore().permissionNames = ['ManageDiscoveredAccounts']
    const wrapper = mount(PendingAccounts, { global: { plugins: [router()] } })
    await flushPromises()

    await wrapper.findAll('tbody input[type="checkbox"]')[0].setValue(true)
    await wrapper.findAll('button').find(b => b.text().startsWith('Track in BlueTrack')).trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('1 of them is already in CyberArk, so it was linked and moved to Onboarded.')
  })

  it('offers no tracking without ManageDiscoveredAccounts', async () => {
    respond()
    const wrapper = mount(PendingAccounts, { global: { plugins: [router()] } })
    await flushPromises()
    expect(wrapper.findAll('table input[type="checkbox"]')).toHaveLength(0)
    expect(wrapper.text()).not.toContain('Track in BlueTrack')
  })
})
