import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import SavedViews from './SavedViews.vue'
import { useRightsStore } from '../stores/rights'

vi.mock('../composables/useConfirmDialog', () => ({ confirmDelete: vi.fn(() => Promise.resolve(true)) }))

// D-440: choosing, saving, sharing, deleting and defaulting a list's saved views.
const failing = { savedViewKey: 4, list: 'safes', name: 'Failing', query: { policy: ['Failed'] }, columns: null, isShared: false, ownerName: 'Me', isMine: true, canEdit: true }
const team = { savedViewKey: 9, list: 'safes', name: 'Team', query: { source: ['CyberArk'], sort: ['safeName:desc'] }, columns: null, isShared: true, ownerName: 'Pat', isMine: false, canEdit: false }

let calls
function mockApi(defaultViewKey = null) {
  calls = []
  globalThis.fetch = vi.fn((url, options = {}) => {
    calls.push({ url, method: options.method ?? 'GET', body: options.body ? JSON.parse(options.body) : null })
    if (options.method === 'POST') return Promise.resolve({ ok: true, status: 201, json: () => Promise.resolve({ ...failing, savedViewKey: 12, name: 'New' }) })
    if (options.method) return Promise.resolve({ ok: true, status: 204, json: () => Promise.resolve(null) })
    return Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve({ views: [failing, team], defaultViewKey }) })
  })
}

async function mountAt(path, permissions = [], props = {}) {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/safes', name: 'safes', component: { template: '<div />' } }] })
  await router.push(path)
  useRightsStore().permissionNames = permissions
  const wrapper = mount(SavedViews, { props: { list: 'safes', ...props }, global: { plugins: [router] } })
  await flushPromises()
  return { wrapper, router }
}

const button = (wrapper, text) => wrapper.findAll('button').find(b => b.text() === text)

describe('SavedViews.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))
  afterEach(() => vi.restoreAllMocks())

  it('shows the view the address matches, and choosing another puts its filters in the address', async () => {
    mockApi(9)
    const { wrapper, router } = await mountAt('/safes?policy=Failed&page=3')
    const select = wrapper.find('select')
    expect(select.element.value).toBe('4')
    expect(wrapper.text()).toContain('Team (shared by Pat) (opens by default)')

    await select.setValue('9')
    await flushPromises()
    expect(router.currentRoute.value.query).toEqual({ source: 'CyberArk', sort: 'safeName:desc' })
    // Someone else's shared view: no Save changes, Share or Delete.
    expect(button(wrapper, 'Save changes to view')).toBeUndefined()
    expect(button(wrapper, 'Delete')).toBeUndefined()
  })

  it('saves the current filters as a new view, shared only with ShareViews', async () => {
    mockApi()
    const { wrapper } = await mountAt('/safes?search=web&page=2')
    await button(wrapper, 'Save as new view...').trigger('click')
    expect(wrapper.find('input[type="checkbox"]').exists()).toBe(false)

    await wrapper.find('form input[type="text"]').setValue(' Web safes ')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.find(c => c.method === 'POST').body).toEqual({ list: 'safes', name: 'Web safes', query: { search: ['web'] }, columns: null, isShared: false })
    expect(wrapper.text()).toContain('Saved view "Web safes".')
  })

  it('lets a ShareViews holder share a new view', async () => {
    mockApi()
    const { wrapper } = await mountAt('/safes?search=web', ['ShareViews'])
    await button(wrapper, 'Save as new view...').trigger('click')
    await wrapper.find('form input[type="text"]').setValue('Web')
    await wrapper.find('input[type="checkbox"]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.find(c => c.method === 'POST').body.isShared).toBe(true)
  })

  it('saves changed filters into the chosen view, makes it the default, and deletes it', async () => {
    mockApi()
    const { wrapper, router } = await mountAt('/safes?policy=Failed')
    expect(button(wrapper, 'Save changes to view').attributes('disabled')).toBeDefined()

    await router.replace({ query: { policy: 'Failed', source: 'Vault' } })
    await flushPromises()
    expect(wrapper.find('select').element.value).toBe('4')   // still the chosen view, now changed
    await button(wrapper, 'Save changes to view').trigger('click')
    await flushPromises()
    expect(calls.find(c => c.method === 'PUT').body).toMatchObject({ name: 'Failing', query: { policy: ['Failed'], source: ['Vault'] }, isShared: false })

    await button(wrapper, 'Open the list with this view').trigger('click')
    await flushPromises()
    expect(calls.filter(c => c.method === 'PUT').at(-1)).toMatchObject({ url: '/api/saved-views/default', body: { list: 'safes', savedViewKey: 4 } })

    await button(wrapper, 'Delete').trigger('click')
    await flushPromises()
    expect(calls.find(c => c.method === 'DELETE').url).toBe('/api/saved-views/4')
  })

  // D-441
  it('saves the columns shown with a view, and choosing a view with columns asks the page to show them', async () => {
    mockApi()
    const { wrapper } = await mountAt('/safes?search=web', [], { columns: ['safeName', 'accountCount'] })
    await button(wrapper, 'Save as new view...').trigger('click')
    await wrapper.find('form input[type="text"]').setValue('Narrow')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.find(c => c.method === 'POST').body.columns).toEqual(['safeName', 'accountCount'])

    team.columns = ['safeName', 'source']
    try {
      await wrapper.vm.$nextTick()
      await wrapper.find('select').setValue('9')
      expect(wrapper.emitted('apply-columns')).toEqual([[['safeName', 'source']]])
    } finally {
      team.columns = null
    }
  })
})
