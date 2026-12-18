import { describe, it, expect } from 'vitest'
import { mount } from '@vue/test-utils'
import TagInput from './TagInput.vue'

// D-409: the tag editor on a Target's and an Access Group's page.
function mountTags(modelValue = [], suggestions = ['DC', 'ESX']) {
  const wrapper = mount(TagInput, {
    props: { modelValue, suggestions, label: 'Tags:', 'onUpdate:modelValue': (value) => wrapper.setProps({ modelValue: value }) }
  })
  return wrapper
}

const chips = (wrapper) => wrapper.findAll('.tag-chip').map(chip => chip.text().replace('×', '').trim())

describe('TagInput.vue', () => {
  it('says there are no tags, and adds one typed with Enter', async () => {
    const wrapper = mountTags()
    expect(wrapper.text()).toContain('No tags.')
    const input = wrapper.get('input')
    await input.setValue('  Web   tier ')
    await input.trigger('keydown', { key: 'Enter' })
    expect(chips(wrapper)).toEqual(['Web tier'])
    expect(input.element.value).toBe('')
  })

  it('adds several separated by commas, skipping one it has (case ignored), in the spelling already used', async () => {
    const wrapper = mountTags(['Prod'])
    await wrapper.get('input').setValue('dc, prod,ESX,, new')
    await wrapper.get('button:not([aria-label])').trigger('click')
    expect(chips(wrapper)).toEqual(['Prod', 'DC', 'ESX', 'new'])
  })

  it('removes a tag with its button, named for the tag', async () => {
    const wrapper = mountTags(['DC', 'ESX'])
    await wrapper.get('button[aria-label="Remove tag DC"]').trigger('click')
    expect(chips(wrapper)).toEqual(['ESX'])
  })

  it('suggests only the tags it does not have yet', () => {
    const wrapper = mountTags(['DC'])
    expect(wrapper.findAll('datalist option').map(o => o.attributes('value'))).toEqual(['ESX'])
  })

  it('refuses a tag that is too long', async () => {
    const wrapper = mountTags()
    await wrapper.get('input').setValue('x'.repeat(51))
    await wrapper.get('input').trigger('keydown', { key: 'Enter' })
    expect(chips(wrapper)).toEqual([])
    expect(wrapper.get('[role="alert"]').text()).toBe('A tag can be at most 50 characters.')
  })
})
