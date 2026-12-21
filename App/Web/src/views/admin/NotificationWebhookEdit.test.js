import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import NotificationWebhookEdit from './NotificationWebhookEdit.vue'

// D-432: a notification webhook; its URL is a stored credential's password, never typed here.
function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

const credentials = [{ credentialKey: 3, credentialName: 'Teams hook URL' }, { credentialKey: 4, credentialName: 'Slack hook URL' }]
const types = [
  { notificationTypeName: 'BackupFailed', isEnabled: true },
  { notificationTypeName: 'RemediationOverdue', isEnabled: false }
]
const webhooks = [
  { webhookKey: 9, displayName: 'PAM channel', format: 'Slack', credentialKey: 4, credentialName: 'Slack hook URL', isActive: true, notificationTypeNames: ['BackupFailed'] }
]

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/admin/notifications', name: 'admin-notifications', component: { template: '<div />' } }
    ]
  })
}

let canListCredentials
function respond(url, options) {
  if (options?.method === 'POST' || options?.method === 'PUT') return Promise.resolve({ ok: true, status: 201, json: () => Promise.resolve({}) })
  if (url === '/api/admin/credentials') return Promise.resolve(canListCredentials ? jsonResponse(credentials) : jsonResponse({}, false, 403))
  if (url === '/api/admin/notifications/types') return Promise.resolve(jsonResponse(types))
  return Promise.resolve(jsonResponse(webhooks))
}

async function mountPage(props = {}) {
  const wrapper = mount(NotificationWebhookEdit, { props, global: { plugins: [makeRouter()] } })
  await flushPromises()
  return wrapper
}

function sent() {
  const call = globalThis.fetch.mock.calls.find(([, options]) => options?.method === 'POST' || options?.method === 'PUT')
  return { url: call[0], method: call[1].method, body: JSON.parse(call[1].body) }
}

describe('NotificationWebhookEdit.vue', () => {
  beforeEach(() => {
    canListCredentials = true
    globalThis.fetch = vi.fn(respond)
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('adds a Teams webhook with its credential and types', async () => {
    const wrapper = await mountPage()
    expect(wrapper.find('[data-testid="webhook-format"]').element.value).toBe('Teams')
    expect(wrapper.find('input[type="url"]').exists()).toBe(false)   // The URL is never typed here.
    expect(wrapper.text()).toContain('(off: turn it on under Notification Types)')

    await wrapper.find('[data-testid="webhook-name"]').setValue('PAM team')
    await wrapper.findAll('[data-testid="webhook-credential"] option')[1].setSelected()
    await wrapper.find('[data-testid="webhook-types"] input[value="BackupFailed"]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const request = sent()
    expect(request.method).toBe('POST')
    expect(request.body).toEqual({ displayName: 'PAM team', format: 'Teams', credentialKey: 3, isActive: true, notificationTypeNames: ['BackupFailed'] })
  })

  it('will not save without a credential', async () => {
    const wrapper = await mountPage()
    await wrapper.find('[data-testid="webhook-name"]').setValue('PAM team')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('Choose the credential')
    expect(globalThis.fetch.mock.calls.some(([, options]) => options?.method === 'POST')).toBe(false)
  })

  it('edits a webhook, and without ManageCredentials keeps its credential', async () => {
    canListCredentials = false
    const wrapper = await mountPage({ webhookKey: '9' })
    expect(wrapper.find('[data-testid="webhook-credential"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="webhook-credential-locked"]').text()).toContain('Slack hook URL')

    await wrapper.find('[data-testid="webhook-types"] input[value="RemediationOverdue"]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const request = sent()
    expect(request.method).toBe('PUT')
    expect(request.url).toBe('/api/admin/notifications/webhooks/9')
    expect(request.body).toMatchObject({ format: 'Slack', credentialKey: 4, notificationTypeNames: ['BackupFailed', 'RemediationOverdue'] })
  })

  it('says so when the webhook is not found', async () => {
    const wrapper = await mountPage({ webhookKey: '99' })
    expect(wrapper.find('[role="alert"]').text()).toContain('Webhook not found')
  })
})
