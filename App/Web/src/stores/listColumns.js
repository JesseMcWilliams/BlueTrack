import { defineStore } from 'pinia'

// D-441: the columns each user chose for a list (Accounts, Safes, Risk Exceptions, Targets, Access Groups), in order,
// kept as the preference Columns.<list> (a JSON array of column keys; web.user_preference, D-93). Read from /api/me's
// preferences (rights store), like the page size; a list with none shows every column.
const PREFIX = 'Columns.'

export const useListColumnsStore = defineStore('listColumns', {
  state: () => ({ byList: {} }),
  getters: {
    columnsFor: (state) => (list) => state.byList[list] ?? null
  },
  actions: {
    loadFromServer(preferences) {
      for (const [key, value] of Object.entries(preferences ?? {})) {
        if (!key.startsWith(PREFIX)) continue
        try {
          const keys = JSON.parse(value)
          if (Array.isArray(keys)) this.byList[key.slice(PREFIX.length)] = keys.map(String)
        } catch {
          // A value that isn't a list of keys is ignored: the list shows every column.
        }
      }
    },
    // Shows the columns at once and keeps them; true when the server kept them.
    async save(list, keys) {
      this.byList[list] = [...keys]
      try {
        const response = await fetch(`/api/me/preferences/${PREFIX}${list}`, {
          method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ value: JSON.stringify(keys) })
        })
        return response.ok
      } catch {
        return false
      }
    },
    async reset(list) {
      delete this.byList[list]
      try {
        return (await fetch(`/api/me/preferences/${PREFIX}${list}`, { method: 'DELETE' })).ok
      } catch {
        return false
      }
    }
  }
})
