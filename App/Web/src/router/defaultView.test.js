import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import router from './index'
import { useRightsStore } from '../stores/rights'
import { useListStateStore } from '../stores/listState'

// D-440: a list opened from elsewhere with an empty address opens with the user's default view.
const views = {
  views: [{ savedViewKey: 4, list: 'safes', name: 'Failing', query: { policy: ['Failed'], sort: ['safeName:asc'] }, isMine: true, canEdit: true }],
  defaultViewKey: 4
}

describe('the default saved view', () => {
  beforeEach(async () => {
    setActivePinia(createPinia())
    const rights = useRightsStore()
    rights.loaded = true
    rights.authenticated = true
    rights.permissionNames = ['ViewDashboard']
    globalThis.fetch = vi.fn(url => Promise.resolve({
      ok: true, status: 200, json: () => Promise.resolve(url.startsWith('/api/saved-views?list=safes') ? views : { views: [], defaultViewKey: null })
    }))
    await router.push('/')
  })
  afterEach(() => vi.restoreAllMocks())

  it('applies to a list opened with nothing in its address', async () => {
    await router.push('/safes')
    expect(router.currentRoute.value.name).toBe('safes')
    expect(router.currentRoute.value.query).toEqual({ policy: 'Failed', sort: 'safeName:asc' })
  })

  it('leaves an address that has its own filters, and a list last left with no filters', async () => {
    await router.push('/safes?search=web')
    expect(router.currentRoute.value.query).toEqual({ search: 'web' })

    await router.push('/')
    useListStateStore().remember('safes', {})
    await router.push('/safes')
    expect(router.currentRoute.value.query).toEqual({})
  })

  it('isn\'t applied again when the list clears its own filters', async () => {
    await router.push('/safes')
    await router.replace({ name: 'safes', query: {} })
    expect(router.currentRoute.value.query).toEqual({})
  })
})
