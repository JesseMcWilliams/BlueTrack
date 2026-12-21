import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import NotificationRecipientCreate from './NotificationRecipientCreate.vue'

// D-431: a recipient can be limited to chosen Applications' emails.
function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

const choices = [
  { applicationKey: 1, applicationCode: 'PAY', applicationName: 'Payroll' },
  { applicationKey: 2, applicationCode: null, applicationName: 'Web Shop' }
]
const recipients = [
  { recipientKey: 7, email: 'pay@example.com', displayName: 'Payroll team', isActive: true, applicationKeys: [1], applicationNames: ['Payroll'] },
  { recipientKey: 8, email: 'all@example.com', displayName: null, isActive: false, applicationKeys: [], applicationNames: [] }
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

function respond(url, options) {
  if (options?.method === 'POST' || options?.method === 'PUT') return Promise.resolve({ ok: true, status: 201, json: () => Promise.resolve({}) })
  if (url === '/api/admin/notifications/recipients/application-choices') return Promise.resolve(jsonResponse(choices))
  return Promise.resolve(jsonResponse(recipients))
}

async function mountPage(props = {}) {
  const wrapper = mount(NotificationRecipientCreate, { props, global: { plugins: [makeRouter()] } })
  await flushPromises()
  return wrapper
}

function sent() {
  const call = globalThis.fetch.mock.calls.find(([, options]) => options?.method === 'POST' || options?.method === 'PUT')
  return { url: call[0], method: call[1].method, body: JSON.parse(call[1].body) }
}

describe('NotificationRecipientCreate.vue', () => {
  beforeEach(() => {
    globalThis.fetch = vi.fn(respond)
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('a new recipient gets every email by default', async () => {
    const wrapper = await mountPage()
    expect(wrapper.find('[data-testid="recipient-every-email"]').element.checked).toBe(true)
    expect(wrapper.find('[data-testid="recipient-applications"]').exists()).toBe(false)

    await wrapper.find('input[type="email"]').setValue('new@example.com')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const request = sent()
    expect(request.method).toBe('POST')
    expect(request.body).toMatchObject({ email: 'new@example.com', applicationKeys: [] })
  })

  it('limits a new recipient to the chosen Applications', async () => {
    const wrapper = await mountPage()
    await wrapper.find('input[type="email"]').setValue('shop@example.com')
    await wrapper.find('[data-testid="recipient-only-applications"]').setValue(true)
    const select = wrapper.find('[data-testid="recipient-applications"]')
    expect(select.findAll('option').map(o => o.text())).toEqual(['Payroll (PAY)', 'Web Shop'])
    select.findAll('option')[1].element.selected = true
    await select.trigger('change')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sent().body.applicationKeys).toEqual([2])
  })

  it('will not save a limited recipient with no Application chosen', async () => {
    const wrapper = await mountPage()
    await wrapper.find('input[type="email"]').setValue('shop@example.com')
    await wrapper.find('[data-testid="recipient-only-applications"]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').exists()).toBe(true)
    expect(globalThis.fetch.mock.calls.some(([, options]) => options?.method === 'POST')).toBe(false)
  })

  it('edits a limited recipient and can widen it to every email', async () => {
    const wrapper = await mountPage({ recipientKey: '7' })
    expect(wrapper.find('input[type="email"]').element.value).toBe('pay@example.com')
    expect(wrapper.find('[data-testid="recipient-only-applications"]').element.checked).toBe(true)
    const options = wrapper.findAll('[data-testid="recipient-applications"] option')
    expect(options[0].element.selected).toBe(true)
    expect(options[1].element.selected).toBe(false)

    await wrapper.find('[data-testid="recipient-every-email"]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const request = sent()
    expect(request.method).toBe('PUT')
    expect(request.url).toBe('/api/admin/notifications/recipients/7')
    expect(request.body).toMatchObject({ email: 'pay@example.com', isActive: true, applicationKeys: [] })
  })

  it('says so when the recipient is not found', async () => {
    const wrapper = await mountPage({ recipientKey: '99' })
    expect(wrapper.find('[role="alert"]').text()).toContain('Recipient not found')
  })
})
