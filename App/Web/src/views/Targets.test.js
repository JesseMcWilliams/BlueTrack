import { describe, it, expect, beforeEach, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import Targets from './Targets.vue'
import ReportExportButtons from '../components/ReportExportButtons.vue'

// D-128/D-129: Delete now awaits the shared confirmDelete(...) dialog
// (mounted separately in App.vue, not present in this isolated mount) --
// mocked here so this file's own tests stay focused on Targets.vue's
// delete-wiring/message content, not the shared dialog's own UI.
vi.mock('../composables/useConfirmDialog', () => ({
  confirmDelete: vi.fn().mockResolvedValue(true)
}))
import { confirmDelete } from '../composables/useConfirmDialog'

// D-121: this page had zero filter/sort/count UI before this work -- these
// tests establish coverage for the new filter dropdowns and the shared
// "Showing N of M total" count summary (FilterCountSummary + useTotalCount),
// following RiskScoreBands.test.js's own globalThis.fetch mocking style
// (the freshest Vitest component-test precedent in this project at the
// time this page was moved out of admin/ and given filter UI for the
// first time).
//
// D-124 Phase 3: also carries X-Filtered-Count (defaults to totalCount when
// not given separately, matching the common case of an unfiltered load).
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

const sampleTarget = {
  targetKey: 1,
  targetTypeKey: 1,
  targetTypeCode: 'Server',
  targetTypeDisplayName: 'Server',
  targetName: 'web01',
  applicationKey: null,
  applicationName: null,
  riskScore: 500,
  description: null,
  discoverySource: 'Manual',
  modifiedDate: null,
  identifiers: [{ identifierType: 'Hostname', identifierValue: 'web01.example.com' }]
}

// D-124 Phase 2: web.dim_target_type is now a real dimension table fetched
// from the API (replacing the old hardcoded TARGET_TYPES array) -- includes
// the corrected "LDAP Directory" display name and the new "Active Directory"
// entry, distinct from the generic "LDAP Directory".
const targetTypes = [
  { targetTypeKey: 1, typeCode: 'Server', displayName: 'Server' },
  { targetTypeKey: 5, typeCode: 'LdapDirectory', displayName: 'LDAP Directory' },
  { targetTypeKey: 6, typeCode: 'ActiveDirectory', displayName: 'Active Directory' }
]

// Mounting triggers: 1) GET /api/applications and GET /api/admin/targets/target-types,
// then 2) load()'s Promise.all([GET /api/admin/targets, GET /api/admin/targets/identifier-types]).
function mockInitialLoad({ targets = [sampleTarget], totalCount = targets.length, filteredCount = totalCount } = {}) {
  globalThis.fetch = vi.fn((url) => {
    if (url === '/api/applications') return Promise.resolve(jsonResponse([{ applicationKey: 1, applicationCode: 'APP1', applicationName: 'App One' }]))
    if (url === '/api/admin/targets/target-types') return Promise.resolve(jsonResponse(targetTypes))
    if (url.startsWith('/api/admin/targets/identifier-types')) return Promise.resolve(jsonResponse([{ identifierType: 'Hostname', matchPriority: 30, requiresReview: false }]))
    if (url.startsWith('/api/admin/targets')) return Promise.resolve(jsonResponse(targets, { totalCount, filteredCount }))
    return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
  })
}

// D-124 Phase 4: Targets.vue now links "+ New Target"/each row's "Edit" to
// TargetEdit.vue's routes instead of toggling an inline form -- needs a
// real router installed so <router-link> resolves, same pattern
// RiskExceptionsList.test.js already established.
function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/targets', name: 'targets', component: { template: '<div />' } },
      { path: '/targets/new', name: 'target-create', component: { template: '<div />' } },
      { path: '/targets/:targetKey', name: 'target-edit', component: { template: '<div />' } },
      { path: '/targets/bulk-import', name: 'targets-bulk-import', component: { template: '<div />' } }
    ]
  })
}

describe('Targets.vue', () => {
  beforeEach(() => {
    // D-124 Phase 3: Targets.vue now reads the shared, server-persisted
    // pageSize store (src/stores/pageSize.js) for pagination -- needs an
    // active Pinia instance, unlike before this phase when the page used
    // no Pinia store at all.
    setActivePinia(createPinia())
    // vi.restoreAllMocks() below clears confirmDelete's mocked resolved
    // value after the first test that uses it -- re-establish it fresh
    // before every test (see the identical note in RiskScoreBands.test.js).
    confirmDelete.mockResolvedValue(true)
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('loads and renders the target inventory', async () => {
    mockInitialLoad()

    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.text()).toContain('web01')
    expect(wrapper.text()).toContain('Hostname=web01.example.com')
    // D-420: the list exports, with its filters (none set here).
    expect(wrapper.findComponent(ReportExportButtons).props('path')).toBe('/api/admin/targets/export')
    expect(Object.values(wrapper.findComponent(ReportExportButtons).props('params')).filter(v => v !== undefined)).toEqual([])
  })

  it('shows the "Showing N of M matching (of total)" count summary once both headers are known', async () => {
    mockInitialLoad({ targets: [sampleTarget], totalCount: 100, filteredCount: 42 })

    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.text()).toContain('Showing 1–1 of 42 matching (100 total)')
  })

  it('does not show the count summary before the first load resolves its headers', async () => {
    globalThis.fetch = vi.fn(() => new Promise(() => {})) // never resolves
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })

    expect(wrapper.find('.filter-count-summary').exists()).toBe(false)
  })

  // D-124 Phase 3: pagination.
  it('sends page/pageSize query params on load, defaulting pageSize to 50', async () => {
    mockInitialLoad({ targets: [] })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const targetsCalls = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/admin/targets?'))
    expect(targetsCalls.some(u => u.includes('page=1') && u.includes('pageSize=50'))).toBe(true)
  })

  it('shows no pager on a single-page result (D-330)', async () => {
    mockInitialLoad({ targets: [sampleTarget], totalCount: 1, filteredCount: 1 })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.find('.pager').exists()).toBe(false)
    expect(wrapper.text()).not.toContain('Page 1 of 1')
  })

  it('disables Prev on the first of several pages', async () => {
    mockInitialLoad({ targets: [sampleTarget], totalCount: 120, filteredCount: 120 })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const [prevButton, nextButton] = wrapper.findAll('.pager button')
    expect(prevButton.attributes('disabled')).toBeDefined()
    expect(nextButton.attributes('disabled')).toBeUndefined()
  })

  it('clicking Next advances to page 2 and re-fetches with page=2', async () => {
    mockInitialLoad({ targets: [sampleTarget], totalCount: 120, filteredCount: 120 })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const nextButton = wrapper.findAll('.pager button').find(b => b.text().includes('Next'))
    await nextButton.trigger('click')
    await flushPromises()

    const targetsCalls = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/admin/targets?'))
    expect(targetsCalls.some(u => u.includes('page=2'))).toBe(true)
    expect(wrapper.text()).toContain('Page 2 of')
  })

  it('changing the page size resets to page 1, persists the preference, and re-fetches with the new pageSize', async () => {
    mockInitialLoad({ targets: [sampleTarget], totalCount: 120, filteredCount: 120 })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    // Advance to page 2 first, so the reset-to-1 behavior is actually exercised.
    const nextButton = wrapper.findAll('.pager button').find(b => b.text().includes('Next'))
    await nextButton.trigger('click')
    await flushPromises()

    const pageSizeSelect = wrapper.find('.pager select')
    await pageSizeSelect.setValue('100')
    await flushPromises()

    expect(globalThis.fetch).toHaveBeenCalledWith('/api/me/preferences/PageSize', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ value: '100' })
    })
    const targetsCalls = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/admin/targets?'))
    expect(targetsCalls.at(-1)).toContain('page=1')
    expect(targetsCalls.at(-1)).toContain('pageSize=100')
  })

  it('sends the Type filter as a targetTypeKey query param', async () => {
    mockInitialLoad({ targets: [] })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    await wrapper.get('select').setValue('1') // Server's targetTypeKey in the mocked catalog
    await flushPromises()

    const targetsCalls = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/admin/targets?'))
    expect(targetsCalls.some(u => u.includes('targetTypeKey=1'))).toBe(true)
  })

  // D-383: a text filter on the name or any identifier, sent after a pause in typing (the API test covers select-all).
  it('sends the trimmed search box as search after a pause, from page 1, and puts it in the address', async () => {
    mockInitialLoad({ targets: [] })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    await wrapper.get('input[type="search"]').setValue('  web01.example  ')
    await new Promise(resolve => setTimeout(resolve, 450))
    await flushPromises()

    const targetsCalls = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/admin/targets?'))
    expect(targetsCalls.at(-1)).toContain('search=web01.example')
    expect(targetsCalls.at(-1)).toContain('page=1')
    expect(wrapper.vm.$router.currentRoute.value.query.search).toBe('web01.example')
  })

  it('renders the Type dropdown options using DisplayName, not the raw code', async () => {
    mockInitialLoad({ targets: [] })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const typeSelect = wrapper.get('select')
    const optionTexts = typeSelect.findAll('option').map(o => o.text())

    expect(optionTexts).toContain('LDAP Directory')
    expect(optionTexts).toContain('Active Directory')
    expect(optionTexts).not.toContain('LdapDirectory')
    expect(optionTexts).not.toContain('ActiveDirectory')
  })

  // D-124 Phase 4: Add/Edit moved off this page's own inline form onto
  // TargetEdit.vue's routed pages. D-125: "+ New Target" is now a real
  // <button> (this app's button styling is scoped to the button element
  // itself, not a reusable class -- a styled <a> wouldn't actually look
  // like one), navigating imperatively via router.push rather than a
  // router-link, so this asserts on the router's resulting location
  // instead of an href.
  it('"+ New Target" button navigates to the target-create route', async () => {
    mockInitialLoad({ targets: [] })
    const router = makeRouter()
    const wrapper = mount(Targets, { global: { plugins: [router] } })
    await flushPromises()

    const button = wrapper.findAll('button').find(b => b.text() === '+ New Target')
    await button.trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.name).toBe('target-create')
  })

  // D-125: clicking the Name is the edit action -- there's no separate
  // "Edit" link/button in the row anymore.
  it('links each row\'s Name to the target-edit route with that row\'s key', async () => {
    mockInitialLoad()
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const link = wrapper.findAll('a').find(a => a.text() === sampleTarget.targetName)
    expect(link.attributes('href')).toBe(`/targets/${sampleTarget.targetKey}`)
  })

  // D-124 Phase 5: the 2 inline "Bulk Import" sections moved off this page
  // onto TargetsBulkImport.test.js -- coverage here is limited to the
  // "Bulk Actions" button itself (D-125: a real <button>, see the note above).
  it('"Bulk Actions" button navigates to the targets-bulk-import route', async () => {
    mockInitialLoad({ targets: [] })
    const router = makeRouter()
    const wrapper = mount(Targets, { global: { plugins: [router] } })
    await flushPromises()

    const button = wrapper.findAll('button').find(b => b.text() === 'Bulk Actions')
    await button.trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.name).toBe('targets-bulk-import')
  })

  // D-129: the confirmation names the specific record and shows a
  // structured Name/Scope/Address/Source summary -- Scope is the Target
  // Type (no literal "Scope" field on Target), Address is the first
  // identifier's value (a Target can have several; just the first is shown).
  it('confirms delete with a Name/Scope/Address/Source summary before sending the DELETE request', async () => {
    mockInitialLoad()
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const deleteButton = wrapper.findAll('button').find(b => b.text() === 'Delete')
    await deleteButton.trigger('click')
    await flushPromises()

    expect(confirmDelete).toHaveBeenCalledWith({
      title: 'Delete Target',
      details: [
        `Name: ${sampleTarget.targetName}`,
        `Scope: ${sampleTarget.targetTypeDisplayName}`,
        `Address: ${sampleTarget.identifiers[0].identifierValue}`,
        `Source: ${sampleTarget.discoverySource}`
      ],
      warning: 'This cannot be undone.'
    })
    expect(globalThis.fetch).toHaveBeenCalledWith(`/api/admin/targets/${sampleTarget.targetKey}`, { method: 'DELETE' })
  })

  // D-229: linked targets are hidden unless shown, and a shown one links to its primary.
  it('sends linked=Show only when "Linked targets: Show" is chosen, and the keys URL follows it', async () => {
    mockInitialLoad({ targets: [] })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const firstCall = globalThis.fetch.mock.calls.map(c => c[0]).find(u => u.startsWith('/api/admin/targets?'))
    expect(firstCall).not.toContain('linked=')

    const linkedSelect = wrapper.findAll('select').find(s => s.element.closest('label').textContent.includes('Linked targets:'))
    expect(linkedSelect.findAll('option').map(o => o.text())).toEqual(['Hide', 'Show'])
    await linkedSelect.setValue('Show')
    await flushPromises()

    const targetsCalls = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/admin/targets?'))
    expect(targetsCalls.at(-1)).toContain('linked=Show')
  })

  it('marks a linked target with a Linked badge to its primary', async () => {
    mockInitialLoad({ targets: [{ ...sampleTarget, targetKey: 2, targetName: 'db01', linkedToTargetKey: 1, linkedToTargetName: 'web01' }] })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const badge = wrapper.get('a.linked-badge')
    expect(badge.text()).toBe('Linked: to target web01')
    expect(badge.attributes('href')).toBe('/targets/1')
    expect(badge.attributes('title')).toBe('Linked to target web01')
  })

  // D-407: each target's accounts, opening them on Accounts.
  it('shows each target\'s account count, linking to its accounts on Accounts', async () => {
    mockInitialLoad({ targets: [{ ...sampleTarget, accountCount: 1234 }, { ...sampleTarget, targetKey: 2, targetName: 'web02', accountCount: 0 }] })
    const router = makeRouter()
    router.addRoute({ path: '/accounts', name: 'account-progress-list', component: { template: '<div />' } })
    const wrapper = mount(Targets, { global: { plugins: [router] } })
    await flushPromises()

    const headers = wrapper.findAll('thead th').map(th => th.text())
    const col = headers.findIndex(h => h.startsWith('Accounts'))
    expect(col).toBeGreaterThan(-1)
    const [first, second] = wrapper.findAll('tbody tr').map(tr => tr.findAll('td'))
    const link = first[col].get('a')
    expect(link.attributes('href')).toBe('/accounts?target=1')
    expect(link.text()).toBe('1,234')
    expect(link.attributes('aria-label')).toBe('1,234 accounts on web01')
    expect(second[col].find('a').exists()).toBe(false)
    expect(second[col].text()).toBe('0')
  })

  // D-408: the domain, marked when it is read from the FQDN; bulk edit can set it.
  it('shows each target\'s domain, marking one read from the FQDN', async () => {
    mockInitialLoad({ targets: [{ ...sampleTarget, domainName: 'corp.local', domain: 'corp.local' }, { ...sampleTarget, targetKey: 2, domainName: null, domain: 'example.com' }, { ...sampleTarget, targetKey: 3, domainName: null, domain: null }] })
    const wrapper = mount(Targets, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const headers = wrapper.findAll('thead th').map(th => th.text())
    const col = headers.findIndex(h => h.startsWith('Domain'))
    expect(col).toBeGreaterThan(-1)
    const cells = wrapper.findAll('tbody tr').map(tr => tr.findAll('td')[col].text())
    expect(cells.map(c => c.replace(/\s+/g, ' '))).toEqual(['corp.local', 'example.com(FQDN)', ''])
    expect(wrapper.findAll('.domain-derived').map(m => m.attributes('title'))).toEqual(['Read from the FQDN identifier'])
  })

  // D-409: tags, a column and a filter (from the tags in use) that goes into the request, Select all and the address.
  it('shows each target\'s tags, and filters by one from the tags in use', async () => {
    globalThis.fetch = vi.fn((url) => {
      if (url === '/api/admin/targets/tags') return Promise.resolve(jsonResponse([{ tagName: 'DC', targetCount: 1, accessGroupCount: 0 }, { tagName: 'ESX', targetCount: 2, accessGroupCount: 1 }]))
      if (url === '/api/applications') return Promise.resolve(jsonResponse([]))
      if (url === '/api/admin/targets/target-types') return Promise.resolve(jsonResponse(targetTypes))
      if (url.startsWith('/api/admin/targets/identifier-types')) return Promise.resolve(jsonResponse([]))
      if (url.startsWith('/api/admin/targets')) return Promise.resolve(jsonResponse([{ ...sampleTarget, tags: ['DC', 'Prod'] }], { totalCount: 1 }))
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
    const router = makeRouter()
    await router.push('/targets')
    const wrapper = mount(Targets, { global: { plugins: [router] } })
    await flushPromises()

    const headers = wrapper.findAll('thead th').map(th => th.text())
    expect(wrapper.findAll('tbody tr')[0].findAll('td')[headers.indexOf('Tags')].text()).toBe('DC, Prod')
    const select = wrapper.findAll('select').find(s => s.findAll('option').some(o => o.text() === 'ESX'))
    expect(select.findAll('option').map(o => o.text())).toEqual(['All', 'DC', 'ESX'])

    await select.setValue('ESX')
    await flushPromises()
    const lastList = globalThis.fetch.mock.calls.map(c => c[0]).filter(u => u.startsWith('/api/admin/targets?')).at(-1)
    expect(new URLSearchParams(lastList.split('?')[1]).get('tag')).toBe('ESX')
    expect(router.currentRoute.value.query.tag).toBe('ESX')
  })
})
