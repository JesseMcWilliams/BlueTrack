import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import DirectoryOwnerField from './DirectoryOwnerField.vue'
import Combobox from './Combobox.vue'

// D-436: the owner field -- text, a directory picker, and where the owner stands.

function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

function mountField(props = {}) {
  return mount(DirectoryOwnerField, { props: { label: 'Owner:', name: '', personKey: null, ...props } })
}

describe('DirectoryOwnerField.vue (D-436)', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('shows a directory owner, and typing new text drops the link', async () => {
    const wrapper = mountField({ name: 'Jane Smith', personKey: 5, state: 'Active', upn: 'jane@corp.example.com' })
    expect(wrapper.text()).toContain('In the directory: jane@corp.example.com')

    await wrapper.find('input[type=text]').setValue('Someone else')
    expect(wrapper.emitted('update:name').at(-1)).toEqual(['Someone else'])
    expect(wrapper.emitted('update:personKey').at(-1)).toEqual([null])
    expect(wrapper.text()).toContain('Not linked to the directory')
  })

  it('warns when the owner is disabled or gone in the directory', () => {
    expect(mountField({ name: 'Jane', personKey: 5, state: 'Disabled' }).find('.status-bad').text()).toContain('Disabled in the directory')
    expect(mountField({ name: 'Jane', personKey: 5, state: 'NotFound' }).find('.status-bad').text()).toContain('No longer found')
  })

  it('picking a person stores them and fills the name, the email and the key', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve(jsonResponse({
      directoryPersonKey: 12, name: 'Jane Smith', email: 'jane@example.com', userPrincipalName: 'jane@corp.example.com', directoryState: 'Active'
    })))
    const wrapper = mountField({ email: '', emailLabel: 'Owner Email:' })
    wrapper.findComponent(Combobox).vm.$emit('select', { domainName: 'corp.example.com', samAccountName: 'jsmith', displayName: 'Jane Smith' })
    await flushPromises()

    const [url, init] = globalThis.fetch.mock.calls[0]
    expect(url).toBe('/api/directory/people/select')
    expect(JSON.parse(init.body)).toEqual({ domainName: 'corp.example.com', samAccountName: 'jsmith' })
    expect(wrapper.emitted('update:name').at(-1)).toEqual(['Jane Smith'])
    expect(wrapper.emitted('update:email').at(-1)).toEqual(['jane@example.com'])
    expect(wrapper.emitted('update:personKey').at(-1)).toEqual([12])
    expect(wrapper.text()).toContain('In the directory: jane@corp.example.com')

    // Editing the email afterwards drops the link too.
    await wrapper.find('input[type=email]').setValue('other@example.com')
    expect(wrapper.emitted('update:personKey').at(-1)).toEqual([null])
  })

  it('says why the directory cannot be searched', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve(jsonResponse({ people: [], failedDomains: [], noDomains: true })))
    const wrapper = mountField()
    await expect(wrapper.findComponent(Combobox).props('search')('ja')).rejects.toThrow('No AD domain has Use for integration on')
    await flushPromises()
    expect(wrapper.find('.status-bad').text()).toContain('No AD domain has Use for integration on')   // visible, not only announced
  })

  it('has no picker when the field is locked', () => {
    expect(mountField({ disabled: true }).findComponent(Combobox).exists()).toBe(false)
  })
})
