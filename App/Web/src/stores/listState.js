import { defineStore } from 'pinia'

// UI review W2-2: the last filter/sort/page a list page was showing, by route name, so the places that lead back to
// a list (a Save or Cancel on a detail page, the breadcrumb) return to the same view instead of an unfiltered page 1.
// Kept in memory only: a reload of the app starts clean, and so does opening the list from the menu.
export const useListStateStore = defineStore('listState', {
  // D-425: orders holds the keys of the rows a list last showed, in its order, for Previous and Next on a record's page.
  state: () => ({ queries: {}, orders: {} }),
  getters: {
    /** The remembered query for a list's route name; {} when there is none. */
    queryFor: (state) => (routeName) => ({ ...(state.queries[routeName] ?? {}) }),
    /** The keys the list last showed, as strings, in its order; [] when there are none. */
    orderFor: (state) => (routeName) => state.orders[routeName] ?? []
  },
  actions: {
    remember(routeName, query) {
      this.queries[routeName] = { ...query }
    },
    rememberOrder(routeName, keys) {
      this.orders[routeName] = keys.map(String)
    },
    forget(routeName) {
      delete this.queries[routeName]
    }
  }
})
