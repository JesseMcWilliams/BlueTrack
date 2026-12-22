// D-441: a list's columns as the user chose them (stores/listColumns). `all` is every column the list has, in its
// default order: { key, labelKey, sortable }; the first is the record's name and always shows first. Keys the list
// no longer has are dropped; a list with no choice shows every column.
import { computed } from 'vue'
import { useListColumnsStore } from '../stores/listColumns'

export function useListColumns(list, all) {
  const store = useListColumnsStore()
  const known = new Map(all.map(column => [column.key, column]))
  const fixed = all[0].key

  const visible = computed(() => {
    const chosen = store.columnsFor(list)
    if (!chosen) return all.map(column => column.key)
    const keys = chosen.filter(key => known.has(key) && key !== fixed)
    return [fixed, ...new Set(keys)]
  })
  const visibleColumns = computed(() => visible.value.map(key => known.get(key)))
  const shows = key => visible.value.includes(key)

  function setColumns(keys) {
    const kept = (keys ?? []).filter(key => known.has(key) && key !== fixed)
    return store.save(list, [fixed, ...new Set(kept)])
  }

  return { all, fixed, visible, visibleColumns, shows, setColumns, reset: () => store.reset(list) }
}
