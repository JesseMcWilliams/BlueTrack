import { describe, it, expect, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createMemoryHistory } from 'vue-router'
import RecordPager from './RecordPager.vue'
import { useListStateStore } from '../stores/listState'

// D-425: Previous and Next through the rows the list last showed.
function render(recordKey) {
  const router = createRouter({ history: createMemoryHistory(), routes: [
    { path: '/', component: { template: '<div />' } },
    { path: '/safes/:safeKey', name: 'safe-detail', component: { template: '<div />' } }
  ] })
  return mount(RecordPager, { props: { list: 'safes', routeName: 'safe-detail', param: 'safeKey', recordKey }, global: { plugins: [router] } })
}

describe('RecordPager.vue', () => {
  beforeEach(() => setActivePinia(createPinia()))

  it('links the rows either side of this one, in the list\'s order, and says where it is', () => {
    useListStateStore().rememberOrder('safes', [7, 3, 9])
    const middle = render('3')
    expect(middle.find('a[rel="prev"]').attributes('href')).toBe('/safes/7')
    expect(middle.find('a[rel="next"]').attributes('href')).toBe('/safes/9')
    expect(middle.text()).toContain("2 of 3 on the list's page")

    const first = render(7)
    expect(first.find('a[rel="prev"]').exists()).toBe(false)
    expect(first.find('a[rel="next"]').attributes('href')).toBe('/safes/3')
  })

  it('shows nothing for a record the list did not show, or when the list has not been opened', () => {
    expect(render(7).find('nav').exists()).toBe(false)
    useListStateStore().rememberOrder('safes', [1, 2])
    expect(render(7).find('nav').exists()).toBe(false)
  })
})
