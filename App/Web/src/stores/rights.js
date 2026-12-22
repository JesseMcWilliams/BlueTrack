import { defineStore } from 'pinia'
import { useThemeStore } from './theme'
import { usePageSizeStore } from './pageSize'
import { useListColumnsStore } from './listColumns'
import { useLocaleStore } from './locale'
import { t } from '../i18n'

// Backs frontend permission-aware UI: hides/disables controls a user can't
// use, mirroring the API's real [Authorize(Policy = Permissions.X)] gates
// (App/Api/Auth/Permissions.cs) rather than duplicating a second copy of
// the permission catalog here. This is presentation only -- the API is the
// actual enforcement point regardless of what this store says.
export const useRightsStore = defineStore('rights', {
  state: () => ({
    userKey: null,
    displayName: null,
    roleNames: [],
    permissionNames: [],
    loaded: false,
    loading: false,
    error: null,
    // D-100: null until load() resolves, then true/false -- distinct from
    // `error`, since a 401 here is an expected, meaningful state (not
    // authenticated yet), not a failure to report as an error banner.
    authenticated: null,
    // D-209: minutes without activity before the SPA signs out (useIdleSignOut).
    idleTimeoutMinutes: null,
    // D-303: where the last Reload My Rights took the groups from (Directory, DirectoryUnavailable, WindowsSignIn, SignIn).
    groupSource: null,
    // D-429: false when the user sees only the Safes they can list in the Vault (scopedSafeCount of them).
    seesAllData: true,
    scopedSafeCount: null,
    _loadPromise: null
  }),
  getters: {
    hasPermission: (state) => (name) => state.permissionNames.includes(name)
  },
  actions: {
    // Vue mounts children before parents, so a child route's onMounted can
    // run before App.vue's own onMounted (which calls this) -- callers that
    // need permissions before rendering should await ensureLoaded() rather
    // than assume some ancestor already populated the store. Dedupes
    // concurrent callers onto one in-flight fetch instead of one each.
    ensureLoaded() {
      if (this.loaded) return Promise.resolve()
      if (!this._loadPromise) this._loadPromise = this.load()
      return this._loadPromise
    },
    async load() {
      this.loading = true
      this.error = null
      try {
        // D-205: ask first, without risking a 401. A 401 from /api/me makes the
        // browser answer the Windows challenge silently, so only call it when
        // there's already a session, or Windows sign-in is wanted (the default,
        // or chosen via /login/windows). Otherwise the sign-in page takes over.
        // On a direct SSO address (/login/oidc, /login/saml) never try Windows either:
        // App.vue loads rights on every page, and a browser that doesn't sign in to
        // this site silently showed a Windows prompt over the SSO redirect (found live
        // 2026-10-13).
        const ssoAddress = /^\/login\/(oidc|saml)\/?$/i.test(window.location.pathname)
        const sessionResponse = await fetch('/api/auth/session')
        if (sessionResponse.ok) {
          const session = await sessionResponse.json()
          this.idleTimeoutMinutes = session.idleTimeoutMinutes ?? null
          if (!session.authenticated && (!session.windows || ssoAddress)) {
            this.authenticated = false
            this.loaded = true
            return
          }
        }
        const response = await fetch('/api/me')
        if (response.status === 401) {
          this.authenticated = false
          this.loaded = true
          return
        }
        if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
        const data = await response.json()
        this.userKey = data.userKey
        this.displayName = data.displayName
        this.roleNames = data.roleNames
        this.permissionNames = data.permissionNames
        this.seesAllData = data.seesAllData ?? true
        this.scopedSafeCount = data.scopedSafeCount ?? null
        this.authenticated = true
        this.loaded = true
        useThemeStore().loadFromServer(data.preferences)
        usePageSizeStore().loadFromServer(data.preferences)
        useListColumnsStore().loadFromServer(data.preferences)   // D-441
        useLocaleStore().loadFromServer(data.preferences)
      } catch (err) {
        this.error = err.message
      } finally {
        this.loading = false
        this._loadPromise = null
      }
    },
    // Self-service "Reload My Rights" (D-14) -- re-resolves group membership
    // and permissions live. See PermissionClaimsTransformation's own
    // comment: every request is already a live resolution (no session cache
    // exists yet), so this doesn't change server-side behavior, but it does
    // give the user a fresh, explicit result after they know they were just
    // added to a new group, without waiting for anything to expire.
    async reload() {
      this.loading = true
      this.error = null
      try {
        const response = await fetch('/api/me/reload-rights', { method: 'POST' })
        if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
        const data = await response.json()
        this.roleNames = data.roleNames
        this.permissionNames = data.permissionNames
        this.groupSource = data.groupSource ?? null
      } catch (err) {
        this.error = err.message
      } finally {
        this.loading = false
      }
    }
  }
})
