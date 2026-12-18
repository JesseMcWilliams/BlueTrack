import { describe, it, expect, vi, afterEach, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import { createPinia, setActivePinia } from 'pinia'
import ProgressRules from './ProgressRules.vue'
import ProgressRuleEdit from './ProgressRuleEdit.vue'
import BlueprintStages from './BlueprintStages.vue'

// D-283/D-284: Admin > Progress Rules, the rule form (with Test), and Admin > Blueprint Stages.
vi.mock('../../composables/useConfirmDialog', () => ({ confirmDelete: vi.fn().mockResolvedValue(true) }))
import { confirmDelete } from '../../composables/useConfirmDialog'

function jsonResponse(body, { ok = true, status = 200 } = {}) {
  return { ok, status, headers: { get: () => null }, json: () => Promise.resolve(body) }
}

function makeRouter() {
  const page = { template: '<div />' }
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', name: 'home', component: page },
      { path: '/admin/progress-rules', name: 'admin-progress-rules', component: page },
      { path: '/admin/progress-rules/new', name: 'admin-progress-rule-create', component: page },
      { path: '/admin/progress-rules/:ruleKey', name: 'admin-progress-rule-edit', component: page },
      { path: '/admin/blueprint-stages', name: 'admin-blueprint-stages', component: page },
      { path: '/accounts/:accountKey', name: 'account-progress-detail', component: page }
    ]
  })
}

const stages = [
  { stageKey: 1, stageName: 'Discovered', stageOrder: 1, isStartStage: true, milestone: null, accountCount: 10 },
  { stageKey: 2, stageName: 'Assessed / Prioritized', stageOrder: 2, isStartStage: false, milestone: null, accountCount: 0 },
  { stageKey: 3, stageName: 'Onboarded to Vault', stageOrder: 3, isStartStage: false, milestone: 'Onboarded', accountCount: 90 }
]
const fields = [
  { fieldName: 'CPMStatus', kind: 'Text', operators: ['Equals', 'NotEquals', 'IsEmpty'] },
  { fieldName: 'AutoManaged', kind: 'YesNo', operators: ['Equals', 'IsEmpty'] },
  { fieldName: 'LastVerified', kind: 'Date', operators: ['WithinDays', 'IsEmpty'] }
]
// D-338: the source systems, as GET /api/admin/progress-rules/sources returns them (by name).
const sources = [
  { sourceSystemKey: 3, sourceSystemCode: 'DISCOVERY', sourceSystemName: 'AD Discovery' },
  { sourceSystemKey: 1, sourceSystemCode: 'PRIVCLOUD', sourceSystemName: 'Privilege Cloud' },
  { sourceSystemKey: 2, sourceSystemCode: 'SELFHOSTED', sourceSystemName: 'Self-Hosted' }
]
const rule = {
  progressRuleKey: 7, ruleName: 'In the Vault', fromStageKey: 1, fromStageName: 'Discovered', toStageKey: 3, toStageName: 'Onboarded to Vault',
  isEnabled: true, description: null,
  conditions: [{ fieldName: 'CPMStatus', operator: 'Equals', value: 'success' }, { fieldName: 'LastVerified', operator: 'IsEmpty', value: null }]
}

describe('Progress Rules and Blueprint Stages', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    confirmDelete.mockResolvedValue(true)
  })
  afterEach(() => vi.restoreAllMocks())

  it('lists each rule with its stages and conditions, and deletes after asking', async () => {
    globalThis.fetch = vi.fn((url, init) => Promise.resolve(init?.method === 'DELETE' ? jsonResponse(null, { status: 204 }) : jsonResponse([rule])))
    const wrapper = mount(ProgressRules, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const cells = wrapper.findAll('tbody td').map(td => td.text())
    expect(cells[0]).toBe('In the Vault')
    expect(cells[1]).toBe('from Discovered to Onboarded to Vault')
    expect(wrapper.findAll('.conditions li').map(li => li.text())).toEqual(['CPM status is success', 'Last verified is empty'])

    await wrapper.findAll('button').find(b => b.text() === 'Delete').trigger('click')
    await flushPromises()
    expect(confirmDelete).toHaveBeenCalledWith(expect.stringContaining('In the Vault'))
    expect(globalThis.fetch.mock.calls.some(([url, init]) => url === '/api/admin/progress-rules/7' && init?.method === 'DELETE')).toBe(true)
  })

  it('a new rule: To follows From, a Yes/No field offers Yes and No, and Test shows what would move', async () => {
    globalThis.fetch = vi.fn((url, init) => {
      if (url === '/api/admin/blueprint-stages') return Promise.resolve(jsonResponse(stages))
      if (url === '/api/admin/progress-rules/fields') return Promise.resolve(jsonResponse(fields))
      if (url === '/api/admin/progress-rules/sources') return Promise.resolve(jsonResponse(sources))
      if (url === '/api/admin/progress-rules/preview') return Promise.resolve(jsonResponse({ matchCount: 2, accounts: [{ accountKey: 5, accountName: 'root@host', safeName: 'Unix' }] }))
      if (init?.method === 'POST') return Promise.resolve(jsonResponse({ progressRuleKey: 8 }, { status: 201 }))
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
    const router = makeRouter()
    const wrapper = mount(ProgressRuleEdit, { global: { plugins: [router] } })
    await flushPromises()

    const [action, from, to] = wrapper.findAll('select').slice(0, 3)
    expect(action.element.value).toBe('MoveStage')
    expect(from.element.value).toBe('1')
    expect(to.findAll('option').map(o => o.text())).toEqual(['Assessed / Prioritized', 'Onboarded to Vault'])
    await to.setValue('3')
    await wrapper.find('input[maxlength="200"]').setValue('Managed')

    const fieldSelect = wrapper.find('.condition select')
    await fieldSelect.setValue('AutoManaged')
    await fieldSelect.trigger('change')
    expect(wrapper.findAll('.condition select')[2].findAll('option').map(o => o.text())).toEqual(['Yes', 'No'])

    await wrapper.findAll('button').find(b => b.text() === 'Test').trigger('click')
    await flushPromises()
    const preview = JSON.parse(globalThis.fetch.mock.calls.find(([url]) => url === '/api/admin/progress-rules/preview')[1].body)
    expect(preview).toMatchObject({ fromStageKey: 1, toStageKey: 3, conditions: [{ fieldName: 'AutoManaged', operator: 'Equals', value: 'Yes' }] })
    expect(wrapper.find('.preview').text()).toContain('2 accounts at the From stage would move now')
    expect(wrapper.find('.preview a').attributes('href')).toBe('/accounts/5')

    await wrapper.find('form').trigger('submit')
    await flushPromises()
    const saved = globalThis.fetch.mock.calls.find(([url, init]) => url === '/api/admin/progress-rules' && init?.method === 'POST')
    expect(JSON.parse(saved[1].body)).toMatchObject({ ruleName: 'Managed', ruleAction: 'MoveStage', fromStageKey: 1, toStageKey: 3, isEnabled: true })
  })

  it('an archive rule (D-298) has no stages, is listed as such, and Test counts what it would archive', async () => {
    globalThis.fetch = vi.fn((url, init) => {
      if (url === '/api/admin/blueprint-stages') return Promise.resolve(jsonResponse(stages))
      if (url === '/api/admin/progress-rules/fields') return Promise.resolve(jsonResponse(fields))
      if (url === '/api/admin/progress-rules/sources') return Promise.resolve(jsonResponse(sources))
      if (url === '/api/admin/progress-rules/preview') return Promise.resolve(jsonResponse({ matchCount: 3, accounts: [] }))
      if (init?.method === 'POST') return Promise.resolve(jsonResponse({ progressRuleKey: 9 }, { status: 201 }))
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
    const wrapper = mount(ProgressRuleEdit, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    await wrapper.find('select').setValue('Archive')
    expect(wrapper.findAll('label').some(l => l.text().startsWith('Move accounts from'))).toBe(false)
    await wrapper.find('input[maxlength="200"]').setValue('LCD archive')
    await wrapper.find('.condition input').setValue('failure')
    await wrapper.findAll('button').find(b => b.text() === 'Test').trigger('click')
    await flushPromises()
    expect(wrapper.find('.preview').text()).toContain('3 accounts would be archived now')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    const saved = globalThis.fetch.mock.calls.find(([url, init]) => url === '/api/admin/progress-rules' && init?.method === 'POST')
    expect(JSON.parse(saved[1].body)).toMatchObject({ ruleName: 'LCD archive', ruleAction: 'Archive', fromStageKey: null, toStageKey: null })

    globalThis.fetch = vi.fn(() => Promise.resolve(jsonResponse([{ ...rule, ruleAction: 'Archive', fromStageKey: null, fromStageName: null, toStageKey: null, toStageName: null }])))
    const list = mount(ProgressRules, { global: { plugins: [makeRouter()] } })
    await flushPromises()
    expect(list.findAll('tbody td')[1].text()).toBe('to Archived (any stage)')
  })

  // D-338: Source picks from the source systems; the field list is alphabetical.
  it('a Source condition picks from the source systems, one or several, and the fields are in alphabetical order', async () => {
    const withSource = [{ fieldName: 'Source', kind: 'Text', operators: ['Equals', 'In', 'Contains'] }, ...fields]
    globalThis.fetch = vi.fn((url, init) => {
      if (url === '/api/admin/blueprint-stages') return Promise.resolve(jsonResponse(stages))
      if (url === '/api/admin/progress-rules/fields') return Promise.resolve(jsonResponse(withSource))
      if (url === '/api/admin/progress-rules/sources') return Promise.resolve(jsonResponse(sources))
      if (init?.method === 'POST') return Promise.resolve(jsonResponse({ progressRuleKey: 10 }, { status: 201 }))
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
    const wrapper = mount(ProgressRuleEdit, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const [fieldSelect, operatorSelect] = wrapper.findAll('.condition select')
    const labels = fieldSelect.findAll('option').map(o => o.text())
    expect(labels).toEqual([...labels].sort((a, b) => a.localeCompare(b, undefined, { sensitivity: 'base' })))
    expect(fieldSelect.element.value).toBe('Source')   // a new condition still starts on Source

    const value = wrapper.find('.condition select.source-value')
    expect(value.findAll('option').map(o => o.text())).toEqual(['AD Discovery (DISCOVERY)', 'Privilege Cloud (PRIVCLOUD)', 'Self-Hosted (SELFHOSTED)'])
    await value.setValue('SELFHOSTED')

    await operatorSelect.setValue('In')
    const boxes = wrapper.findAll('.source-values input[type="checkbox"]')
    expect(boxes).toHaveLength(3)
    expect(boxes[2].element.checked).toBe(true)   // the value picked before is kept
    await boxes[1].setValue(true)

    // D-410: a list doesn't fit Contains, so it starts afresh.
    await operatorSelect.setValue('Contains')
    expect(wrapper.find('.condition input[list="progress-rule-sources"]').element.value).toBe('')
    expect(wrapper.findAll('#progress-rule-sources option').map(o => o.attributes('value'))).toEqual(['DISCOVERY', 'PRIVCLOUD', 'SELFHOSTED'])
  })

  // A value from another kind of box (a source code, Yes) isn't carried into a number-of-days box.
  it('changing the field to one with another kind of value box starts the value afresh', async () => {
    const withSource = [{ fieldName: 'Source', kind: 'Text', operators: ['Equals', 'In'] }, ...fields]
    globalThis.fetch = vi.fn((url, init) => {
      if (url === '/api/admin/blueprint-stages') return Promise.resolve(jsonResponse(stages))
      if (url === '/api/admin/progress-rules/fields') return Promise.resolve(jsonResponse(withSource))
      if (url === '/api/admin/progress-rules/sources') return Promise.resolve(jsonResponse(sources))
      if (url === '/api/admin/progress-rules/preview') return Promise.resolve(jsonResponse({ matchCount: 0, accounts: [] }))
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
    const wrapper = mount(ProgressRuleEdit, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const fieldSelect = wrapper.find('.condition select')
    expect(wrapper.find('.condition select.source-value').element.value).toBe('DISCOVERY')
    await fieldSelect.setValue('LastVerified')
    await wrapper.findAll('.condition select')[1].setValue('WithinDays')
    const days = wrapper.find('.condition input[type="number"]')
    expect(days.element.value).toBe('')
    await days.setValue('30')

    await fieldSelect.setValue('AutoManaged')
    expect(wrapper.findAll('.condition select')[2].element.value).toBe('Yes')
    await fieldSelect.setValue('LastVerified')
    await wrapper.findAll('.condition select')[1].setValue('WithinDays')
    expect(wrapper.find('.condition input[type="number"]').element.value).toBe('')
    await wrapper.find('.condition input[type="number"]').setValue('7')

    await wrapper.findAll('button').find(b => b.text() === 'Test').trigger('click')
    await flushPromises()
    const preview = JSON.parse(globalThis.fetch.mock.calls.find(([url]) => url === '/api/admin/progress-rules/preview')[1].body)
    expect(preview.conditions).toEqual([{ fieldName: 'LastVerified', operator: 'WithinDays', value: '7' }])
  })

  // D-410 (a customer's request): changing only the operator starts the value afresh when it no longer fits.
  it('changing only the operator keeps a value that still fits, and starts one that does not afresh', async () => {
    const textField = [{ fieldName: 'Folder', kind: 'Text', operators: ['Equals', 'NotEquals', 'In', 'IsEmpty'] }, { fieldName: 'Source', kind: 'Text', operators: ['Equals', 'In'] }, ...fields]
    globalThis.fetch = vi.fn((url) => {
      if (url === '/api/admin/blueprint-stages') return Promise.resolve(jsonResponse(stages))
      if (url === '/api/admin/progress-rules/fields') return Promise.resolve(jsonResponse(textField))
      if (url === '/api/admin/progress-rules/sources') return Promise.resolve(jsonResponse(sources))
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
    const wrapper = mount(ProgressRuleEdit, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const [fieldSelect, operatorSelect] = wrapper.findAll('.condition select')
    await fieldSelect.setValue('Folder')
    const valueBox = () => wrapper.find('.condition input[type="text"]')
    await valueBox().setValue('Root')
    await operatorSelect.setValue('NotEquals')
    expect(valueBox().element.value).toBe('Root')        // still one value
    await operatorSelect.setValue('In')
    expect(valueBox().element.value).toBe('Root')        // a list of one
    await valueBox().setValue('Root, Apps')
    await operatorSelect.setValue('Equals')
    expect(valueBox().element.value).toBe('')            // a list doesn't fit Equals
    await valueBox().setValue('Root')
    await operatorSelect.setValue('IsEmpty')
    expect(valueBox().exists()).toBe(false)
    await operatorSelect.setValue('Equals')
    expect(valueBox().element.value).toBe('')            // nothing is carried back from Is empty

    // A Source condition back on Equals picks the first source system again.
    await fieldSelect.setValue('Source')
    await operatorSelect.setValue('In')
    await wrapper.findAll('.source-values input[type="checkbox"]')[0].setValue(true)
    await wrapper.findAll('.source-values input[type="checkbox"]')[1].setValue(true)
    await operatorSelect.setValue('Equals')
    expect(wrapper.find('.condition select.source-value').element.value).toBe('DISCOVERY')
  })

  // D-359: when the rules last ran, when each last applied, and what it applied to.
  it('shows when the rules last ran and when each rule last applied', async () => {
    globalThis.fetch = vi.fn(url => {
      if (url === '/api/admin/progress-rules/last-run') return Promise.resolve(jsonResponse({ startedAt: '2026-11-12T02:00:00Z', finishedAt: '2026-11-12T02:00:05Z', changeCount: 5 }))
      return Promise.resolve(jsonResponse([{ ...rule, lastAppliedAt: '2026-11-12T02:00:04Z', lastAppliedCount: 3 }, { ...rule, progressRuleKey: 8, ruleName: 'Never' }]))
    })
    const wrapper = mount(ProgressRules, { global: { plugins: [makeRouter()] } })
    await flushPromises()
    expect(wrapper.find('.last-run').text()).toMatch(/^The rules last ran .+ and changed 5 accounts\.$/)
    const lastApplied = wrapper.findAll('td.last-applied').map(td => td.text())
    expect(lastApplied[0]).toMatch(/, 3 accounts$/)
    expect(lastApplied[1]).toBe('—')
  })

  it('a rule\'s page lists the accounts it changed, linked', async () => {
    const applications = [
      { accountKey: 5, userName: 'root', address: 'host1', accountName: 'root@host1', fromStageName: 'Discovered', toStageName: 'Onboarded to Vault', isArchive: false, appliedAt: '2026-11-12T02:00:04Z' },
      { accountKey: 6, userName: null, address: null, accountName: 'old-key', fromStageName: 'Discovered', toStageName: null, isArchive: true, appliedAt: '2026-11-11T02:00:04Z' }
    ]
    globalThis.fetch = vi.fn(url => {
      if (url === '/api/admin/blueprint-stages') return Promise.resolve(jsonResponse(stages))
      if (url === '/api/admin/progress-rules/fields') return Promise.resolve(jsonResponse(fields))
      if (url === '/api/admin/progress-rules/sources') return Promise.resolve(jsonResponse(sources))
      if (url === '/api/admin/progress-rules') return Promise.resolve(jsonResponse([rule]))
      if (url.startsWith('/api/admin/progress-rules/7/applications')) {
        return Promise.resolve({ ok: true, status: 200, headers: { get: name => (name === 'X-Total-Count' ? '2' : null) }, json: () => Promise.resolve(applications) })
      }
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
    const wrapper = mount(ProgressRuleEdit, { props: { ruleKey: 7 }, global: { plugins: [makeRouter()] } })
    await flushPromises()

    expect(globalThis.fetch.mock.calls.some(([url]) => url.startsWith('/api/admin/progress-rules/7/applications?page=1&pageSize='))).toBe(true)
    const rows = wrapper.findAll('.applied tbody tr').map(tr => tr.findAll('td').map(td => td.text()))
    expect(rows.map(r => r.slice(0, 2))).toEqual([['root host1', 'Discovered to Onboarded to Vault'], ['old-key', 'Archived (was at Discovered)']])
    expect(wrapper.find('.applied a').attributes('href')).toBe('/accounts/5')
  })

  it('keeps a saved Source value that is no longer a source system', async () => {
    const withSource = [{ fieldName: 'Source', kind: 'Text', operators: ['Equals', 'In'] }, ...fields]
    const saved = { ...rule, conditions: [{ fieldName: 'Source', operator: 'In', value: 'selfhosted, OLDFEED' }] }
    globalThis.fetch = vi.fn(url => {
      if (url === '/api/admin/blueprint-stages') return Promise.resolve(jsonResponse(stages))
      if (url === '/api/admin/progress-rules/fields') return Promise.resolve(jsonResponse(withSource))
      if (url === '/api/admin/progress-rules/sources') return Promise.resolve(jsonResponse(sources))
      if (url === '/api/admin/progress-rules') return Promise.resolve(jsonResponse([saved]))
      return Promise.resolve(jsonResponse(null, { ok: false, status: 404 }))
    })
    const wrapper = mount(ProgressRuleEdit, { props: { ruleKey: 7 }, global: { plugins: [makeRouter()] } })
    await flushPromises()

    const options = wrapper.findAll('.source-values label').map(l => l.text())
    expect(options).toEqual(['AD Discovery (DISCOVERY)', 'Privilege Cloud (PRIVCLOUD)', 'Self-Hosted (SELFHOSTED)', 'OLDFEED'])
    const checked = wrapper.findAll('.source-values input').map(i => i.element.checked)
    expect(checked).toEqual([false, false, true, true])   // matched ignoring case
  })

  it('stages: saves a row, moves one, shows a refusal, and adds one at the end', async () => {
    globalThis.fetch = vi.fn((url, init) => {
      if (init?.method === 'DELETE') return Promise.resolve(jsonResponse({ detail: "'Discovered' can't be deleted: new accounts start at it." }, { ok: false, status: 409 }))
      if (init?.method) return Promise.resolve(jsonResponse(null, { status: 204 }))
      return Promise.resolve(jsonResponse(stages))
    })
    const wrapper = mount(BlueprintStages, { global: { plugins: [makeRouter()] } })
    await flushPromises()

    const rows = wrapper.findAll('tbody tr')
    await rows[2].find('input').setValue('In the Vault')
    await rows[2].findAll('button').find(b => b.text() === 'Save').trigger('click')
    await flushPromises()
    const put = globalThis.fetch.mock.calls.find(([url, init]) => url === '/api/admin/blueprint-stages/3' && init?.method === 'PUT')
    expect(JSON.parse(put[1].body)).toEqual({ stageName: 'In the Vault', isStartStage: false, milestone: 'Onboarded' })

    await wrapper.findAll('tbody tr')[1].findAll('button').find(b => b.text() === 'Move up').trigger('click')
    await flushPromises()
    const order = globalThis.fetch.mock.calls.find(([url]) => url === '/api/admin/blueprint-stages/order')
    expect(JSON.parse(order[1].body)).toEqual({ stageKeys: [2, 1, 3] })

    await wrapper.findAll('tbody tr')[0].findAll('button').find(b => b.text() === 'Delete').trigger('click')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe("'Discovered' can't be deleted: new accounts start at it.")

    await wrapper.find('form.add input').setValue('Owner confirmed')
    await wrapper.find('form.add').trigger('submit')
    await flushPromises()
    const post = globalThis.fetch.mock.calls.find(([url, init]) => url === '/api/admin/blueprint-stages' && init?.method === 'POST')
    expect(JSON.parse(post[1].body)).toEqual({ stageName: 'Owner confirmed' })
  })
})
