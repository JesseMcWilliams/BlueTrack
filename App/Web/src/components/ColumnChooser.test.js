import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ColumnChooser from './ColumnChooser.vue'
import { useListColumns } from '../composables/useListColumns'
import { useListColumnsStore } from '../stores/listColumns'

// D-441: show, hide and order a list's columns; the first always shows first; Show every column resets.
const all = [
  { key: 'safeName', labelKey: 'pages.safesList.colSafe', sortable: true },
  { key: 'source', labelKey: 'pages.safesList.colSource', sortable: true },
  { key: 'accountCount', labelKey: 'pages.safesList.colAccounts', sortable: true },
  { key: 'memberCount', labelKey: 'pages.safesList.colMembers', sortable: true }
]

describe('ColumnChooser.vue', () => {
  let columns
  beforeEach(() => {
    setActivePinia(createPinia())
    globalThis.fetch = vi.fn(() => Promise.resolve({ ok: true, status: 204 }))
    columns = useListColumns('safes', all)
  })
  afterEach(() => vi.restoreAllMocks())

  it('hides a column, moves one, keeps the choice as a preference, and resets', async () => {
    const wrapper = mount(ColumnChooser, { props: { columns } })
    expect(wrapper.find('input[type="checkbox"]').exists()).toBe(false)   // closed: nothing but the summary
    wrapper.find('details').element.open = true
    await wrapper.find('details').trigger('toggle')
    expect(columns.visible.value).toEqual(['safeName', 'source', 'accountCount', 'memberCount'])
    expect(wrapper.findAll('input[type="checkbox"]')[0].attributes('disabled')).toBeDefined()

    await wrapper.findAll('input[type="checkbox"]')[1].trigger('change')   // hide Source
    expect(columns.visible.value).toEqual(['safeName', 'accountCount', 'memberCount'])
    const [url, options] = globalThis.fetch.mock.calls.at(-1)
    expect(url).toBe('/api/me/preferences/Columns.safes')
    expect(JSON.parse(JSON.parse(options.body).value)).toEqual(['safeName', 'accountCount', 'memberCount'])

    await wrapper.find('button[aria-label="Move Members down"]').exists()
    await wrapper.find('button[aria-label="Move Members up"]').trigger('click')
    expect(columns.visible.value).toEqual(['safeName', 'memberCount', 'accountCount'])

    await wrapper.findAll('button').find(b => b.text() === 'Show every column').trigger('click')
    expect(columns.visible.value).toEqual(['safeName', 'source', 'accountCount', 'memberCount'])
    expect(globalThis.fetch.mock.calls.at(-1)).toEqual(['/api/me/preferences/Columns.safes', { method: 'DELETE' }])
  })

  it('reads the choice from /api/me, dropping columns the list no longer has, with the first column first', () => {
    useListColumnsStore().loadFromServer({ 'Columns.safes': JSON.stringify(['memberCount', 'gone', 'safeName']), PageSize: '50' })
    expect(columns.visible.value).toEqual(['safeName', 'memberCount'])
  })
})
