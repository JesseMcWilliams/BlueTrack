<script setup>
// D-441: choose and order a list's columns. Each column has a box to show it and Move up / Move down; the first
// column (the record's name) always shows first. Reset shows every column in the list's own order. Exports keep every
// column whatever is chosen here.
import { ref, computed } from 'vue'
import { useI18n } from 'vue-i18n'

const props = defineProps({
  // useListColumns(): { all, fixed, visible, setColumns, reset }
  columns: { type: Object, required: true }
})

const { t } = useI18n()
// The boxes are in the page only while it's open, so their names (the column names) don't repeat the page's own labels.
const open = ref(false)

// The shown columns in their order, then the hidden ones in the list's order.
const rows = computed(() => {
  const shown = props.columns.visible.value
  const hidden = props.columns.all.filter(c => !shown.includes(c.key)).map(c => c.key)
  return [...shown, ...hidden].map(key => ({ ...props.columns.all.find(c => c.key === key), shown: shown.includes(key) }))
})
const label = column => t(column.labelKey)

function toggle(key) {
  const shown = props.columns.visible.value
  props.columns.setColumns(shown.includes(key) ? shown.filter(k => k !== key) : [...shown, key])
}

function move(key, step) {
  const shown = [...props.columns.visible.value]
  const from = shown.indexOf(key)
  const to = from + step
  if (from < 1 || to < 1 || to >= shown.length) return
  ;[shown[from], shown[to]] = [shown[to], shown[from]]
  props.columns.setColumns(shown)
}
</script>

<template>
  <details class="column-chooser" @toggle="open = $event.target.open">
    <summary>{{ t('common.columnChooser.summary') }}</summary>
    <template v-if="open">
    <ol class="column-chooser-list">
      <li v-for="(column, index) in rows" :key="column.key">
        <label>
          <input type="checkbox" :checked="column.shown" :disabled="column.key === columns.fixed" @change="toggle(column.key)" />
          {{ label(column) }}
        </label>
        <template v-if="column.shown && column.key !== columns.fixed">
          <button type="button" :disabled="index <= 1" :aria-label="t('common.columnChooser.moveUp', { name: label(column) })" @click="move(column.key, -1)">↑</button>
          <button type="button" :disabled="index >= columns.visible.value.length - 1" :aria-label="t('common.columnChooser.moveDown', { name: label(column) })" @click="move(column.key, 1)">↓</button>
        </template>
      </li>
    </ol>
    <button type="button" @click="columns.reset()">{{ t('common.columnChooser.reset') }}</button>
    <p class="hint">{{ t('common.columnChooser.note') }}</p>
    </template>
  </details>
</template>

<style scoped>
.column-chooser-list { list-style: none; padding: 0; margin: var(--space-1, 0.25rem) 0; }
.column-chooser-list li { display: flex; gap: var(--space-1, 0.25rem); align-items: center; }
.column-chooser-list button { padding: 0 0.4em; }
</style>
