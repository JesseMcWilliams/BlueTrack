<script setup>
// D-438: several values for one filter (the dashboard's Applications, business units, Safes). Each chosen value is a
// chip with a Remove button; the Combobox (D-225) beside them finds another, and picking it adds a chip and empties
// the box for the next one. v-model is the list of chosen items (objects the parent's search returns).
import { ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import Combobox from './Combobox.vue'

const { t } = useI18n()

const props = defineProps({
  // The filter's visible name, e.g. "Application:".
  label: { type: String, required: true },
  // async (text) => items[]: the items to offer; the chosen ones are left out here.
  search: { type: Function, required: true },
  itemKey: { type: Function, required: true },
  itemLabel: { type: Function, required: true },
  minLength: { type: Number, default: 1 },
  // The add box's accessible name, e.g. "Add an Application".
  addLabel: { type: String, required: true }
})
const model = defineModel({ type: Array, default: () => [] })

const uid = useId()
const labelId = `multipicker-${uid}`
const box = ref(null)

async function searchUnchosen(text) {
  const chosen = new Set(model.value.map(props.itemKey))
  return (await props.search(text)).filter(item => !chosen.has(props.itemKey(item)))
}

function add(item) {
  if (!model.value.some(chosen => props.itemKey(chosen) === props.itemKey(item))) model.value = [...model.value, item]
  box.value?.clear()
}

function remove(item) {
  model.value = model.value.filter(chosen => props.itemKey(chosen) !== props.itemKey(item))
}
</script>

<template>
  <div class="multi-picker" role="group" :aria-labelledby="labelId">
    <span :id="labelId" class="field-label-text">{{ label }}</span>
    <ul v-if="model.length" class="multi-picker-chosen">
      <li v-for="item in model" :key="itemKey(item)" class="multi-picker-chip">
        {{ itemLabel(item) }}
        <button type="button" :aria-label="t('shell.multiPicker.remove', { name: itemLabel(item) })" @click="remove(item)">×</button>
      </li>
    </ul>
    <Combobox
      ref="box"
      :label="addLabel"
      :search="searchUnchosen"
      :item-key="itemKey"
      :item-label="itemLabel"
      :min-length="minLength"
      :placeholder="addLabel"
      @select="add"
    />
  </div>
</template>

<style scoped>
.multi-picker-chosen { display: flex; flex-wrap: wrap; gap: var(--space-1); list-style: none; margin: var(--space-1) 0; padding: 0; }
.multi-picker-chip { border: 1px solid currentColor; border-radius: 1em; padding: 0 0.25em 0 0.6em; }
.multi-picker-chip button { border: none; background: none; cursor: pointer; padding: 0 0.3em; }
</style>
