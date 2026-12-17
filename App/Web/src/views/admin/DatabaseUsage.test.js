import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import DatabaseUsage from './DatabaseUsage.vue'
import { setFormatLocale } from '../../utils/formatLocale'

// D-392: where the database's space goes: files, recovery model, backups, areas and tables, with the findings.
const GB = 1024 ** 3
const MB = 1024 ** 2

function usage(overrides = {}) {
  return {
    summary: {
      databaseName: 'BlueTrack', recoveryModel: 'FULL', logReuseWait: 'LOG_BACKUP',
      dataBytes: 136 * MB, dataUsedBytes: 68 * MB, logBytes: 2.9 * GB, logUsedBytes: 2.85 * GB
    },
    backups: { lastFullBackup: '2026-12-17T09:00:00', lastDifferentialBackup: null, lastLogBackup: null },
    areas: [
      { area: 'History', tableCount: 2, rowCount: 147763, reservedBytes: 12 * MB },
      { area: 'Staging', tableCount: 40, rowCount: 20000, reservedBytes: 4 * MB }
    ],
    tables: Array.from({ length: 30 }, (_, i) => ({
      schemaName: 'dbo', tableName: i === 0 ? 'fact_account_progress_history' : `table_${i}`, area: i === 0 ? 'History' : 'Staging',
      rowCount: i === 0 ? 147763 : 10, reservedBytes: i === 0 ? 12 * MB : 64 * 1024, dataBytes: i === 0 ? 5 * MB : 32 * 1024,
      indexBytes: i === 0 ? 6 * MB : 16 * 1024, unusedBytes: i === 0 ? MB : 16 * 1024
    })),
    findings: ['LogWaitsForLogBackup', 'LogLargerThanData'],
    ...overrides
  }
}

function respond(body) {
  globalThis.fetch = vi.fn(() => Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(body) }))
}

describe('DatabaseUsage.vue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    setFormatLocale(null)
  })

  it('shows the files, the recovery model and why the log waits, and says what that means', async () => {
    setFormatLocale('en-US')
    respond(usage())
    const wrapper = mount(DatabaseUsage)
    await flushPromises()

    expect(wrapper.find('.usage-total').text()).toBe('3 GB')
    expect(wrapper.find('.usage-data').text()).toContain('136 MB')
    expect(wrapper.find('.usage-data').text()).toContain('68 MB used (50%)')
    expect(wrapper.find('.usage-log').text()).toContain('2.9 GB')
    expect(wrapper.find('.usage-recovery').text()).toBe('FULL')
    expect(wrapper.find('.usage-log-wait').text()).toBe('LOG_BACKUP')
    expect(wrapper.find('.usage-last-log-backup').text()).toBe('None')
    expect(wrapper.find('.finding-LogWaitsForLogBackup').text()).toContain('log backup')
    expect(wrapper.find('.finding-LogWaitsForLogBackup').text()).toContain('SIMPLE')
    expect(wrapper.find('.finding-LogLargerThanData').exists()).toBe(true)
  })

  it('lists the space by area and the largest tables, with all of them on request', async () => {
    setFormatLocale('en-US')
    respond(usage())
    const wrapper = mount(DatabaseUsage)
    await flushPromises()

    const areas = wrapper.findAll('.usage-areas tbody tr')
    expect(areas[0].text()).toContain('Account history')
    expect(areas[0].text()).toContain('12 MB')
    expect(areas[0].text()).toContain('147,763')
    const tables = () => wrapper.findAll('.usage-tables tbody tr')
    expect(tables()).toHaveLength(25)
    expect(tables()[0].text()).toContain('dbo.fact_account_progress_history')
    await wrapper.find('.show-all-tables').trigger('click')
    expect(tables()).toHaveLength(30)
  })

  it('says when the backup history could not be read, and shows no finding when there is none', async () => {
    respond(usage({ backups: null, findings: [] }))
    const wrapper = mount(DatabaseUsage)
    await flushPromises()

    expect(wrapper.find('.backups-unknown').exists()).toBe(true)
    expect(wrapper.find('.usage-findings').exists()).toBe(false)
  })

  it('says when the usage could not be read', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve({ ok: false, status: 403 }))
    const wrapper = mount(DatabaseUsage)
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toContain('403')
  })
})
