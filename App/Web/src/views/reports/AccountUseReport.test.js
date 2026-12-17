import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import AccountUseReport from './AccountUseReport.vue'
import { formatDate } from '../../utils/formatDate'

// D-390: Reports > Logon and Reconcile Accounts.
function jsonResponse(body, { ok = true, status = 200 } = {}) {
  return { ok, status, headers: { get: () => null }, json: () => Promise.resolve(body) }
}

const router = () => createRouter({
  history: createMemoryHistory(),
  routes: [{ path: '/', component: { template: '<div />' } }, { path: '/accounts/:accountKey', name: 'account-progress-detail', component: { template: '<div />' } }]
})

describe('AccountUseReport.vue', () => {
  afterEach(() => vi.restoreAllMocks())

  it('lists each logon or reconcile account with its uses and CPM health, linking a tracked one', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve(jsonResponse([
      { accountKey: 7, cyberArkName: 'Unix\\root-rec', userName: 'root-rec', address: 'host1', safeName: 'Unix', hasPage: true, isDeleted: false,
        logonUses: 0, reconcileUses: 12, usingSafes: 'Unix, Web', cpmStatus: 'failure', cpmFailureSince: '2026-12-01T02:00:00',
        lastVerifiedDate: '2026-11-30T00:00:00', lastReconciledDate: null, lastCPMModifiedDate: null },
      { accountKey: null, cyberArkName: 'Gone Safe\\adm', hasPage: false, isDeleted: false, logonUses: 2, reconcileUses: 0, usingSafes: 'Win' }
    ])))
    const wrapper = mount(AccountUseReport, { global: { plugins: [router()] } })
    await flushPromises()

    expect(globalThis.fetch).toHaveBeenCalledWith('/api/reports/account-use')
    const rows = wrapper.findAll('tbody tr').map(tr => tr.findAll('td').map(td => td.text()))
    expect(rows[0]).toEqual(['root-rec', 'host1', 'Unix', '0', '12', 'Unix, Web', `failure since ${formatDate('2026-12-01')}`, formatDate('2026-11-30'), '', ''])
    expect(rows[1].slice(0, 6)).toEqual(['Gone Safe\\adm (not in BlueTrack)', '', '', '2', '0', 'Win'])
    const links = wrapper.findAll('tbody a')
    expect(links).toHaveLength(1)
    expect(links[0].attributes('href')).toBe('/accounts/7')
  })

  it('says when no account is used this way', async () => {
    globalThis.fetch = vi.fn(() => Promise.resolve(jsonResponse([])))
    const wrapper = mount(AccountUseReport, { global: { plugins: [router()] } })
    await flushPromises()
    expect(wrapper.text()).toContain("No account is used as another account's logon or reconcile account.")
  })
})
