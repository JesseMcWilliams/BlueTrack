import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ScopeFilters from './ScopeFilters.vue'

// D-438: the dashboard's filters: chips for what the address chose (Safes named by the options call), Remove, the
// owner box, and Clear filters.
const options = {
  applications: [{ applicationKey: 5, applicationName: 'Payroll', applicationCode: 'PAY' }, { applicationKey: 6, applicationName: 'HR', applicationCode: 'HR' }],
  businessUnits: ['Sales, East', 'Ops'],
  safes: [{ safeKey: 7, safeName: 'LIN_Web' }]
}

function mountWith(scope) {
  globalThis.fetch = vi.fn(url => Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(url.startsWith('/api/reports/scope-filter-options') ? options : []) }))
  return mount(ScopeFilters, { props: { modelValue: scope, 'onUpdate:modelValue': value => wrapper.setProps({ modelValue: value }) } })
}
let wrapper

describe('ScopeFilters.vue', () => {
  afterEach(() => vi.restoreAllMocks())

  it('shows the chosen values by name, asking the options call to name the Safes', async () => {
    wrapper = mountWith({ application: [5], businessUnit: ['Ops'], safe: [7], owner: 'smith' })
    await flushPromises()
    expect(globalThis.fetch.mock.calls[0][0]).toBe('/api/reports/scope-filter-options?safe=7')
    expect(wrapper.text()).toContain('Payroll (PAY)')
    expect(wrapper.text()).toContain('Ops')
    expect(wrapper.text()).toContain('LIN_Web')
    expect(wrapper.find('input[maxlength="300"]').element.value).toBe('smith')
    expect(wrapper.text()).toContain('Filtered:')
  })

  it('Remove drops one value; Clear filters drops them all', async () => {
    wrapper = mountWith({ application: [5, 6], businessUnit: [], safe: [], owner: '' })
    await flushPromises()
    await wrapper.findAll('.multi-picker-chip').find(c => c.text().startsWith('HR')).find('button').trigger('click')
    expect(wrapper.emitted('update:modelValue').at(-1)[0]).toEqual({ application: [5], businessUnit: [], safe: [], owner: '' })

    await wrapper.findAll('button').find(b => b.text() === 'Clear filters').trigger('click')
    expect(wrapper.emitted('update:modelValue').at(-1)[0]).toEqual({ application: [], businessUnit: [], safe: [], owner: '' })
  })

  it('on the Accounts list it has no owner box and no Filtered line', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve({ ok: true, status: 200, json: () => Promise.resolve(options) }))
    const w = mount(ScopeFilters, { props: { modelValue: { application: [5], businessUnit: [], safe: [], owner: '' }, accountsOnly: true } })
    await flushPromises()
    expect(w.find('input[type="text"][maxlength="300"]').exists()).toBe(false)
    expect(w.text()).not.toContain('Filtered:')
  })
})
