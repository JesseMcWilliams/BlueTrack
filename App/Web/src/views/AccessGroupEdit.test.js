import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import { createPinia, setActivePinia } from 'pinia'
import { formatDate } from '../utils/formatDate'
import AccessGroupEdit from './AccessGroupEdit.vue'
import { useFlashState } from '../composables/useFlash'

// D-124 Phase 4: Add/Edit moved off AccessGroups.vue's own inline form onto
// this routed page -- establishes coverage for the create-vs-edit-by-
// route-param branching, including the SOR Type/SOR Address fields that
// AccessGroups.test.js's own removed inline-form tests used to cover.
function jsonResponse(body, { ok = true, status = 200 } = {}) {
  return { ok, status, json: () => Promise.resolve(body) }
}

const sorTypes = [{ sorTypeKey: 1, sorTypeName: 'Domain' }]

const sampleGroup = {
  accessGroupKey: 3,
  groupName: 'Server Admins',
  groupIdentifier: 'CN=ServerAdmins',
  groupScope: 'Domain',
  foundOnTargetKey: null,
  foundOnTargetName: null,
  discoverySource: 'AD Discovery',
  sorTypeKey: 1,
  sorTypeName: 'Domain',
  sorAddress: 'company.com',
  baseRiskScore: 300,
  computedRiskScore: null,
  isRiskScoreStale: true,
  description: null,
  modifiedDate: null
}

function mockReferenceData() {
  globalThis.fetch = vi.fn((url) => {
    if (url === '/api/admin/targets') return Promise.resolve(jsonResponse([]))
    if (url === '/api/admin/access-groups/sor-types') return Promise.resolve(jsonResponse(sorTypes))
    if (url === `/api/admin/access-groups/${sampleGroup.accessGroupKey}`) return Promise.resolve(jsonResponse(sampleGroup))
    return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
  })
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/access-groups', name: 'access-groups', component: { template: '<div />' } },
      { path: '/access-groups/new', name: 'access-group-create', component: { template: '<div />' } },
      { path: '/access-groups/:accessGroupKey', name: 'access-group-edit', component: { template: '<div />' } }
    ]
  })
}

describe('AccessGroupEdit.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('create mode: shows an empty New Access Group form with SOR Type/SOR Address fields available', async () => {
    mockReferenceData()
    const wrapper = mount(AccessGroupEdit, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.text()).toContain('New Access Group')
    expect(wrapper.text()).toContain('SOR Type')
    expect(wrapper.text()).toContain('SOR Address')
  })

  it('edit mode: fetches the group by key and pre-fills SOR Type/SOR Address', async () => {
    mockReferenceData()
    const wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(globalThis.fetch).toHaveBeenCalledWith('/api/admin/access-groups/3')
    expect(wrapper.text()).toContain('Edit Access Group')
    const sorAddressInput = wrapper.findAll('input').find(i => i.element.value === 'company.com')
    expect(sorAddressInput).toBeTruthy()
  })

  // D-387.
  it('says which discovery OU found the group, and since when it no longer does', async () => {
    mockReferenceData()
    sampleGroup.adScopeDistinguishedName = 'OU=Admin Groups,DC=company,DC=com'
    try {
      let wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
      await flushPromises()
      expect(wrapper.text()).toContain('Found by AD discovery under OU=Admin Groups,DC=company,DC=com.')
      expect(wrapper.find('form').exists()).toBe(true)

      sampleGroup.adMissingSince = '2026-12-17T09:00:00Z'
      wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
      await flushPromises()
      expect(wrapper.find('.ad-missing').text()).toContain(`Not found in AD since ${formatDate('2026-12-17T09:00:00Z')}: the discovery OU OU=Admin Groups,DC=company,DC=com no longer finds this group.`)
    } finally {
      delete sampleGroup.adScopeDistinguishedName
      delete sampleGroup.adMissingSince
    }
  })

  it('create mode: POSTs the form and navigates back to the access-groups list on success', async () => {
    mockReferenceData()
    const router = makeRouter()
    const pushSpy = vi.spyOn(router, 'push')
    const wrapper = mount(AccessGroupEdit, { global: { plugins: [router] } })
    await flushPromises()

    globalThis.fetch.mockResolvedValueOnce(jsonResponse({ accessGroupKey: 9 }, { status: 201 }))
    await wrapper.get('input[required]').setValue('New Group')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const [url, options] = globalThis.fetch.mock.calls.at(-1)
    expect(url).toBe('/api/admin/access-groups')
    expect(options.method).toBe('POST')
    expect(pushSpy).toHaveBeenCalledWith({ name: 'access-groups', query: {} })
    expect(useFlashState().message).toBe('New Group saved.') // UI review theme 3: a saved line on the list
  })

  it('shows a save error and stays on the page when the save fails', async () => {
    mockReferenceData()
    const wrapper = mount(AccessGroupEdit, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    globalThis.fetch.mockResolvedValueOnce(jsonResponse(null, { ok: false, status: 500 }))
    await wrapper.get('input[required]').setValue('New Group')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('500')
    expect(wrapper.find('form').exists()).toBe(true)
  })

  // UI review W4-2: "Found On Target" was a dropdown of GET /api/admin/targets, which is the first page (50) of ~2,380
  // targets. It is now a search, and a group's current target shows by the name the API sends with it.
  const localGroup = { ...sampleGroup, groupScope: 'Local', foundOnTargetKey: 77, foundOnTargetName: 'server77' }
  const found = [
    { targetKey: 1234, targetName: 'server1234', targetTypeDisplayName: 'Server', identifiers: [{ identifierType: 'Hostname', identifierValue: 'server1234.company.com' }] },
    { targetKey: 1235, targetName: 'server1235', targetTypeDisplayName: 'Server', identifiers: [] }
  ]

  function mockLocal(group = localGroup) {
    globalThis.fetch = vi.fn((url, options) => {
      if (url === '/api/admin/access-groups/sor-types') return Promise.resolve(jsonResponse(sorTypes))
      if (url === `/api/admin/access-groups/${group.accessGroupKey}` && !options?.method) return Promise.resolve(jsonResponse({ ...group })) // a copy: the page edits the object it is given
      if (url === `/api/admin/access-groups/${group.accessGroupKey}` && options?.method === 'PUT') return Promise.resolve(jsonResponse(null, { status: 204 }))
      if (url.startsWith('/api/admin/targets/search?q=')) return Promise.resolve(jsonResponse(found))
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
  }

  it('does not load the targets list at all, and searches instead', async () => {
    vi.useFakeTimers()
    try {
      mockLocal()
      const wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
      await flushPromises()
      await wrapper.get('input[role="combobox"]').setValue('server12')
      vi.advanceTimersByTime(250)
      await flushPromises()

      expect(globalThis.fetch.mock.calls.some(([url]) => url === '/api/admin/targets')).toBe(false)
      expect(globalThis.fetch).toHaveBeenCalledWith('/api/admin/targets/search?q=server12')
      const options = wrapper.findAll('[role="option"]').map(o => o.text())
      expect(options[0]).toContain('server1234')
      expect(options[0]).toContain('Hostname: server1234.company.com')   // a target past the first 50 can be found by identifier
    } finally {
      vi.useRealTimers()
    }
  })

  it('shows the group\'s current target by name, and keeps it when saved untouched', async () => {
    mockLocal()
    const wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.get('input[role="combobox"]').element.value).toBe('server77')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const put = globalThis.fetch.mock.calls.find(([, options]) => options?.method === 'PUT')
    expect(JSON.parse(put[1].body).foundOnTargetKey).toBe(77)
  })

  it('saves the target chosen from the search', async () => {
    vi.useFakeTimers()
    try {
      mockLocal({ ...localGroup, foundOnTargetKey: null, foundOnTargetName: null })
      const wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
      await flushPromises()
      await wrapper.get('input[role="combobox"]').setValue('server12')
      vi.advanceTimersByTime(250)
      await flushPromises()
      await wrapper.findAll('[role="option"]').find(o => o.text().includes('server1235')).trigger('click')
      await flushPromises()

      await wrapper.get('form').trigger('submit')
      await flushPromises()

      const put = globalThis.fetch.mock.calls.find(([, options]) => options?.method === 'PUT')
      expect(JSON.parse(put[1].body).foundOnTargetKey).toBe(1235)
    } finally {
      vi.useRealTimers()
    }
  })

  it('clears the target when the box is emptied', async () => {
    vi.useFakeTimers()
    try {
      mockLocal()
      const wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
      await flushPromises()
      await wrapper.get('input[role="combobox"]').setValue('')
      vi.advanceTimersByTime(250)
      await flushPromises()

      await wrapper.get('form').trigger('submit')
      await flushPromises()

      const put = globalThis.fetch.mock.calls.find(([, options]) => options?.method === 'PUT')
      expect(JSON.parse(put[1].body).foundOnTargetKey).toBeNull()
    } finally {
      vi.useRealTimers()
    }
  })

  it('only offers the search for a Local group', async () => {
    mockReferenceData()
    const wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.find('input[role="combobox"]').exists()).toBe(false)   // sampleGroup is a Domain group
  })

  it('says so when the search fails', async () => {
    vi.useFakeTimers()
    try {
      mockLocal()
      const wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [makeRouter()] } })
      await flushPromises()
      globalThis.fetch.mockImplementation((url) => Promise.resolve(jsonResponse(null, { ok: false, status: 500 })))
      await wrapper.get('input[role="combobox"]').setValue('server12')
      vi.advanceTimersByTime(250)
      await flushPromises()

      expect(wrapper.text()).toContain('Target search failed: 500')
    } finally {
      vi.useRealTimers()
    }
  })

  // D-425
  it('edit mode: lists the group\'s targets, tracked accounts and discovered AD accounts, linking each it can', async () => {
    const { useRightsStore } = await import('../stores/rights')
    useRightsStore().permissionNames = ['ViewDashboard', 'ManageTargets', 'ManageAccessGroups']
    mockReferenceData()
    const base = globalThis.fetch
    globalThis.fetch = vi.fn((url) => url === '/api/admin/access-groups/3/relations'
      ? Promise.resolve(jsonResponse({
        limit: 200,
        targets: [{ targetKey: 9, targetName: 'host1', targetTypeName: 'Server' }], targetTotal: 1,
        accounts: [{ accountKey: 41, accountName: 'svc_pay', userName: 'svc_pay', address: 'host1', safeKey: 7, safeName: 'APP-Pay' }], accountTotal: 250,
        discoveredAccounts: [{ discoveredAccountKey: 1, domainName: 'CORP', samAccountName: 'jdoe', displayName: 'Jane Doe', resolvedAccountKey: null }], discoveredAccountTotal: 1
      }))
      : base(url))
    const router = createRouter({ history: createMemoryHistory(), routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/access-groups', name: 'access-groups', component: { template: '<div />' } },
      { path: '/targets/:targetKey', name: 'target-edit', component: { template: '<div />' } },
      { path: '/accounts/:accountKey', name: 'account-progress-detail', component: { template: '<div />' } },
      { path: '/safes/:safeKey', name: 'safe-detail', component: { template: '<div />' } }
    ] })
    const wrapper = mount(AccessGroupEdit, { props: { accessGroupKey: 3 }, global: { plugins: [router] } })
    await flushPromises()

    expect(wrapper.text()).toContain('Targets (1)')
    expect(wrapper.find('a[href="/targets/9"]').text()).toBe('host1')
    expect(wrapper.text()).toContain('Tracked accounts (250)')
    expect(wrapper.find('a[href="/accounts/41"]').text()).toBe('svc_pay')
    expect(wrapper.find('a[href="/safes/7"]').text()).toBe('APP-Pay')
    expect(wrapper.text()).toContain('Showing the first 1 of 250.')
    expect(wrapper.text()).toContain('CORP\\jdoe (Jane Doe)')
  })
})
