import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import RoleEdit from './RoleEdit.vue'
import RolesAndPermissions from './RolesAndPermissions.vue'

// D-429: a role's "Data this role sees" choice.
function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

const catalog = [{ permissionKey: 1, permissionName: 'ViewDashboard', description: 'View the dashboard' }]
const roles = [
  { appRoleKey: 2, roleName: 'Viewer', description: null, notificationEmail: null, permissionNames: ['ViewDashboard'], seesAllData: false },
  { appRoleKey: 4, roleName: 'Approver', description: null, notificationEmail: null, permissionNames: ['ViewDashboard'], seesAllData: true }
]

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/admin/roles', name: 'admin-roles-permissions', component: { template: '<div />' } },
      { path: '/admin/roles/new', name: 'admin-role-create', component: { template: '<div />' } },
      { path: '/admin/roles/:appRoleKey', name: 'admin-role-edit', component: { template: '<div />' } }
    ]
  })
}

function respond(url, options) {
  if (options?.method === 'POST' || options?.method === 'PUT') return Promise.resolve({ ok: true, status: 204, json: () => Promise.resolve({}) })
  if (url === '/api/admin/permissions') return Promise.resolve(jsonResponse(catalog))
  return Promise.resolve(jsonResponse(roles))
}

async function mountEdit(props = {}) {
  const wrapper = mount(RoleEdit, { props, global: { plugins: [makeRouter()] } })
  await flushPromises()
  return wrapper
}

function sentBody() {
  const call = globalThis.fetch.mock.calls.find(([, options]) => options?.method === 'POST' || options?.method === 'PUT')
  return JSON.parse(call[1].body)
}

describe('RoleEdit.vue: data this role sees', () => {
  beforeEach(() => {
    globalThis.fetch = vi.fn(respond)
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('a new role sees only its users\' Safes unless All data is chosen', async () => {
    const wrapper = await mountEdit()
    expect(wrapper.find('[data-testid="role-sees-own-safes"]').element.checked).toBe(true)

    await wrapper.find('input:not([type])').setValue('Auditors')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sentBody().seesAllData).toBe(false)
  })

  it('choosing All data sends it', async () => {
    const wrapper = await mountEdit()
    await wrapper.find('input:not([type])').setValue('Auditors')
    await wrapper.find('[data-testid="role-sees-all"]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sentBody().seesAllData).toBe(true)
  })

  it('editing a role shows and keeps its setting', async () => {
    const wrapper = await mountEdit({ appRoleKey: 4 })
    expect(wrapper.find('[data-testid="role-sees-all"]').element.checked).toBe(true)

    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sentBody().seesAllData).toBe(true)
  })

  it('the Roles list says what data each role sees', async () => {
    const wrapper = mount(RolesAndPermissions, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const rows = wrapper.findAll('tbody tr').map(r => r.text())
    expect(rows[0]).toContain('Their Safes')
    expect(rows[1]).toContain('All data')
  })
})
