<script setup>
// D-409: a Target's or an Access Group's tags. Each tag shows as a chip with a Remove button; type one (suggested from the
// tags already used, through a <datalist>) and press Add or Enter. A comma also separates tags, so pasting "DC, ESX"
// adds both. Case is ignored when comparing, as the API does. v-model is the list of tags.
import { ref, computed, useId } from 'vue'
import { useI18n } from 'vue-i18n'

const MAX_LENGTH = 50
const MAX_TAGS = 20

const props = defineProps({
  modelValue: { type: Array, default: () => [] },
  /** Tag names already in use, offered as suggestions. */
  suggestions: { type: Array, default: () => [] },
  label: { type: String, required: true }
})
const emit = defineEmits(['update:modelValue'])
const { t } = useI18n()

const id = useId()
const typed = ref('')
const problem = ref('')

const has = (tag) => props.modelValue.some(existing => existing.toLowerCase() === tag.toLowerCase())
const offered = computed(() => props.suggestions.filter(tag => !has(tag)))

function add() {
  problem.value = ''
  const next = [...props.modelValue]
  for (const part of typed.value.split(',')) {
    const tag = part.trim().replace(/\s+/g, ' ')
    if (!tag || next.some(existing => existing.toLowerCase() === tag.toLowerCase())) continue
    if (tag.length > MAX_LENGTH) { problem.value = t('shell.tagInput.tooLong', { max: MAX_LENGTH }); return }
    if (next.length >= MAX_TAGS) { problem.value = t('shell.tagInput.tooMany', { max: MAX_TAGS }); return }
    // The spelling already used, when it differs only in case.
    next.push(props.suggestions.find(s => s.toLowerCase() === tag.toLowerCase()) ?? tag)
  }
  typed.value = ''
  emit('update:modelValue', next)
}

function remove(tag) {
  emit('update:modelValue', props.modelValue.filter(existing => existing !== tag))
}
</script>

<template>
  <div class="tag-input">
    <span class="field-label-text" :id="`${id}-label`">{{ label }}</span>
    <ul v-if="modelValue.length" class="tag-chips" :aria-labelledby="`${id}-label`">
      <li v-for="tag in modelValue" :key="tag" class="tag-chip">
        {{ tag }}
        <button type="button" :aria-label="t('shell.tagInput.remove', { tag })" @click="remove(tag)">×</button>
      </li>
    </ul>
    <p v-else class="tag-none">{{ t('shell.tagInput.none') }}</p>
    <span class="tag-add">
      <input v-model="typed" :list="`${id}-suggestions`" :maxlength="MAX_LENGTH * 4" :aria-label="t('shell.tagInput.newTag', { label })"
             :placeholder="t('shell.tagInput.placeholder')" @keydown.enter.prevent="add" />
      <datalist :id="`${id}-suggestions`">
        <option v-for="tag in offered" :key="tag" :value="tag" />
      </datalist>
      <button type="button" :disabled="!typed.trim()" @click="add">{{ t('shell.tagInput.add') }}</button>
    </span>
    <p v-if="problem" role="alert">{{ problem }}</p>
  </div>
</template>

<style scoped>
.tag-chips {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1);
  list-style: none;
  margin: var(--space-1) 0;
  padding: 0;
}
.tag-chip {
  border: 1px solid currentColor;
  border-radius: 1em;
  padding: 0 0.25em 0 0.6em;
}
.tag-chip button {
  border: none;
  background: none;
  cursor: pointer;
  padding: 0 0.3em;
}
.tag-none {
  margin: var(--space-1) 0;
}
</style>
