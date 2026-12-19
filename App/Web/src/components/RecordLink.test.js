import { describe, it, expect, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import RecordLink from './RecordLink.vue'
import { useRightsStore } from '../stores/rights'

// D-424: a record's name links to its page only when the user may open that page.
const stub = { template: '<div />' }
function makeRouter() {
  return createRouter({ history: createMemoryHistory(), routes: [
    { path: '/', component: stub },
    { path: '/safes/:safeKey', name: 'safe-detail', component: stub },
    { path: '/targets/:targetKey', name: 'target-edit', component: stub },
    { path: '/admin/application-mapping/:applicationKey', name: 'admin-application-edit', component: stub }
  ] })
}
const render = (props) => mount(RecordLink, { props, global: { plugins: [makeRouter()] } })

describe('RecordLink.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('links when the user holds the page permission', () => {
    useRightsStore().permissionNames = ['ViewDashboard', 'ManageTargets', 'CurateApplicationMapping']
    expect(render({ kind: 'safe', recordKey: 7, label: 'APP-Pay' }).find('a').attributes('href')).toBe('/safes/7')
    expect(render({ kind: 'target', recordKey: 3, label: 'host1' }).find('a').attributes('href')).toBe('/targets/3')
    expect(render({ kind: 'application', recordKey: 2, label: 'Payroll' }).find('a').attributes('href')).toBe('/admin/application-mapping/2')
  })

  it('is plain text without the permission, without a key, or when the route is not there', () => {
    useRightsStore().permissionNames = ['ViewDashboard']
    const noRight = render({ kind: 'target', recordKey: 3, label: 'host1' })
    expect(noRight.find('a').exists()).toBe(false)
    expect(noRight.text()).toBe('host1')
    expect(render({ kind: 'safe', recordKey: null, label: 'APP-Pay' }).find('a').exists()).toBe(false)
    expect(render({ kind: 'exception', recordKey: 5, label: 'EX-5' }).find('a').exists()).toBe(false)
  })
})
