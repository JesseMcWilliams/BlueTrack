<script setup>
// Calls GET /api/reports/kpi-summary (ReportsController, D-143) -- five
// nested account counts (Total >= In Scope >= Onboarded >= Managed >=
// Compliant), rendered here as the four requested ratios. "In scope" means
// not currently excluded via an active Risk Accepted / Excluded exception
// (D-19/D-59); Onboarded/Managed are Blueprint stage thresholds; Compliant
// requires both the final stage and status Complete specifically.
import { ref, computed, onMounted } from 'vue'
import { formatCount } from '../../utils/formatCount'
import { formatUtcDateTime, formatPercent } from '../../utils/formatLocale'
import ReportExportButtons from '../../components/ReportExportButtons.vue'
import ScopeFilters from '../../components/ScopeFilters.vue'
import KpiCompareSelect from '../../components/KpiCompareSelect.vue'
import { useRouteScope } from '../../composables/useRouteScope'
import { useRouteChoice } from '../../composables/useRouteChoice'
import { withScope, scopeQuery, isScopeEmpty } from '../../utils/scopeFilter'
import { COMPARE_KEY, COMPARE_CHOICES, COMPARE_DEFAULT, compareDays, withCompare, pointsChange, formatSignedCount, formatPoints, formatSnapshotDate } from '../../utils/kpiCompare'
import { useI18n } from 'vue-i18n'

const { t } = useI18n()

const summary = ref(null)
const asOf = ref(null) // UI review W7-3: when these numbers were read
const error = ref(null)
const loading = ref(true)
// D-438: the dashboard's filters, in the address; the counts, links and export follow them.
const scope = useRouteScope(load)
const filtered = computed(() => !isScopeEmpty(scope.value))
const accountsLink = kpi => ({ name: 'account-progress-list', query: { kpi, ...scopeQuery(scope.value) } })
// D-438 (step 14b): the comparison with an earlier snapshot (7 days by default) and the breakdown, both in the address.
const compare = useRouteChoice(COMPARE_KEY, COMPARE_CHOICES, COMPARE_DEFAULT, load)
const by = useRouteChoice('by', ['application', 'businessUnit'], 'application', loadBreakdown)
const breakdown = ref([])
const breakdownError = ref(null)

onMounted(load)

async function load() {
  loading.value = true
  error.value = null
  try {
    const [response] = await Promise.all([
      fetch(withScope(withCompare('/api/reports/kpi-summary', compare.value), scope.value)),
      loadBreakdown()
    ])
    if (!response.ok) {
      throw new Error(t('common.requestFailed', { status: response.status }))
    }
    summary.value = await response.json()
    asOf.value = new Date()
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
}

async function loadBreakdown() {
  breakdownError.value = null
  try {
    const response = await fetch(withScope(`/api/reports/kpi-breakdown?by=${by.value}`, scope.value))
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    breakdown.value = await response.json()
  } catch (err) {
    breakdown.value = []
    breakdownError.value = err.message
  }
}

// A breakdown row's accounts: the page's filters with that Application or business unit in place of the chosen ones.
function groupLink(row) {
  const groupScope = by.value === 'application'
    ? { ...scope.value, application: [Number(row.key)] }
    : { ...scope.value, businessUnit: [row.key] }
  return { name: 'account-progress-list', query: { kpi: 'total', ...scopeQuery(groupScope) } }
}
const groupName = row => row.key === null
  ? (by.value === 'application' ? t('reports.kpiSummary.noApplication') : t('reports.kpiSummary.noBusinessUnit'))
  : (row.name ?? row.key)
const comparison = computed(() => summary.value?.comparison ?? null)

// D-294: the fraction, formatted by formatPercent in the viewer's format.
function pct(numerator, denominator) {
  if (!denominator) return null
  return numerator / denominator
}

const kpis = computed(() => {
  if (!summary.value) return []
  const s = summary.value
  return [
    // D-326: everything discovered has no list of its own on Accounts (much of it isn't tracked), so it isn't a link.
    // D-438: untracked accounts have no Application, Safe or owner, so this row is left out when filtered.
    ...(filtered.value ? [] : [{ label: t('reports.kpiSummary.allVsDiscovered'), numerator: s.totalAccounts, denominator: s.discoveredAccounts, numeratorKpi: 'total', denominatorKpi: null }]),
    { label: t('reports.kpiSummary.inScopeVsAll'), numerator: s.inScopeAccounts, denominator: s.totalAccounts, numeratorKpi: 'inScope', denominatorKpi: 'total', earlier: ['inScopeAccounts', 'totalAccounts'] },
    { label: t('reports.kpiSummary.onboardedVsInScope'), numerator: s.onboardedAccounts, denominator: s.inScopeAccounts, numeratorKpi: 'onboarded', denominatorKpi: 'inScope', earlier: ['onboardedAccounts', 'inScopeAccounts'] },
    { label: t('reports.kpiSummary.managedVsOnboarded'), numerator: s.managedAccounts, denominator: s.onboardedAccounts, numeratorKpi: 'managed', denominatorKpi: 'onboarded', earlier: ['managedAccounts', 'onboardedAccounts'] },
    { label: t('reports.kpiSummary.compliantVsManaged'), numerator: s.compliantAccounts, denominator: s.managedAccounts, numeratorKpi: 'compliant', denominatorKpi: 'managed', earlier: ['compliantAccounts', 'managedAccounts'] }
  ]
})

// "+3 (+1.5 pts)": the change in the KPI's count and in its percentage; blank for Everything discovered (not in the snapshot).
function change(kpi) {
  const c = comparison.value
  if (!c || !kpi.earlier) return ''
  const [numeratorKey, denominatorKey] = kpi.earlier
  const count = formatSignedCount(kpi.numerator - c[numeratorKey])
  const points = pointsChange(kpi.numerator, kpi.denominator, c[numeratorKey], c[denominatorKey])
  return points === null ? count : t('common.kpiCompare.countAndPoints', { count, points: formatPoints(points) })
}
</script>

<template>
  <div>
    <h2>{{ t('reports.kpiSummary.title') }}</h2>
    <ScopeFilters v-model="scope" />
    <KpiCompareSelect v-model="compare" />
    <ReportExportButtons path="/api/reports/kpi-summary/export" :params="{ ...scopeQuery(scope), compare: compareDays(compare) || null }" />
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="error" role="alert">{{ t('reports.kpiSummary.loadFailed', { error }) }}</p>
    <template v-else>
      <table>
        <thead>
          <tr>
            <th>{{ t('reports.kpiSummary.colKpi') }}</th>
            <th>{{ t('reports.kpiSummary.colCount') }}</th>
            <th>{{ t('reports.kpiSummary.colPercentage') }}</th>
            <th v-if="comparison">{{ t('common.kpiCompare.change', { date: formatSnapshotDate(comparison.snapshotDate) }) }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="kpi in kpis" :key="kpi.label">
            <td>{{ kpi.label }}</td>
            <!-- UI review W7-1: each count opens the accounts behind it (the Accounts list's kpi filter); zero isn't a link. -->
            <td>
              <router-link v-if="kpi.numerator > 0" :to="accountsLink(kpi.numeratorKpi)">{{ formatCount(kpi.numerator) }}</router-link>
              <template v-else>{{ formatCount(kpi.numerator) }}</template>
              /
              <router-link v-if="kpi.denominator > 0 && kpi.denominatorKpi" :to="accountsLink(kpi.denominatorKpi)">{{ formatCount(kpi.denominator) }}</router-link>
              <template v-else>{{ formatCount(kpi.denominator) }}</template>
            </td>
            <td>{{ pct(kpi.numerator, kpi.denominator) === null ? t('reports.kpiSummary.notApplicable') : formatPercent(pct(kpi.numerator, kpi.denominator)) }}</td>
            <td v-if="comparison">{{ change(kpi) }}</td>
          </tr>
        </tbody>
      </table>
      <p v-if="comparison"><small>{{ t('common.kpiCompare.note', { date: formatSnapshotDate(comparison.snapshotDate) }) }}</small></p>
      <p v-else-if="compareDays(compare) > 0"><small>{{ t('common.kpiCompare.none', { days: compareDays(compare) }) }}</small></p>
      <p>{{ t('reports.kpiSummary.totalAccounts', { count: formatCount(summary.totalAccounts) }) }}</p>
      <p v-if="!filtered">{{ t('reports.kpiSummary.discoveredBreakdown', { count: formatCount(summary.discoveredAccounts), tracked: formatCount(summary.totalAccounts), ad: formatCount(summary.untrackedAdCandidates), dna: formatCount(summary.untrackedDnaAccounts) }) }}</p>
      <!-- D-298: Archived accounts are out of scope and counted on their own. -->
      <p>
        {{ t('reports.kpiSummary.archivedAccounts') }}
        <router-link v-if="summary.archivedAccounts > 0" :to="accountsLink('archived')">{{ formatCount(summary.archivedAccounts) }}</router-link>
        <template v-else>{{ formatCount(summary.archivedAccounts) }}</template>
      </p>
      <p v-if="asOf"><small>{{ t('reports.kpiSummary.asOf', { time: formatUtcDateTime(asOf.toISOString()) }) }}</small></p>
      <!-- UI review W7-3: what the words mean (D-143). -->
      <h3>{{ t('reports.kpiSummary.definitionsHeading') }}</h3>
      <dl>
        <dt>{{ t('reports.kpiSummary.defDiscoveredTerm') }}</dt><dd>{{ t('reports.kpiSummary.defDiscovered') }}</dd>
        <dt>{{ t('reports.kpiSummary.defAllTerm') }}</dt><dd>{{ t('reports.kpiSummary.defAll') }}</dd>
        <dt>{{ t('reports.kpiSummary.defInScopeTerm') }}</dt><dd>{{ t('reports.kpiSummary.defInScope') }}</dd>
        <dt>{{ t('reports.kpiSummary.defOnboardedTerm') }}</dt><dd>{{ t('reports.kpiSummary.defOnboarded') }}</dd>
        <dt>{{ t('reports.kpiSummary.defManagedTerm') }}</dt><dd>{{ t('reports.kpiSummary.defManaged') }}</dd>
        <dt>{{ t('reports.kpiSummary.defCompliantTerm') }}</dt><dd>{{ t('reports.kpiSummary.defCompliant') }}</dd>
        <dt>{{ t('reports.kpiSummary.defArchivedTerm') }}</dt><dd>{{ t('reports.kpiSummary.defArchived') }}</dd>
      </dl>
      <p><small>{{ t('reports.kpiSummary.listNote') }}</small></p>

      <!-- D-438 (step 14b): the same counts per Application or business unit. -->
      <h3>{{ t('reports.kpiSummary.breakdownHeading') }}</h3>
      <label class="field-label">
        <span class="field-label-text">{{ t('reports.kpiSummary.breakdownBy') }}</span>
        <select v-model="by">
          <option value="application">{{ t('reports.kpiSummary.byApplication') }}</option>
          <option value="businessUnit">{{ t('reports.kpiSummary.byBusinessUnit') }}</option>
        </select>
      </label>
      <ReportExportButtons path="/api/reports/kpi-breakdown/export" :params="{ by, ...scopeQuery(scope) }" />
      <p v-if="breakdownError" role="alert">{{ t('reports.kpiSummary.breakdownLoadFailed', { error: breakdownError }) }}</p>
      <p v-else-if="breakdown.length === 0">{{ t('reports.kpiSummary.breakdownEmpty') }}</p>
      <table v-else class="kpi-breakdown">
        <thead>
          <tr>
            <th>{{ by === 'application' ? t('reports.kpiSummary.byApplication') : t('reports.kpiSummary.byBusinessUnit') }}</th>
            <th>{{ t('reports.kpiSummary.colAll') }}</th>
            <th>{{ t('reports.kpiSummary.colInScope') }}</th>
            <th>{{ t('reports.kpiSummary.colOnboarded') }}</th>
            <th>{{ t('reports.kpiSummary.colManaged') }}</th>
            <th>{{ t('reports.kpiSummary.colCompliant') }}</th>
            <th>{{ t('reports.kpiSummary.colArchived') }}</th>
            <th>{{ t('reports.kpiSummary.colPercentCompliant') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in breakdown" :key="row.key ?? ''">
            <td>
              <router-link v-if="row.key !== null" :to="groupLink(row)">{{ groupName(row) }}</router-link>
              <template v-else>{{ groupName(row) }}</template>
            </td>
            <td>{{ formatCount(row.totalAccounts) }}</td>
            <td>{{ formatCount(row.inScopeAccounts) }}</td>
            <td>{{ formatCount(row.onboardedAccounts) }}</td>
            <td>{{ formatCount(row.managedAccounts) }}</td>
            <td>{{ formatCount(row.compliantAccounts) }}</td>
            <td>{{ formatCount(row.archivedAccounts) }}</td>
            <td>{{ pct(row.compliantAccounts, row.inScopeAccounts) === null ? t('reports.kpiSummary.notApplicable') : formatPercent(pct(row.compliantAccounts, row.inScopeAccounts)) }}</td>
          </tr>
        </tbody>
      </table>
      <p><small>{{ t('reports.kpiSummary.breakdownNote') }}</small></p>
    </template>
  </div>
</template>
