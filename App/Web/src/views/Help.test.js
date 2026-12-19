import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import Help from './Help.vue'
import { useRightsStore } from '../stores/rights'

// D-415: Help, with the real User_Docs/ bundled as the app bundles them.
function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/help/:doc?', name: 'help', component: Help, props: true }]
  })
}

async function open(path, permissionNames = ['ViewDashboard']) {
  useRightsStore().$patch({ loaded: true, authenticated: true, permissionNames })
  const router = makeRouter()
  router.push(path)
  await router.isReady()
  const wrapper = mount({ template: '<router-view />' }, { global: { plugins: [router] } })
  await flushPromises()
  return { wrapper, router }
}

describe('Help.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    Element.prototype.scrollIntoView = vi.fn()
  })

  it('opens on Getting Started, and lists the administration documents only for someone who may open Admin', async () => {
    const { wrapper } = await open('/help')
    expect(wrapper.find('.help-content h1').exists()).toBe(true)
    expect(wrapper.find('.help-docs a[aria-current="page"]').attributes('href')).toBe('/help/User_GettingStarted')
    expect(wrapper.findAll('.help-docs h2').map(h => h.text())).toEqual(['Using BlueTrack'])

    const admin = await open('/help', ['ManageApplicationConfiguration'])
    expect(admin.wrapper.findAll('.help-docs h2').map(h => h.text())).toEqual(['Using BlueTrack', 'Administering BlueTrack'])
  })

  it('does not show an administration document to someone who may not open Admin', async () => {
    const { wrapper } = await open('/help/Admin_Configuration')
    expect(wrapper.find('[role="alert"]').text()).toBe("There's no such help page.")
  })

  it('searches, keeps the search in the address, and opens a result at its section', async () => {
    vi.useFakeTimers()
    try {
      const { wrapper, router } = await open('/help/User_Guide')
      await wrapper.find('input[name="q"]').setValue('segregation duties')
      expect(wrapper.find('.help-content').exists()).toBe(false)
      const links = wrapper.findAll('.help-results li a')
      expect(links.length).toBeGreaterThan(0)
      expect(wrapper.find('.help-results mark').exists()).toBe(true)
      vi.advanceTimersByTime(400)
      await flushPromises()
      expect(router.currentRoute.value.query.q).toBe('segregation duties')

      expect(links[0].attributes('href')).toMatch(/^\/help\/\w+#[\w-]+$/)
      await links[0].trigger('click')
      vi.advanceTimersByTime(400)
      await flushPromises()
      expect(wrapper.find('.help-content').exists()).toBe(true)
      expect(router.currentRoute.value.hash).toMatch(/^#[\w-]+$/)
      expect(router.currentRoute.value.query.q).toBeUndefined()
    } finally {
      vi.useRealTimers()
    }
  })

  it('says when nothing matches', async () => {
    const { wrapper } = await open('/help?q=zzqqxxnothing')
    expect(wrapper.find('.help-results [role="status"]').text()).toContain('Nothing in the help has all of those words')
  })
})
