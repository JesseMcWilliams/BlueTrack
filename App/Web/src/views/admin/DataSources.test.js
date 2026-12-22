import { describe, it, expect, beforeEach, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import DataSources from './DataSources.vue'
import { feedTypeLabel, formatRunTime } from './dataFeedFormat'

// D-181: Run now asks first inside business hours (the shared dialog is
// mocked, as in the other admin page tests).
vi.mock('../../composables/useConfirmDialog', () => ({
  confirmDelete: vi.fn().mockResolvedValue(true)
}))
import { confirmDelete } from '../../composables/useConfirmDialog'
import { formatCount } from '../../utils/formatCount'

function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: { template: '<div />' } },
      { path: '/admin/data-sources', name: 'admin-data-sources', component: { template: '<div />' } },
      { path: '/admin/data-sources/new', name: 'admin-data-feed-create', component: { template: '<div />' } },
      { path: '/admin/data-sources/:dataFeedKey', name: 'admin-data-feed-edit', component: { template: '<div />' } }
    ]
  })
}

const feed = {
  dataFeedKey: 7,
  displayName: 'Nightly safes',
  feedType: 'SafeAssignments',
  folderPath: 'D:\\Feeds',
  fileNamePattern: 'safes_{yyyy-MM-dd}.csv',
  importMappingProfileName: null,
  isEnabled: true,
  displayOrder: 1,
  scheduleTimes: '04:00,13:30',
  scheduleDays: 'Mon,Wed',
  nextRun: '2026-10-12T04:00:00',
  lastRun: { outcome: 'CompletedWithErrors', startedAt: '2026-10-09T04:00:00', summary: '3 assigned, 1 errors' }
}

// D-211: the CyberArk sources' settings, as GET /api/admin/cyberark-sources returns them.
function cyberArk(overrides = {}) {
  return {
    isConfigured: true,
    settings: { importPrivilegeCloud: true, exportFolderPath: 'D:\\Exports', importSelfHosted: false },
    ...overrides
  }
}

function status(overrides = {}) {
  return { isRunning: false, runningFeed: null, withinBusinessHours: false, nextScheduledRun: '2026-10-10T04:00:00', ...overrides }
}

// Answers by URL, so the order of the page's parallel loads doesn't matter.
function routeFetch(handlers) {
  globalThis.fetch = vi.fn((url, options) => {
    const key = `${options?.method ?? 'GET'} ${url}`
    const handler = handlers[key]
    if (!handler) throw new Error(`Unexpected fetch: ${key}`)
    return Promise.resolve(typeof handler === 'function' ? handler() : handler)
  })
}

describe('DataSources.vue', () => {
  beforeEach(() => {
    confirmDelete.mockResolvedValue(true)
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('lists feeds with their schedule, last run and the next scheduled run', async () => {
    routeFetch({
      'GET /api/admin/data-feeds': jsonResponse([feed]),
      'GET /api/admin/data-feeds/status': jsonResponse(status()),
      'GET /api/admin/cyberark-sources': jsonResponse(cyberArk())
    })

    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.text()).toContain('Nightly safes')
    expect(wrapper.text()).toContain('Safe → application assignments')
    expect(wrapper.text()).toContain('CompletedWithErrors')
    expect(wrapper.text()).toContain('3 assigned, 1 errors')
    expect(wrapper.text()).toContain('Next scheduled run')
    expect(wrapper.text()).toContain('04:00, 13:30 · Mon, Wed')   // D-435
    expect(wrapper.text()).toContain('Next: ')
    expect(wrapper.text()).toContain('Privilege Cloud: on, from D:\\Exports')
    expect(wrapper.text()).toContain('Self-Hosted: off')
  })

  it('warns when the CyberArk sources are not set up (D-211)', async () => {
    routeFetch({
      'GET /api/admin/data-feeds': jsonResponse([]),
      'GET /api/admin/data-feeds/status': jsonResponse(status()),
      'GET /api/admin/cyberark-sources': jsonResponse(cyberArk({ isConfigured: false }))
    })

    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('Not set up yet')
  })

  it('Run now outside business hours starts the run without asking', async () => {
    routeFetch({
      'GET /api/admin/data-feeds': jsonResponse([feed]),
      'GET /api/admin/data-feeds/status': jsonResponse(status()),
      'GET /api/admin/cyberark-sources': jsonResponse(cyberArk()),
      'POST /api/admin/data-feeds/run': jsonResponse(null, true, 202)
    })
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Run now').trigger('click')
    await flushPromises()

    expect(confirmDelete).not.toHaveBeenCalled()
    const runCall = globalThis.fetch.mock.calls.find(([url]) => url === '/api/admin/data-feeds/run')
    expect(JSON.parse(runCall[1].body)).toEqual({ dataFeedKeys: [7] })
    expect(wrapper.text()).toContain('Started: "Nightly safes"')
    wrapper.unmount()
  })

  it('Run all inside business hours asks first, and does nothing if cancelled', async () => {
    confirmDelete.mockResolvedValue(false)
    routeFetch({
      'GET /api/admin/data-feeds': jsonResponse([feed]),
      'GET /api/admin/data-feeds/status': jsonResponse(status({ withinBusinessHours: true })),
      'GET /api/admin/cyberark-sources': jsonResponse(cyberArk())
    })
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Run all').trigger('click')
    await flushPromises()

    expect(confirmDelete).toHaveBeenCalledWith(expect.stringContaining('business hours'), 'Run now')
    expect(globalThis.fetch.mock.calls.some(([url]) => url === '/api/admin/data-feeds/run')).toBe(false)
  })

  it('shows a message when a run is already in progress (409)', async () => {
    routeFetch({
      'GET /api/admin/data-feeds': jsonResponse([feed]),
      'GET /api/admin/data-feeds/status': jsonResponse(status()),
      'GET /api/admin/cyberark-sources': jsonResponse(cyberArk()),
      'POST /api/admin/data-feeds/run': jsonResponse({ detail: 'Running: Other feed' }, false, 409)
    })
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Run now').trigger('click')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('already in progress')
    expect(wrapper.find('[role="alert"]').text()).toContain('Other feed')
    wrapper.unmount()
  })

  // D-248: Self-Hosted Direct.
  const directSettings = {
    importPrivilegeCloud: false, exportFolderPath: null, importSelfHosted: true,
    selfHostedSource: 'Direct', pvwaBaseUrl: 'https://pvwa.example.com', pvwaCredentialKey: 3, pvwaLogonMethod: 'CyberArk',
    directPullTime: '01:30', directMaxChangePercent: 20
  }
  const pull = (overrides = {}) => ({
    pullKey: 5, startedAt: '2026-10-19T07:30:00', completedAt: '2026-10-19T07:30:09', status: 'Succeeded', triggeredBy: 'schedule',
    acceptedChange: false, safeCount: 40, accountCount: 2452, userCount: 43, groupCount: 21, memberCount: 88, platformCount: 20, message: null,
    ...overrides
  })
  function directHandlers(pulls, running = false, extra = {}) {
    return {
      'GET /api/admin/data-feeds': jsonResponse([]),
      'GET /api/admin/data-feeds/status': jsonResponse(status()),
      'GET /api/admin/cyberark-sources': jsonResponse(cyberArk({ settings: directSettings })),
      'GET /api/admin/cyberark-sources/direct/pulls': jsonResponse({ running, pulls }),
      ...extra
    }
  }

  it('summarizes Self-Hosted Direct and lists the recent pulls with their counts', async () => {
    routeFetch(directHandlers([pull(), pull({ pullKey: 4, status: 'Rejected', message: 'Safes went from 40 to 10', safeCount: 10, accountCount: 100 })]))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.text()).toContain('Self-Hosted: on, read from PVWA at https://pvwa.example.com every night at 01:30')
    expect(wrapper.text()).toContain('Self-Hosted Direct pulls')
    expect(wrapper.text()).toContain(`40 Safes, ${formatCount(2452)} accounts, 43 users, 21 groups`)
    expect(wrapper.find('.outcome-Rejected').text()).toBe('Rejected')
    expect(wrapper.text()).toContain('Safes went from 40 to 10')
  })

  // D-362: the scheduler's state, and a warning when it has stopped checking.
  it('shows the next pull and when the scheduler last checked, and warns when it has stopped', async () => {
    const scheduler = { apiStartedAt: '2026-11-18T08:00:00', checkedAt: '2026-11-18T13:59:00', nextPullAt: '2026-11-19T09:00:00', staleAfterMinutes: 5 }
    routeFetch(directHandlers([pull()], false, { 'GET /api/admin/cyberark-sources/direct/pulls': jsonResponse({ running: false, serverTime: '2026-11-18T14:00:00', pulls: [pull()], scheduler }) }))
    let wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()
    expect(wrapper.text()).toContain(`Next pull: ${formatRunTime('2026-11-19T09:00:00')}.`)
    expect(wrapper.text()).toContain(`The API has been running since ${formatRunTime('2026-11-18T08:00:00')}.`)
    expect(wrapper.text()).toContain('Its pull scheduler last checked 1 min ago.')
    expect(wrapper.text()).not.toContain("hasn't checked for")

    routeFetch(directHandlers([pull()], false, { 'GET /api/admin/cyberark-sources/direct/pulls': jsonResponse({ running: false, serverTime: '2026-11-18T14:20:00', pulls: [pull()], scheduler }) }))
    wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()
    expect(wrapper.find('.pull-banner').text()).toContain("The pull scheduler hasn't checked for 21 min, so the next pull won't start.")
  })

  // D-302: a Pull now's Import and Load result shows under the pull.
  it('shows the Import and Load that a Pull now started', async () => {
    routeFetch(directHandlers([
      pull({ pullKey: 9, loadStatus: 'Failed', loadMessage: 'Login timeout' }),
      pull({ pullKey: 8, loadStatus: 'NotStarted', loadMessage: 'The specified job does not exist.' }),
      pull({ pullKey: 7, loadStatus: 'Succeeded' }),
      pull({ pullKey: 6, loadStatus: null })
    ]))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.find('.load-Failed').text()).toBe('The Import and Load failed: Login timeout')
    expect(wrapper.find('.load-NotStarted').text()).toContain("couldn't be started, so the accounts change at the next nightly job: The specified job does not exist.")
    expect(wrapper.find('.load-Succeeded').text()).toBe('Imported and loaded.')
    expect(wrapper.findAll('[class^="load-"]')).toHaveLength(3)
  })

  it('keeps refreshing the pull log while the Import and Load runs', async () => {
    vi.useFakeTimers()
    try {
      let latest = pull({ loadStatus: 'Running' })
      routeFetch(directHandlers([], false, { 'GET /api/admin/cyberark-sources/direct/pulls': () => jsonResponse({ running: false, pulls: [latest] }) }))
      const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
      await flushPromises()
      expect(wrapper.text()).toContain('Import and Load running…')

      latest = pull({ loadStatus: 'Succeeded' })
      await vi.advanceTimersByTimeAsync(3000)
      await flushPromises()
      expect(wrapper.text()).toContain('Imported and loaded.')
      const calls = () => globalThis.fetch.mock.calls.filter(([url]) => url.endsWith('/direct/pulls')).length
      const before = calls()
      await vi.advanceTimersByTimeAsync(9000)
      expect(calls()).toBe(before)
      wrapper.unmount()
    } finally {
      vi.useRealTimers()
    }
  })

  // D-278: Self-Hosted off shows no pull log; Self-Hosted on (Direct) isn't also called off.
  it('with Self-Hosted off, says so and does not load the pull log', async () => {
    routeFetch({
      'GET /api/admin/data-feeds': jsonResponse([]),
      'GET /api/admin/data-feeds/status': jsonResponse(status()),
      'GET /api/admin/cyberark-sources': jsonResponse(cyberArk({ settings: { importPrivilegeCloud: true, exportFolderPath: 'D:/Exports', importSelfHosted: false } }))
    })
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.text()).toContain('Self-Hosted: off')
    expect(wrapper.text()).not.toContain('Self-Hosted Direct pulls')
    expect(globalThis.fetch.mock.calls.some(([url]) => url.endsWith('/direct/pulls'))).toBe(false)
  })

  it('with Self-Hosted Direct on, does not also say Self-Hosted is off', async () => {
    routeFetch(directHandlers([pull()]))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.text()).toContain('read from PVWA')
    expect(wrapper.text()).not.toContain('Self-Hosted: off')
  })

  it('Pull now starts a pull without asking outside business hours', async () => {
    const post = vi.fn(() => jsonResponse(null, true, 202))
    routeFetch(directHandlers([pull()], false, { 'POST /api/admin/cyberark-sources/direct/pull': post }))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Pull now').trigger('click')
    await flushPromises()

    expect(confirmDelete).not.toHaveBeenCalled()
    const call = globalThis.fetch.mock.calls.find(([url]) => url === '/api/admin/cyberark-sources/direct/pull')
    expect(JSON.parse(call[1].body)).toEqual({ acceptChange: false })
    expect(wrapper.text()).toContain('Pull started')
  })

  it('offers Accept the change and pull after a rejected pull, and always asks first', async () => {
    const post = vi.fn(() => jsonResponse(null, true, 202))
    routeFetch(directHandlers([pull({ status: 'Rejected', message: 'Safes went from 40 to 10' })], false, { 'POST /api/admin/cyberark-sources/direct/pull': post }))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Accept the change and pull').trigger('click')
    await flushPromises()

    expect(confirmDelete).toHaveBeenCalledTimes(1)
    const call = globalThis.fetch.mock.calls.find(([url]) => url === '/api/admin/cyberark-sources/direct/pull')
    expect(JSON.parse(call[1].body)).toEqual({ acceptChange: true })
  })

  it('does not start a pull when the confirmation is declined', async () => {
    confirmDelete.mockResolvedValue(false)
    routeFetch(directHandlers([pull({ status: 'Rejected' })]))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Accept the change and pull').trigger('click')
    await flushPromises()

    expect(globalThis.fetch.mock.calls.some(([url]) => url === '/api/admin/cyberark-sources/direct/pull')).toBe(false)
  })

  it('has no Accept button after a good pull, and disables Pull now while one runs', async () => {
    routeFetch(directHandlers([pull()], true))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.text()).toContain('A pull is running')
    expect(wrapper.findAll('button').some(b => b.text() === 'Accept the change and pull')).toBe(false)
    expect(wrapper.findAll('button').find(b => b.text() === 'Pull now').attributes('disabled')).toBeDefined()
    wrapper.unmount()   // stops the polling timer
  })

  // D-337: the running pull says which step it is in, what it has read and for how long.
  it('names the step a running pull is in, with its count and how long it has taken', async () => {
    routeFetch(directHandlers([], false, {
      'GET /api/admin/cyberark-sources/direct/pulls': jsonResponse({
        running: true,
        serverTime: '2026-11-05T09:13:00',
        pulls: [pull({ status: 'Started', completedAt: null })],
        steps: [
          { stepOrder: 1, stepName: 'Safes', startedAt: '2026-11-05T09:00:00', completedAt: '2026-11-05T09:01:00', itemsDone: 55, itemsTotal: 55 },
          { stepOrder: 2, stepName: 'AccountDetails', startedAt: '2026-11-05T09:01:00', completedAt: null, itemsDone: 1200, itemsTotal: 2454 }
        ]
      })
    }))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.text()).toContain(`A pull is running: Account details (${formatCount(1200)} of ${formatCount(2454)}), for 12 min.`)
    wrapper.unmount()   // stops the polling timer
  })

  // D-275
  it('offers Cancel pull only while a pull runs, asks first, and asks the API to stop it', async () => {
    const cancel = vi.fn(() => jsonResponse(null, true, 202))
    routeFetch(directHandlers([pull()], true, { 'POST /api/admin/cyberark-sources/direct/cancel': cancel }))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Cancel pull').trigger('click')
    await flushPromises()

    expect(confirmDelete).toHaveBeenCalledTimes(1)
    expect(globalThis.fetch.mock.calls.some(([url, options]) => url === '/api/admin/cyberark-sources/direct/cancel' && options?.method === 'POST')).toBe(true)
    expect(wrapper.text()).toContain('Cancelling the pull.')
    wrapper.unmount()   // stops the polling timer
  })

  it('has no Cancel pull button when nothing is running', async () => {
    routeFetch(directHandlers([pull()]))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.findAll('button').some(b => b.text() === 'Cancel pull')).toBe(false)
  })

  it('shows the API\'s reason when a pull is refused', async () => {
    routeFetch(directHandlers([pull()], false, {
      'POST /api/admin/cyberark-sources/direct/pull': jsonResponse({ detail: 'Save Self-Hosted Direct as the source first.' }, false, 400)
    }))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    await wrapper.findAll('button').find(b => b.text() === 'Pull now').trigger('click')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('Save Self-Hosted Direct as the source first.')
  })

  it('Details opens a dialog with the whole message, the counts and what to do, and closes again', async () => {
    routeFetch(directHandlers([pull({ status: 'Rejected', message: 'Safes went from 40 to 10 (-30; at most 8 allowed at 20%) | User \'x\': details not read' })]))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } }, attachTo: document.body })
    await flushPromises()
    expect(document.body.querySelector('[role="dialog"]')).toBeNull()

    await wrapper.findAll('button').find(b => b.text() === 'Details').trigger('click')
    await flushPromises()

    const dialog = document.body.querySelector('[role="dialog"]')
    expect(dialog.textContent).toContain('Self-Hosted Direct pull')
    expect(dialog.textContent).toContain('Safes went from 40 to 10')
    expect(dialog.textContent).toContain("User 'x': details not read")
    expect(dialog.querySelectorAll('.pull-details-messages li')).toHaveLength(2)
    expect(dialog.textContent).toContain(formatCount(2452))
    expect(dialog.textContent).toContain('Accept the change and pull')

    ;[...dialog.querySelectorAll('button')].find(b => b.textContent === 'Close').click()
    await flushPromises()
    expect(document.body.querySelector('[role="dialog"]')).toBeNull()
    wrapper.unmount()
  })

  // D-250
  it('shows a warning banner when the latest pull failed or was rejected, and not after a good one', async () => {
    routeFetch(directHandlers([pull({ status: 'Failed', message: 'boom', safeCount: null }), pull({ pullKey: 4 })]))
    const failed = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()
    expect(failed.find('.pull-banner').text()).toContain('The latest pull failed')
    failed.unmount()

    routeFetch(directHandlers([pull({ status: 'Rejected', message: 'x' })]))
    const rejected = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()
    expect(rejected.find('.pull-banner').text()).toContain('rejected')
    rejected.unmount()

    routeFetch(directHandlers([pull(), pull({ pullKey: 4, status: 'Failed', message: 'older' })]))
    const good = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()
    expect(good.find('.pull-banner').exists()).toBe(false)   // only the newest pull counts
    good.unmount()
  })

  it('shows what a rejected pull changed, before and after', async () => {
    routeFetch(directHandlers([pull({ status: 'Rejected', safeCount: 10, accountCount: 100, baselineSafeCount: 40, baselineAccountCount: 2452, message: 'm' })]))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.text()).toContain(`Safes 40 → 10, accounts ${formatCount(2452)} → 100`)
  })

  it('shows the counts as they are for a pull that was not rejected', async () => {
    routeFetch(directHandlers([pull({ baselineSafeCount: 39, baselineAccountCount: 2400 })]))
    const wrapper = mount(DataSources, { global: { plugins: [makeRouter()], stubs: { AdDiscoverySection: true, DnaSection: true, ImportLoadSection: true } } })
    await flushPromises()

    expect(wrapper.text()).toContain(`40 Safes, ${formatCount(2452)} accounts`)
    expect(wrapper.text()).not.toContain('→')
  })
})

describe('dataFeedFormat', () => {
  it('labels feed types, falling back to the raw value', () => {
    expect(feedTypeLabel('TargetInventory')).toBe('Target inventory')
    expect(feedTypeLabel('Unknown')).toBe('Unknown')
  })

  it('treats run times without a zone as UTC, and local times as local', () => {
    expect(formatRunTime('2026-10-09T04:00:00')).toBe(new Date('2026-10-09T04:00:00Z').toLocaleString())
    expect(formatRunTime('2026-10-09T04:00:00', true)).toBe(new Date('2026-10-09T04:00:00').toLocaleString())
    expect(formatRunTime(null)).toBe('')
  })
})
