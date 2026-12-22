import { describe, it, expect, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { h } from 'vue'
import { createRouter, createMemoryHistory, RouterView } from 'vue-router'
import { createPinia, setActivePinia } from 'pinia'
import ReportsHub from './ReportsHub.vue'
import { useRightsStore } from '../../stores/rights'

// D-220: the reports are listed in a column on the left (as on the Admin
// hub), each permission-gated report shown only to holders of its permission.
const names = [
  'reports-overdue-worklist', 'reports-stage-status-summary', 'reports-reconciliation-review',
  'reports-possible-matches', 'reports-unresolved-entitlement-members', 'reports-cpm-health', 'reports-account-use', 'reports-cyberark-applications', 'reports-risk-score',
  'reports-risk-exception-sod', 'reports-discovered-accounts', 'reports-pending-accounts', 'reports-dna-accounts', 'reports-decom-safes',
  'reports-decom-accounts', 'reports-kpi-summary', 'reports-trends', 'reports-goals', 'reports-safe-access', 'reports-safe-administrators'
]

async function mountHub(permissionNames) {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [{
      path: '/reports',
      component: ReportsHub,
      children: names.map(name => ({ path: name, name, component: { template: `<p class="report">${name}</p>` } }))
    }]
  })
  await router.push('/reports/reports-kpi-summary')
  useRightsStore().$patch({ loaded: true, authenticated: true, permissionNames })
  // Rendered through the app's own router-view, so the hub's router-view shows the open report.
  return mount({ render: () => h(RouterView) }, { global: { plugins: [router] } })
}

const links = wrapper => wrapper.findAll('nav a').map(a => a.text())

describe('ReportsHub.vue', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
  })

  it('lists every report, in order, in a labelled column beside the report', async () => {
    const wrapper = await mountHub(['ViewDashboard', 'ConfirmReconciliation', 'ViewRiskReport', 'ViewRiskExceptionSodReport', 'ViewDiscoveredAccounts'])
    const nav = wrapper.get('nav.reports-subnav')

    expect(nav.attributes('aria-label')).toBe('Reports')
    // D-330: in four titled groups.
    expect(links(wrapper)).toEqual([
      'Overdue / At-Risk', 'Stage/Status Summary', 'KPI Summary', 'Trends', 'Goals',
      'Reconciliation Review', 'Possible Account Matches', 'Unresolved Entitlement Members', 'Discovered Accounts', 'Pending Accounts', 'DNA Accounts',
      'Risk Score', 'Risk Exception SoD', 'Safe Access', 'Safe Administrators', 'CyberArk Applications', 'CPM Health',
      'Logon and Reconcile Accounts', 'Safes Flagged for Deletion', 'Accounts Flagged for Deletion'
    ])
    const groups = wrapper.findAll('nav [role="group"]')
    expect(groups.map(g => g.get('.hub-subnav-group-title').text())).toEqual(['Progress', 'Reconciliation and discovery', 'Risk and access', 'Decommission'])
    expect(groups[0].attributes('aria-labelledby')).toBe(groups[0].get('.hub-subnav-group-title').attributes('id'))
    // The column and the report sit side by side, as on the Admin hub.
    expect(wrapper.get('.reports-layout').element.children[0]).toBe(nav.element)
    expect(wrapper.get('.reports-content').text()).toContain('reports-kpi-summary')
  })

  it('hides the reports whose permission the user lacks', async () => {
    const wrapper = await mountHub(['ViewDashboard'])

    expect(links(wrapper)).toEqual([
      'Overdue / At-Risk', 'Stage/Status Summary', 'KPI Summary', 'Trends', 'Goals', 'Unresolved Entitlement Members',
      'Safe Access', 'Safe Administrators', 'CyberArk Applications', 'CPM Health', 'Logon and Reconcile Accounts',
      'Safes Flagged for Deletion', 'Accounts Flagged for Deletion'
    ])
  })

  it('leaves out a group with no report the user may open (D-330)', async () => {
    const wrapper = await mountHub(['ViewRiskReport'])

    expect(wrapper.findAll('.hub-subnav-group-title').map(g => g.text())).toEqual(['Risk and access'])
  })

  it('shows a user without ViewDashboard only the reports their own permission opens (D-305)', async () => {
    const wrapper = await mountHub(['ViewRiskReport', 'ViewAuditLog'])

    expect(links(wrapper)).toEqual(['Risk Score'])
  })

  it('marks the open report as the current page', async () => {
    const wrapper = await mountHub(['ViewDashboard'])
    const current = wrapper.findAll('nav a').filter(a => a.attributes('aria-current') === 'page')

    expect(current.map(a => a.text())).toEqual(['KPI Summary'])
  })
})
