import { defineStore } from 'pinia'
import { routeQueryFromView } from '../utils/savedViews'

// D-440: the saved views of each list (GET /api/saved-views?list=), and the one the user's list opens with.
async function problem(response) {
  const body = await response.json().catch(() => null)
  return new Error(body?.detail ?? body?.title ?? `Request failed (${response.status})`)
}

export const useSavedViewsStore = defineStore('savedViews', {
  state: () => ({ lists: {} }),
  getters: {
    viewsFor: (state) => (list) => state.lists[list]?.views ?? [],
    defaultKeyFor: (state) => (list) => state.lists[list]?.defaultViewKey ?? null
  },
  actions: {
    async load(list) {
      const response = await fetch(`/api/saved-views?list=${encodeURIComponent(list)}`)
      if (!response.ok) throw await problem(response)
      this.lists[list] = await response.json()
      return this.lists[list]
    },
    // The address query of the user's default view for the list; null when there is none (or it can't be read).
    async defaultQuery(list) {
      try {
        const { views, defaultViewKey } = await this.load(list)
        const view = views.find(v => v.savedViewKey === defaultViewKey)
        return view ? routeQueryFromView(view.query) : null
      } catch {
        return null
      }
    },
    async save(list, { name, query, columns = null, isShared }) {
      const response = await fetch('/api/saved-views', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ list, name, query, columns, isShared })
      })
      if (!response.ok) throw await problem(response)
      const view = await response.json()
      await this.load(list)
      return view
    },
    async update(view, changes) {
      const body = { list: view.list, name: view.name, query: view.query, columns: view.columns, isShared: view.isShared, ...changes }
      const response = await fetch(`/api/saved-views/${view.savedViewKey}`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
      })
      if (!response.ok) throw await problem(response)
      await this.load(view.list)
    },
    async remove(view) {
      const response = await fetch(`/api/saved-views/${view.savedViewKey}`, { method: 'DELETE' })
      if (!response.ok) throw await problem(response)
      await this.load(view.list)
    },
    async setDefault(list, savedViewKey) {
      const response = await fetch('/api/saved-views/default', {
        method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ list, savedViewKey })
      })
      if (!response.ok) throw await problem(response)
      await this.load(list)
    }
  }
})
