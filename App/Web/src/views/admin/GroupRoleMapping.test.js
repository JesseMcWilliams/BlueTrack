import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import GroupRoleMapping from './GroupRoleMapping.vue'

// D-107/Archive_Planning_Outstanding-Work-Survey-2026-09-16.md: this project had no existing Vitest
// coverage for GroupRoleMapping.vue -- mirrors RiskScoreBands.test.js's own
// globalThis.fetch mocking style, established for a page with no prior
// test file rather than an existing convention to extend.
function jsonResponse(body, ok = true, status = 200) {
  return {
    ok,
    status,
    headers: { get: () => null },
    json: () => Promise.resolve(body)
  }
}

function blobResponse(text, { ok = true, status = 200, fileName = 'Grant-db_backupstatus_reader-BUILTIN_Users.sql' } = {}) {
  return {
    ok,
    status,
    headers: { get: (name) => (name === 'Content-Disposition' ? `attachment; filename="${fileName}"` : null) },
    blob: () => Promise.resolve(new Blob([text], { type: 'text/plain' })),
    json: () => Promise.resolve(null)
  }
}

// D-204: the page loads the mappings and the mappable providers together.
const windowsProvider = { providerKey: 1, providerType: 'WindowsIntegrated', displayName: 'Windows Integrated', isEnabled: true, groupClaimType: null }
const samlProvider = { providerKey: 4, providerType: 'SAML', displayName: 'Authentik (SAML)', isEnabled: true, groupClaimType: 'http://schemas.xmlsoap.org/claims/Group' }

function queueLoad(mappings, providers = [windowsProvider]) {
  globalThis.fetch.mockResolvedValueOnce(jsonResponse(mappings))
  globalThis.fetch.mockResolvedValueOnce(jsonResponse(providers))
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/admin/group-role-mapping', name: 'admin-group-role-mapping', component: { template: '<div />' } },
      { path: '/admin/group-role-mapping/new', name: 'admin-group-role-mapping-create', component: { template: '<div />' } }
    ]
  })
}

describe('GroupRoleMapping.vue', () => {
  beforeEach(() => {
    globalThis.fetch = vi.fn()
    // jsdom implements neither of these -- stub so the download flow doesn't throw.
    globalThis.URL.createObjectURL = vi.fn(() => 'blob:mock')
    globalThis.URL.revokeObjectURL = vi.fn()
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {})
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  // D-179: Windows mappings show the resolved group name, with the stored
  // SID beneath; an unresolvable SID says so; other providers are unchanged.
  it('shows each Windows group by name with its SID, and says when a SID could not be resolved', async () => {
    queueLoad([
      { mappingKey: 1, providerKey: 1, providerType: 'WindowsIntegrated', providerDisplayName: 'Windows Integrated', identityGroupName: 'S-1-5-32-544', roleName: 'Admin', groupDisplayName: 'BUILTIN\\Administrators' },
      { mappingKey: 2, providerKey: 1, providerType: 'WindowsIntegrated', providerDisplayName: 'Windows Integrated', identityGroupName: 'S-1-5-21-1-2-3-4567', roleName: 'Viewer', groupDisplayName: null },
      { mappingKey: 3, providerKey: 3, providerType: 'OIDC', providerDisplayName: 'Authentik (OIDC)', identityGroupName: 'bluetrack-analysts', roleName: 'Analyst', groupDisplayName: null }
    ])

    const wrapper = mount(GroupRoleMapping, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const groupCells = wrapper.findAll('tbody tr').map(row => row.findAll('td')[1].text())
    expect(groupCells[0]).toContain('BUILTIN\\Administrators')
    expect(groupCells[0]).toContain('S-1-5-32-544')
    expect(groupCells[1]).toContain('S-1-5-21-1-2-3-4567')
    expect(groupCells[1]).toContain('(name could not be resolved)')
    expect(groupCells[2]).toBe('bluetrack-analysts')
    expect(wrapper.findAll('tbody tr')[2].findAll('td')[0].text()).toContain('Authentik (OIDC)')
  })

  it('does not show the script-generator button before a lookup succeeds', async () => {
    queueLoad([])

    const wrapper = mount(GroupRoleMapping, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(wrapper.findAll('button').some(b => b.text() === 'Generate db_backupstatus_reader Script')).toBe(false)
  })

  it('shows the script-generator button once a group is resolved', async () => {
    queueLoad([])
    const wrapper = mount(GroupRoleMapping, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    globalThis.fetch.mockResolvedValueOnce(jsonResponse({
      resolvedAccountName: 'BUILTIN\\Users',
      sid: 'S-1-5-32-545',
      currentRoleNames: [],
      currentPermissionNames: []
    }))
    await wrapper.get('input').setValue('BUILTIN\\Users')
    await wrapper.get('form').trigger('submit.prevent')
    await flushPromises()

    expect(wrapper.findAll('button').some(b => b.text() === 'Generate db_backupstatus_reader Script')).toBe(true)
  })

  it('clicking the script-generator button downloads the generated script', async () => {
    queueLoad([])
    const wrapper = mount(GroupRoleMapping, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    globalThis.fetch.mockResolvedValueOnce(jsonResponse({
      resolvedAccountName: 'BUILTIN\\Users',
      sid: 'S-1-5-32-545',
      currentRoleNames: [],
      currentPermissionNames: []
    }))
    await wrapper.get('input').setValue('BUILTIN\\Users')
    await wrapper.get('form').trigger('submit.prevent')
    await flushPromises()

    globalThis.fetch.mockResolvedValueOnce(blobResponse('ALTER ROLE db_backupstatus_reader ADD MEMBER [BUILTIN\\Users];'))
    const generateButton = wrapper.findAll('button').find(b => b.text() === 'Generate db_backupstatus_reader Script')
    await generateButton.trigger('click')
    await flushPromises()

    expect(globalThis.fetch).toHaveBeenCalledWith('/api/admin/group-role-mappings/generate-backupstatus-reader-script', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ groupName: 'BUILTIN\\Users' })
    })
    expect(globalThis.URL.createObjectURL).toHaveBeenCalled()
    expect(HTMLAnchorElement.prototype.click).toHaveBeenCalled()
  })

  it('shows an error if the group can no longer be resolved when generating the script', async () => {
    queueLoad([])
    const wrapper = mount(GroupRoleMapping, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    globalThis.fetch.mockResolvedValueOnce(jsonResponse({
      resolvedAccountName: 'BUILTIN\\Users',
      sid: 'S-1-5-32-545',
      currentRoleNames: [],
      currentPermissionNames: []
    }))
    await wrapper.get('input').setValue('BUILTIN\\Users')
    await wrapper.get('form').trigger('submit.prevent')
    await flushPromises()

    globalThis.fetch.mockResolvedValueOnce(jsonResponse(null, false, 404))
    const generateButton = wrapper.findAll('button').find(b => b.text() === 'Generate db_backupstatus_reader Script')
    await generateButton.trigger('click')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('Could not resolve')
  })

  // D-204: an OIDC/SAML group is looked up as the claim value, with no SQL script option.
  it('looks up a SAML group by its claim value and offers no script for it', async () => {
    queueLoad([], [windowsProvider, samlProvider])
    const wrapper = mount(GroupRoleMapping, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    await wrapper.findAll('option').find(o => o.text().includes('(SAML)')).setSelected()
    globalThis.fetch.mockResolvedValueOnce(jsonResponse({
      resolvedAccountName: 'BlueTrack-Admin', sid: 'BlueTrack-Admin', currentRoleNames: ['Admin'], currentPermissionNames: ['ViewDashboard']
    }))
    await wrapper.get('input').setValue('BlueTrack-Admin')
    await wrapper.get('form').trigger('submit.prevent')
    await flushPromises()

    expect(globalThis.fetch).toHaveBeenLastCalledWith('/api/admin/group-role-mappings/resolve-group', expect.objectContaining({
      body: JSON.stringify({ groupName: 'BlueTrack-Admin', providerKey: 4 })
    }))
    expect(wrapper.text()).toContain('Group claim value: BlueTrack-Admin')
    expect(wrapper.text()).toContain('Current role(s): Admin')
    expect(wrapper.findAll('button').some(b => b.text() === 'Generate db_backupstatus_reader Script')).toBe(false)
  })

  // D-422
  it('Edit changes only the role, from the role list, and shows why a save was refused', async () => {
    const mapping = { mappingKey: 9, providerKey: 4, providerType: 'SAML', providerDisplayName: 'Authentik (SAML)', identityGroupName: 'bt-analysts', roleName: 'Analyst' }
    queueLoad([mapping], [samlProvider])
    globalThis.fetch.mockResolvedValueOnce(jsonResponse([{ appRoleKey: 2, roleName: 'Analyst' }, { appRoleKey: 3, roleName: 'Approver' }]))
    globalThis.fetch.mockResolvedValueOnce(jsonResponse({ detail: "This group is already mapped to role 'Approver'." }, false, 409))
    const wrapper = mount(GroupRoleMapping, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    await wrapper.find('button[aria-label="Edit bt-analysts"]').trigger('click')
    await flushPromises()
    expect(globalThis.fetch).toHaveBeenCalledWith('/api/admin/group-role-mappings/roles')
    await wrapper.find('tbody select').setValue('Approver')
    await wrapper.findAll('tbody button').find(b => b.text() === 'Save').trigger('click')
    await flushPromises()

    const put = globalThis.fetch.mock.calls.find(([, init]) => init?.method === 'PUT')
    expect(put[0]).toBe('/api/admin/group-role-mappings/9')
    expect(JSON.parse(put[1].body)).toEqual({ roleName: 'Approver' })
    expect(wrapper.find('[role="alert"]').text()).toBe("This group is already mapped to role 'Approver'.")
    expect(wrapper.find('tbody select').exists()).toBe(true)   // still editing, so it can be fixed
  })
})
