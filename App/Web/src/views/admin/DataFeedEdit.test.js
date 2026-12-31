import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import DataFeedEdit from './DataFeedEdit.vue'
import { useFlashState } from '../../composables/useFlash'

// D-212 (Data Sources phase 4a): an account inventory feed names the source
// system its accounts come from, and a new source system can be added here.

function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/admin/data-sources', name: 'admin-data-sources', component: { template: '<div />' } }
    ]
  })
}

const options = {
  sourceSystems: [{ sourceSystemKey: 11, sourceSystemCode: 'CMDB', sourceSystemName: 'CMDB' }],
  feedTypes: [
    { value: 'SafeAssignments', label: 'Safe → application assignments', usesMappingProfile: false, usesSourceSystem: false, mappingProfiles: [] },
    { value: 'AccountInventory', label: 'Account inventory', usesMappingProfile: false, usesSourceSystem: true, mappingProfiles: [] }
  ]
}

function routeFetch(handlers) {
  globalThis.fetch = vi.fn((url, init) => {
    const key = `${init?.method ?? 'GET'} ${url}`
    const handler = handlers[key]
    if (!handler) throw new Error(`Unexpected fetch: ${key}`)
    return Promise.resolve(typeof handler === 'function' ? handler(init) : handler)
  })
}

async function mountNew() {
  const router = makeRouter()
  await router.push('/')
  const wrapper = mount(DataFeedEdit, { global: { plugins: [router] } })
  await flushPromises()
  return { wrapper, router }
}

describe('DataFeedEdit.vue source system (D-212)', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('shows the source system only for an account inventory feed, and clears it when the type changes', async () => {
    routeFetch({ 'GET /api/admin/data-feeds/options': jsonResponse(options) })
    const { wrapper } = await mountNew()
    const importSelect = wrapper.findAll('select')[0]

    await importSelect.setValue('SafeAssignments')
    expect(wrapper.text()).not.toContain('Source system:')

    await importSelect.setValue('AccountInventory')
    expect(wrapper.text()).toContain('Source system:')
    expect(wrapper.text()).toContain('UserName and Address (required)')
    await wrapper.findAll('select')[1].setValue(11)

    await importSelect.setValue('SafeAssignments')
    await importSelect.trigger('change')
    expect(wrapper.text()).not.toContain('Source system:')
  })

  it('shows Skip group rows only for an account inventory feed, and saves it (D-237)', async () => {
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse(options),
      'POST /api/admin/data-feeds': jsonResponse({ dataFeedKey: 7 }, true, 201)
    })
    const { wrapper } = await mountNew()
    const importSelect = wrapper.findAll('select')[0]

    await importSelect.setValue('SafeAssignments')
    expect(wrapper.text()).not.toContain('Skip group rows')

    await importSelect.setValue('AccountInventory')
    expect(wrapper.text()).toContain('Skip group rows')
    await wrapper.find('input[type=checkbox]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const saveCall = globalThis.fetch.mock.calls.find(([url, init]) => url === '/api/admin/data-feeds' && init?.method === 'POST')
    expect(JSON.parse(saveCall[1].body)).toMatchObject({ feedType: 'AccountInventory', skipGroupRows: true })
  })

  it('adds a new source system, selects it, and saves the feed with it', async () => {
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse(options),
      'POST /api/admin/data-feeds/source-systems': jsonResponse({ sourceSystemKey: 12, sourceSystemCode: 'LINUX', sourceSystemName: 'Linux servers' }, true, 201),
      'POST /api/admin/data-feeds': jsonResponse({ dataFeedKey: 5 }, true, 201)
    })
    const { wrapper, router } = await mountNew()
    await wrapper.findAll('select')[0].setValue('AccountInventory')

    await wrapper.findAll('button').find(b => b.text() === '+ New source system').trigger('click')
    await wrapper.find('input[placeholder="Linux servers (CMDB)"]').setValue('Linux servers')
    await wrapper.find('input[placeholder="LINUX_CMDB"]').setValue('LINUX')
    await wrapper.findAll('button').find(b => b.text() === 'Add source system').trigger('click')
    await flushPromises()

    const addCall = globalThis.fetch.mock.calls.find(([url]) => url === '/api/admin/data-feeds/source-systems')
    expect(JSON.parse(addCall[1].body)).toEqual({ sourceSystemCode: 'LINUX', sourceSystemName: 'Linux servers' })
    expect(wrapper.findAll('select')[1].element.value).toBe('12')

    await wrapper.find('form').trigger('submit')
    await flushPromises()
    const saveCall = globalThis.fetch.mock.calls.find(([url, init]) => url === '/api/admin/data-feeds' && init?.method === 'POST')
    expect(JSON.parse(saveCall[1].body)).toMatchObject({ feedType: 'AccountInventory', sourceSystemKey: 12 })
    expect(router.currentRoute.value.name).toBe('admin-data-sources')
    expect(useFlashState().message).toBe('Saved.') // no name typed in this test, so the plain line (UI review theme 3)
  })

  it('shows why a new source system was refused', async () => {
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse(options),
      'POST /api/admin/data-feeds/source-systems': jsonResponse({ detail: "A source system with code 'CMDB' or name 'CMDB' already exists." }, false, 409)
    })
    const { wrapper } = await mountNew()
    await wrapper.findAll('select')[0].setValue('AccountInventory')
    await wrapper.findAll('button').find(b => b.text() === '+ New source system').trigger('click')
    await wrapper.findAll('button').find(b => b.text() === 'Add source system').trigger('click')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('already exists')
  })

  // UI review W9-2: these inputs sit inside the feed's form, so Enter used to save the whole feed and leave the page
  // instead of adding the source system.
  it('Enter in the new source system boxes adds the source system, and does not save the feed', async () => {
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse(options),
      'POST /api/admin/data-feeds/source-systems': jsonResponse({ sourceSystemKey: 12, sourceSystemCode: 'LINUX', sourceSystemName: 'Linux servers' }, true, 201)
    })
    const { wrapper, router } = await mountNew()
    await wrapper.findAll('select')[0].setValue('AccountInventory')
    await wrapper.findAll('button').find(b => b.text() === '+ New source system').trigger('click')
    await wrapper.find('input[placeholder="Linux servers (CMDB)"]').setValue('Linux servers')
    await wrapper.find('input[placeholder="LINUX_CMDB"]').setValue('LINUX')

    await wrapper.find('input[placeholder="LINUX_CMDB"]').trigger('keydown', { key: 'Enter' })
    await flushPromises()

    expect(globalThis.fetch.mock.calls.some(([url, init]) => url === '/api/admin/data-feeds/source-systems' && init?.method === 'POST')).toBe(true)
    expect(globalThis.fetch.mock.calls.some(([url, init]) => url === '/api/admin/data-feeds' && init?.method === 'POST')).toBe(false)
    expect(router.currentRoute.value.name).toBe('home')   // still on the feed page
    expect(wrapper.findAll('select')[1].element.value).toBe('12')
  })

  it('Enter in the name box does the same', async () => {
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse(options),
      'POST /api/admin/data-feeds/source-systems': jsonResponse({ detail: 'Both a code and a name are needed.' }, false, 400)
    })
    const { wrapper } = await mountNew()
    await wrapper.findAll('select')[0].setValue('AccountInventory')
    await wrapper.findAll('button').find(b => b.text() === '+ New source system').trigger('click')

    await wrapper.find('input[placeholder="Linux servers (CMDB)"]').trigger('keydown', { key: 'Enter' })
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('Both a code and a name are needed.')
    expect(globalThis.fetch.mock.calls.some(([url, init]) => url === '/api/admin/data-feeds' && init?.method === 'POST')).toBe(false)
  })
})

// D-435: a feed's own run times and days.
describe('DataFeedEdit.vue schedule (D-435)', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  const scheduleOptions = {
    ...options,
    schedule: { defaultRunTime: '04:00', businessHoursStart: '07:00', businessHoursEnd: '18:00', businessDays: 'Mon,Tue,Wed,Thu,Fri' }
  }

  const savedFeed = {
    dataFeedKey: 7, displayName: 'Safes', feedType: 'SafeAssignments', folderPath: 'D:\\Feeds', fileNamePattern: '*.csv',
    importMappingProfileKey: null, isEnabled: true, displayOrder: 1, sourceSystemKey: null, skipGroupRows: false,
    scheduleTimes: '04:00,13:30', scheduleDays: 'Mon,Wed'
  }

  async function mountEdit() {
    const router = makeRouter()
    await router.push('/')
    const wrapper = mount(DataFeedEdit, { props: { dataFeedKey: 7 }, global: { plugins: [router] } })
    await flushPromises()
    return wrapper
  }

  function savedBody() {
    const call = globalThis.fetch.mock.calls.find(([url, init]) => url.startsWith('/api/admin/data-feeds') && (init?.method === 'POST' || init?.method === 'PUT'))
    return JSON.parse(call[1].body)
  }

  it('a new feed uses the default time every day, and saves no schedule of its own', async () => {
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse(scheduleOptions),
      'POST /api/admin/data-feeds': jsonResponse({ dataFeedKey: 8 }, true, 201)
    })
    const { wrapper } = await mountNew()
    expect(wrapper.text()).toContain('At the default time (04:00, set on Global Application Configuration)')
    expect(wrapper.find('input[value="default"]').element.checked).toBe(true)
    expect(wrapper.findAll('.feed-schedule-days input:checked')).toHaveLength(7)
    expect(wrapper.text()).not.toContain('inside business hours')   // 04:00 isn't

    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(savedBody()).toMatchObject({ scheduleTimes: null, scheduleDays: null })
  })

  it('loads a feed\'s own times and days, warns of a time in business hours, and saves changes', async () => {
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse(scheduleOptions),
      'GET /api/admin/data-feeds/7': jsonResponse(savedFeed),
      'GET /api/admin/data-feeds/7/runs': jsonResponse([]),
      'PUT /api/admin/data-feeds/7': jsonResponse(null, true, 204)
    })
    const wrapper = await mountEdit()
    expect(wrapper.find('input[value="own"]').element.checked).toBe(true)
    const timeInputs = wrapper.findAll('input[type=time]')
    expect(timeInputs.map(i => i.element.value)).toEqual(['04:00', '13:30'])
    expect(wrapper.findAll('.feed-schedule-days input:checked').map(i => i.element.value)).toEqual(['Mon', 'Wed'])
    expect(wrapper.text()).toContain('13:30 is inside business hours (07:00 to 18:00)')

    // Remove 13:30, add 22:15, tick Friday.
    await wrapper.findAll('button').filter(b => b.text() === 'Remove')[1].trigger('click')
    await wrapper.findAll('button').find(b => b.text() === '+ Add time').trigger('click')
    await wrapper.findAll('input[type=time]')[1].setValue('22:15')
    await wrapper.find('.feed-schedule-days input[value="Fri"]').setValue(true)
    expect(wrapper.text()).not.toContain('inside business hours')

    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(savedBody()).toMatchObject({ scheduleTimes: '04:00,22:15', scheduleDays: 'Mon,Wed,Fri' })
  })

  it('removing the last time goes back to the default; no day ticked is shown, and the API is asked anyway', async () => {
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse(scheduleOptions),
      'GET /api/admin/data-feeds/7': jsonResponse({ ...savedFeed, scheduleTimes: '13:30' }),
      'GET /api/admin/data-feeds/7/runs': jsonResponse([]),
      'PUT /api/admin/data-feeds/7': jsonResponse({ detail: 'Choose at least one day for the feed to run.' }, false, 400)
    })
    const wrapper = await mountEdit()
    await wrapper.findAll('button').find(b => b.text() === 'Remove').trigger('click')
    expect(wrapper.find('input[value="default"]').element.checked).toBe(true)
    expect(wrapper.findAll('input[type=time]')).toHaveLength(0)

    for (const box of wrapper.findAll('.feed-schedule-days input:checked')) await box.setValue(false)
    expect(wrapper.text()).toContain('Tick at least one day.')

    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(savedBody()).toMatchObject({ scheduleTimes: null, scheduleDays: '' })
    expect(wrapper.text()).toContain('Choose at least one day for the feed to run.')
  })

  it('choosing own times starts from the default time, and a blank time list is refused before saving', async () => {
    routeFetch({ 'GET /api/admin/data-feeds/options': jsonResponse(scheduleOptions) })
    const { wrapper } = await mountNew()
    await wrapper.find('input[value="own"]').trigger('change')
    expect(wrapper.findAll('input[type=time]').map(i => i.element.value)).toEqual(['04:00'])

    await wrapper.find('input[type=time]').setValue('')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(wrapper.text()).toContain('Add at least one time, or choose the default time.')
    expect(globalThis.fetch.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false)
  })
})

// D-446: a DNA feed merges every new workbook, or replaces everything with the newest one.
describe('DataFeedEdit.vue DNA feed (D-446)', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('offers Replace all only for a DNA feed, sends it, and clears it when the type changes', async () => {
    let saved
    routeFetch({
      'GET /api/admin/data-feeds/options': jsonResponse({ ...options, feedTypes: [...options.feedTypes, { value: 'DnaReport', label: 'DNA workbook', usesMappingProfile: false, usesSourceSystem: false, mappingProfiles: [] }] }),
      'POST /api/admin/data-feeds': init => { saved = JSON.parse(init.body); return jsonResponse({ dataFeedKey: 5 }, true, 201) }
    })
    const { wrapper } = await mountNew()
    const importSelect = wrapper.findAll('select')[0]
    await importSelect.setValue('SafeAssignments')
    expect(wrapper.find('input.dna-replace-all').exists()).toBe(false)

    await importSelect.setValue('DnaReport')
    expect(wrapper.text()).toContain("Every matching workbook this feed hasn't imported yet is imported")
    await wrapper.find('input.dna-replace-all').setValue(true)
    expect(wrapper.text()).toContain('The newest matching file is imported.')

    await importSelect.setValue('SafeAssignments')
    await importSelect.setValue('DnaReport')
    expect(wrapper.find('input.dna-replace-all').element.checked).toBe(false)

    await wrapper.find('input.dna-replace-all').setValue(true)
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(saved.dnaReplaceAll).toBe(true)
  })
})
