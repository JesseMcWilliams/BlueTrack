import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import ApiKeyCreate from './ApiKeyCreate.vue'
import { formatDate } from '../../utils/formatDate'

// D-243: New API Key. The key is shown once, after the create.
function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/admin/api-keys', name: 'admin-api-keys', component: { template: '<div />' } }
    ]
  })
}

const options = {
  roles: [
    { appRoleKey: 4, roleName: 'Viewer', permissionNames: ['EditAccountProgress', 'ViewDashboard'] },
    { appRoleKey: 3, roleName: 'Auditor', permissionNames: ['ViewAuditLog', 'ViewDashboard'] }
  ],
  permissions: [
    { permissionName: 'EditAccountProgress', description: 'Edit account progress', defaultForNewKey: false },
    { permissionName: 'ViewAuditLog', description: 'View the audit log', defaultForNewKey: true },
    { permissionName: 'ViewDashboard', description: 'View the dashboard', defaultForNewKey: true }
  ],
  defaultLifetimeDays: 90,
  maxLifetimeDays: 365
}

async function mountPage(createResponse = jsonResponse({ apiKeyKey: 9, apiKey: 'bt_SECRETSECRETSECRET', keyPrefix: 'bt_SECRETSE', expiresAt: '2027-01-15T21:59:02Z' }, true, 201), optionsBody = options) {
  const router = makeRouter()
  router.push('/')
  await router.isReady()
  globalThis.fetch = vi.fn((url, init) => Promise.resolve(init?.method === 'POST' ? createResponse : jsonResponse(optionsBody)))
  const wrapper = mount(ApiKeyCreate, { global: { plugins: [router] } })
  await flushPromises()
  return { wrapper, router }
}

describe('ApiKeyCreate.vue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('offers the roles it was given (no Admin) and the default lifetime', async () => {
    const { wrapper } = await mountPage()

    expect(wrapper.get('h2').text()).toBe('New API Key')
    expect(wrapper.findAll('option').map(o => o.text())).toEqual(['Viewer', 'Auditor'])
    expect(wrapper.get('input[type="number"]').element.value).toBe('90')
    expect(wrapper.get('input[type="number"]').attributes('max')).toBe('365')
  })

  it('creates the key, then shows it once with a copy button', async () => {
    const { wrapper } = await mountPage()

    await wrapper.get('input[maxlength="100"]').setValue('Nightly sync')
    await wrapper.findAll('option')[1].setSelected()
    await wrapper.get('input[type="number"]').setValue('30')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const post = globalThis.fetch.mock.calls.find(([, init]) => init?.method === 'POST')
    expect(post[0]).toBe('/api/admin/api-keys')
    expect(JSON.parse(post[1].body)).toEqual({ displayName: 'Nightly sync', appRoleKey: 3, lifetimeDays: 30, ownerEmail: null, rateLimitPerMinute: null, permissions: ['ViewAuditLog', 'ViewDashboard'] })
    expect(wrapper.get('input.api-key-value').element.value).toBe('bt_SECRETSECRETSECRET')
    expect(wrapper.text()).toContain('shown only once')
    expect(wrapper.text()).toContain(`It expires on ${formatDate('2027-01-15')}.`)
    expect(wrapper.find('form').exists()).toBe(false)
  })

  it('sends the owner email and the key\'s own request limit when they are filled in', async () => {
    const { wrapper } = await mountPage()

    await wrapper.get('input[maxlength="100"]').setValue('Nightly sync')
    await wrapper.get('input[type="email"]').setValue('owner@example.com')
    await wrapper.findAll('input[type="number"]')[1].setValue('50')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const post = globalThis.fetch.mock.calls.find(([, init]) => init?.method === 'POST')
    expect(JSON.parse(post[1].body)).toMatchObject({ ownerEmail: 'owner@example.com', rateLimitPerMinute: 50 })
  })

  it('copies the key to the clipboard', async () => {
    const writeText = vi.fn().mockResolvedValue(undefined)
    Object.defineProperty(globalThis.navigator, 'clipboard', { value: { writeText }, configurable: true })
    const { wrapper } = await mountPage()
    await wrapper.get('input[maxlength="100"]').setValue('x')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Copy').trigger('click')
    await flushPromises()

    expect(writeText).toHaveBeenCalledWith('bt_SECRETSECRETSECRET')
    expect(wrapper.text()).toContain('Copied.')
  })

  it('Done goes back to the list', async () => {
    const { wrapper, router } = await mountPage()
    await wrapper.get('input[maxlength="100"]').setValue('x')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Done').trigger('click')
    await flushPromises()

    expect(router.currentRoute.value.name).toBe('admin-api-keys')
  })

  // D-428: a key's own permissions, read-only to start with.
  it('starts with the role\'s view permissions only, and sends what is ticked', async () => {
    const { wrapper } = await mountPage()
    const boxes = () => wrapper.findAll('[data-testid="api-key-permissions"] input[type="checkbox"]')

    expect(boxes().map(b => b.element.value)).toEqual(['EditAccountProgress', 'ViewDashboard'])
    expect(boxes().map(b => b.element.checked)).toEqual([false, true])

    await boxes()[0].setValue(true)
    await wrapper.get('input[maxlength="100"]').setValue('Progress sync')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const post = globalThis.fetch.mock.calls.find(([, init]) => init?.method === 'POST')
    expect(JSON.parse(post[1].body).permissions).toEqual(['EditAccountProgress', 'ViewDashboard'])
  })

  it('creates nothing with no permission ticked', async () => {
    const { wrapper } = await mountPage()
    await wrapper.findAll('[data-testid="api-key-permissions"] input[type="checkbox"]')[1].setValue(false)
    await wrapper.get('input[maxlength="100"]').setValue('x')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(wrapper.text()).toContain('Choose at least one permission for the key.')
    expect(globalThis.fetch.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false)
  })

  it('starts on the first role that can give a key a permission', async () => {
    const { wrapper } = await mountPage(undefined, { ...options, roles: [{ appRoleKey: 9, roleName: 'Empty', permissionNames: [] }, ...options.roles] })
    expect(wrapper.get('select').element.value).toBe('4')
  })

  it('All of the role and Read-only set the ticks', async () => {
    const { wrapper } = await mountPage()
    const buttons = wrapper.findAll('[data-testid="api-key-permissions"] button')
    const checked = () => wrapper.findAll('[data-testid="api-key-permissions"] input[type="checkbox"]').map(b => b.element.checked)

    await buttons.find(b => b.text() === 'All of the role').trigger('click')
    expect(checked()).toEqual([true, true])
    await buttons.find(b => b.text() === 'Read-only').trigger('click')
    expect(checked()).toEqual([false, true])
  })

  it('shows why a create was refused and keeps the form', async () => {
    const { wrapper } = await mountPage(jsonResponse({ error: "There is already an API key named 'x'." }, false, 409))
    await wrapper.get('input[maxlength="100"]').setValue('x')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(wrapper.get('[role="alert"]').text()).toContain('already an API key')
    expect(wrapper.find('form').exists()).toBe(true)
  })
})
