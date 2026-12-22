import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import GlobalApplicationConfiguration from './GlobalApplicationConfiguration.vue'

// D-224: the Site URL field on Global Application Configuration.

function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

const baseConfig = {
  idleTimeoutMinutes: 30,
  breadcrumbPosition: 'TopLeft',
  exceptionIdPattern: 'RE-{yyyy}-{seq:0000}',
  lockTimeoutMinutes: 30,
  retentionDays: null,
  logReadEvents: false,
  backupFolder: null,
  activeRiskAlgorithm: 'DominantPlusTail',
  enforceRiskExceptionSegregationOfDuties: false,
  dataFeedRunTime: '04:00',
  dataFeedRunRetentionDays: 30,
  scheduledBackupTime: null,
  scheduledBackupRetentionDays: 14,
  verifyScheduledBackups: false,
  healthEndpointEnabled: true,
  businessHoursStart: '08:00',
  businessHoursEnd: '17:00',
  businessDays: 'Mon,Tue,Wed,Thu,Fri',
  bulkEditMaxAccounts: 500,
  exportMaxRows: 100000,
  apiKeyDefaultLifetimeDays: 90,
  apiRateLimitPerMinute: 600,
  apiKeyReminderLeadDays: 7,
  apiKeyExpiredRetentionDays: 365,
  progressRuleLogDays: 90,
  deletedAccountRetentionDays: 0,
  historyRetentionDays: 0,
  runLogRetentionDays: 0,
  safeDecomMode: 'Off',
  safeDecomValue: null,
  accountDecomMode: 'Off',
  accountDecomValue: null,
  safeIgnoreMode: 'Off',
  safeIgnoreValue: null,
  regexSupported: false,
  siteUrl: null,
  scheduledReportMaxAttachmentMb: 10,
  scheduledReportRecipientDomains: null,
  formatCulture: 'en-US',
  exceptionReminderDays: '30,7,1',
  exceptionExpiryAction: 'NotifyOnly',
  exceptionExpiryGraceDays: 7,
  exceptionExpiryAccountStatusKey: 2,
  exceptionExpiryAccountStatusOptions: [{ key: 3, name: 'Blocked' }, { key: 2, name: 'In Progress' }, { key: 1, name: 'Not Started' }]
}

// GETs return the queue in order (the last one repeats); PUTs go to putHandler.
function mockFetch(gets, putHandler = () => ({ ok: true, status: 204 })) {
  const queue = [...gets]
  globalThis.fetch = vi.fn((url, options) => {
    if ((options?.method ?? 'GET') === 'PUT') return Promise.resolve(putHandler(JSON.parse(options.body)))
    const next = queue.length > 1 ? queue.shift() : queue[0]
    return Promise.resolve(jsonResponse(next))
  })
}

function siteUrlInput(wrapper) {
  return wrapper.find('input[type="url"]')
}

describe('GlobalApplicationConfiguration.vue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('shows the saved Site URL', async () => {
    mockFetch([{ ...baseConfig, siteUrl: 'https://bluetrack.company.com' }])
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    expect(wrapper.text()).toContain('Site URL')
    expect(siteUrlInput(wrapper).element.value).toBe('https://bluetrack.company.com')
  })

  it('saves the Site URL trimmed, then shows the form the API stored it in', async () => {
    let sent = null
    mockFetch([baseConfig, { ...baseConfig, siteUrl: 'https://bluetrack.company.com' }], body => {
      sent = body
      return { ok: true, status: 204 }
    })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    await siteUrlInput(wrapper).setValue('  https://BlueTrack.company.com/  ')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sent.siteUrl).toBe('https://BlueTrack.company.com/')
    expect(wrapper.text()).toContain('Saved.')
    expect(siteUrlInput(wrapper).element.value).toBe('https://bluetrack.company.com')
  })

  it('sends a blank Site URL as "" (not set), never null (unchanged)', async () => {
    let sent = null
    mockFetch([{ ...baseConfig, siteUrl: 'https://bluetrack.company.com' }, baseConfig], body => {
      sent = body
      return { ok: true, status: 204 }
    })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    await siteUrlInput(wrapper).setValue('')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sent.siteUrl).toBe('')
  })

  it('shows the API\'s reason when the Site URL is refused', async () => {
    mockFetch([baseConfig], () => jsonResponse({ title: 'Invalid site URL', detail: 'The Site URL must use https://. http:// is allowed only for localhost.' }, false, 400))
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    await siteUrlInput(wrapper).setValue('http://bluetrack.company.com')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toContain('Save failed: The Site URL must use https://')
    expect(wrapper.text()).not.toContain('Saved.')
  })
})

// D-393: how long old data is kept (days; 0 keeps it for ever).
describe('GlobalApplicationConfiguration.vue data retention', () => {
  afterEach(() => vi.restoreAllMocks())

  it('shows and saves the three retention periods', async () => {
    let sent = null
    mockFetch([{ ...baseConfig, historyRetentionDays: 365 }], body => { sent = body; return { ok: true, status: 204 } })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    expect(wrapper.find('input[name="deletedAccountRetentionDays"]').element.value).toBe('0')
    expect(wrapper.find('input[name="historyRetentionDays"]').element.value).toBe('365')
    expect(wrapper.text()).toContain('Keep account history snapshots (days):')

    await wrapper.find('input[name="deletedAccountRetentionDays"]').setValue(90)
    await wrapper.find('input[name="runLogRetentionDays"]').setValue(180)
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(sent.deletedAccountRetentionDays).toBe(90)
    expect(sent.historyRetentionDays).toBe(365)
    expect(sent.runLogRetentionDays).toBe(180)
  })
})

// D-294: the number and date format of emails and run summaries.
describe('GlobalApplicationConfiguration.vue number and date format', () => {
  afterEach(() => vi.restoreAllMocks())

  it('shows an example in the chosen format and saves the culture name', async () => {
    let sent = null
    mockFetch([{ ...baseConfig, formatCulture: 'de-DE' }], body => { sent = body; return { ok: true, status: 204 } })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    const input = wrapper.find('input[list="format-cultures"]')
    expect(input.element.value).toBe('de-DE')
    expect(wrapper.text()).toContain('Example: 1.234.567,5, 21.10.2026.')

    await input.setValue('en-GB')
    expect(wrapper.text()).toContain('Example: 1,234,567.5, 21/10/2026.')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(sent.formatCulture).toBe('en-GB')
  })

  it('says so when the browser does not know the name', async () => {
    mockFetch([{ ...baseConfig, formatCulture: 'not a culture!' }])
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()
    expect(wrapper.text()).toContain('Not a culture name this browser knows.')
  })
})

// D-427: Risk Exception reminders and what happens at expiry.
describe('GlobalApplicationConfiguration.vue exception expiry', () => {
  afterEach(() => vi.restoreAllMocks())

  it('hides the grace period and account status while the action is Notify only', async () => {
    mockFetch([baseConfig])
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    expect(wrapper.find('[data-testid="exception-reminder-days"]').element.value).toBe('30,7,1')
    expect(wrapper.find('[data-testid="exception-expiry-action"]').element.value).toBe('NotifyOnly')
    expect(wrapper.find('[data-testid="exception-expiry-status"]').exists()).toBe(false)
  })

  it('saves Reject with a grace period and status, and shows the reminder days as the API stored them', async () => {
    let sent = null
    mockFetch([baseConfig, { ...baseConfig, exceptionReminderDays: '14,1' }], body => { sent = body; return { ok: true, status: 204 } })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    await wrapper.find('[data-testid="exception-reminder-days"]').setValue(' 1, 14 ')
    await wrapper.find('[data-testid="exception-expiry-action"]').setValue('Reject')
    const status = wrapper.find('[data-testid="exception-expiry-status"]')
    expect(status.findAll('option').map(o => o.text())).toEqual(['Blocked', 'In Progress', 'Not Started'])
    await status.findAll('option')[0].setSelected()
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sent.exceptionReminderDays).toBe('1, 14')
    expect(sent.exceptionExpiryAction).toBe('Reject')
    expect(sent.exceptionExpiryGraceDays).toBe(7)
    expect(sent.exceptionExpiryAccountStatusKey).toBe(3)
    expect(wrapper.find('[data-testid="exception-reminder-days"]').element.value).toBe('14,1')
  })

  it('sends blank reminder days as "" (no reminders), never null (unchanged)', async () => {
    let sent = null
    mockFetch([baseConfig], body => { sent = body; return { ok: true, status: 204 } })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    await wrapper.find('[data-testid="exception-reminder-days"]').setValue('')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sent.exceptionReminderDays).toBe('')
  })

  it('saves the backup verify and health endpoint settings (D-434)', async () => {
    let sent = null
    mockFetch([baseConfig], body => { sent = body; return { ok: true, status: 204 } })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    expect(wrapper.find('[data-testid="verify-scheduled-backups"]').element.checked).toBe(false)
    expect(wrapper.find('[data-testid="health-endpoint-enabled"]').element.checked).toBe(true)
    await wrapper.find('[data-testid="verify-scheduled-backups"]').setValue(true)
    await wrapper.find('[data-testid="health-endpoint-enabled"]').setValue(false)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sent).toMatchObject({ verifyScheduledBackups: true, healthEndpointEnabled: false })
  })

  it('saves the scheduled report domains trimmed and the attachment limit, then shows the domains as stored (D-444)', async () => {
    let sent = null
    mockFetch([baseConfig, { ...baseConfig, scheduledReportRecipientDomains: 'example.com, corp.example.org' }], body => { sent = body; return { ok: true, status: 204 } })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()

    const domains = wrapper.find('input[name="scheduledReportRecipientDomains"]')
    expect(domains.element.value).toBe('')
    expect(wrapper.find('input[name="scheduledReportMaxAttachmentMb"]').element.value).toBe('10')
    await domains.setValue('  Example.com; corp.example.org ')
    await wrapper.find('input[name="scheduledReportMaxAttachmentMb"]').setValue(25)
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(sent).toMatchObject({ scheduledReportRecipientDomains: 'Example.com; corp.example.org', scheduledReportMaxAttachmentMb: 25 })
    expect(domains.element.value).toBe('example.com, corp.example.org')
  })

  it('sends blank scheduled report domains as "" (own address only), never null (D-444)', async () => {
    let sent = null
    mockFetch([{ ...baseConfig, scheduledReportRecipientDomains: 'example.com' }], body => { sent = body; return { ok: true, status: 204 } })
    const wrapper = mount(GlobalApplicationConfiguration)
    await flushPromises()
    await wrapper.find('input[name="scheduledReportRecipientDomains"]').setValue('')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(sent.scheduledReportRecipientDomains).toBe('')
  })
})
