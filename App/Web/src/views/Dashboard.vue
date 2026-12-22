<script setup>
// D-99: analyst-facing home page (D-22) -- built from data already served
// by the Reports/Risk Exceptions pages, not new backend rollups, so this
// stays a lightweight "at a glance" summary rather than a duplicate report.
import { ref, computed, onMounted } from 'vue'
import { useRightsStore } from '../stores/rights'
import { formatCount } from '../utils/formatCount'
import { useI18n } from 'vue-i18n'
import { formatPercent } from '../utils/formatLocale'
import ScopeFilters from '../components/ScopeFilters.vue'
import { useRouteScope } from '../composables/useRouteScope'
import { withScope, scopeQuery, isScopeEmpty } from '../utils/scopeFilter'
import KpiCompareSelect from '../components/KpiCompareSelect.vue'
import { useRouteChoice } from '../composables/useRouteChoice'
import { COMPARE_KEY, COMPARE_CHOICES, COMPARE_DEFAULT, compareDays, withCompare, pointsChange, formatPoints, formatSnapshotDate } from '../utils/kpiCompare'
import { goalDate, goalPercent, goalStatusLabel } from '../utils/goals'

const { t } = useI18n()

const rights = useRightsStore()
// D-438: the dashboard's filters, in the address; every figure and its link follow them.
const scope = useRouteScope(() => load())
const withFilters = (name, query = {}) => ({ name, query: { ...query, ...scopeQuery(scope.value) } })
// D-438 (step 14b): the KPI card compares with the snapshot 7 days earlier unless the address says 30 or off.
const compare = useRouteChoice(COMPARE_KEY, COMPARE_CHOICES, COMPARE_DEFAULT, () => loadKpiSummary())

const stageFunnel = ref([])
const completedCount = ref(0)
const overdueAtRiskCount = ref(null)
const overdueReviewCount = ref(null)
const activeExceptionsCount = ref(null)
const kpiSummary = ref(null)
// D-443: the program goals and where each stands. Each goal has its own scope, so the dashboard's filters don't apply;
// loaded once, and the card shows only when there are goals.
const goals = ref([])
const goalsError = ref(null)
const errors = ref({})
const loading = ref(true)

async function loadCount(key, url) {
  try {
    const response = await fetch(url)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    // A paged list says how many match in X-Filtered-Count; an unpaged one is counted.
    const filtered = response.headers?.get?.('X-Filtered-Count')
    if (filtered != null) return Number(filtered)
    return (await response.json()).length
  } catch (err) {
    errors.value[key] = err.message
    return null
  }
}

async function loadStageFunnel() {
  try {
    const response = await fetch(withScope('/api/reports/stage-status-summary', scope.value))
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    const rows = await response.json()
    // Zero-fills every stage (2026-09-06): the API now returns a row for
    // every (stage, status) combination, including ones with zero
    // accounts, so summing across ALL rows here naturally includes a
    // stage nobody currently occupies instead of it silently vanishing.
    const totals = new Map()
    for (const row of rows) {
      const existing = totals.get(row.stageName) ?? { stageOrder: row.stageOrder, stageName: row.stageName, accountCount: 0 }
      existing.accountCount += row.accountCount
      totals.set(row.stageName, existing)
    }
    stageFunnel.value = [...totals.values()].sort((a, b) => a.stageOrder - b.stageOrder)
    completedCount.value = rows.filter(r => r.statusName === 'Complete').reduce((sum, r) => sum + r.accountCount, 0)
  } catch (err) {
    errors.value.stageFunnel = err.message
  }
}

// Small hand-rolled SVG pie chart -- no charting library dependency,
// consistent with this app's existing "plain markup, no UI framework"
// convention. Purely a supplementary visual: the table it sits next to is
// the authoritative, accessible data source, so the chart itself is
// aria-hidden and carries no text a screen reader would need. Palette is
// a reasonable qualitative set for distinguishing slices at a glance, not
// independently contrast-verified per theme the way this app's other
// (text-carrying) colors are -- there's no text rendered on top of a
// slice for a contrast ratio to apply to.
const pieSlicePalette = ['#4e79a7', '#f28e2b', '#59a14f', '#e15759', '#b07aa1', '#76b7b2', '#edc948', '#ff9da7']

// Shared by the Stage funnel pie and the KPI funnel-bucket pie below (D-143)
// -- same arc math, different input buckets.
function buildPieSlices(entries) {
  const total = entries.reduce((sum, e) => sum + e.count, 0)
  if (total === 0) return []

  let cumulativeAngle = -Math.PI / 2 // start at 12 o'clock
  const radius = 45
  const center = 50

  return entries
    .filter(e => e.count > 0)
    .map((entry, index) => {
      const fraction = entry.count / total
      const startAngle = cumulativeAngle
      const endAngle = cumulativeAngle + fraction * 2 * Math.PI
      cumulativeAngle = endAngle

      const x1 = center + radius * Math.cos(startAngle)
      const y1 = center + radius * Math.sin(startAngle)
      const x2 = center + radius * Math.cos(endAngle)
      const y2 = center + radius * Math.sin(endAngle)
      const largeArcFlag = fraction > 0.5 ? 1 : 0

      // A single 100%-share slice draws as a full circle (no gap), which
      // the standard "move-arc-close" path below can't express (the arc
      // command needs a nonzero angular span to reach a distinct end
      // point) -- drawn as two half-circle arcs instead.
      const d = fraction >= 0.999
        ? `M ${center - radius},${center} A ${radius},${radius} 0 1,1 ${center + radius},${center} A ${radius},${radius} 0 1,1 ${center - radius},${center} Z`
        : `M ${center},${center} L ${x1},${y1} A ${radius},${radius} 0 ${largeArcFlag},1 ${x2},${y2} Z`

      return { name: entry.name, count: entry.count, d, color: pieSlicePalette[index % pieSlicePalette.length] }
    })
}

const pieSlices = computed(() => buildPieSlices(stageFunnel.value.map(s => ({ name: s.stageName, count: s.accountCount }))))

// D-143: the same five KPI counts as the KPI Summary report, broken into
// five mutually-exclusive buckets (each account falls into exactly one)
// so they sum to TotalAccounts and can share one pie -- rather than four
// separate two-slice pies for each ratio.
const kpiFunnelBuckets = computed(() => {
  const s = kpiSummary.value
  if (!s) return []
  // D-298: Archived is out of scope, but gets its own slice.
  const archived = s.archivedAccounts ?? 0
  return [
    { name: t('pages.dashboard.bucketOutOfScope'), count: s.totalAccounts - s.inScopeAccounts - archived },
    { name: t('pages.dashboard.bucketArchived'), count: archived },
    { name: t('pages.dashboard.bucketInScopeNotOnboarded'), count: s.inScopeAccounts - s.onboardedAccounts },
    { name: t('pages.dashboard.bucketOnboardedNotManaged'), count: s.onboardedAccounts - s.managedAccounts },
    { name: t('pages.dashboard.bucketManagedNotCompliant'), count: s.managedAccounts - s.compliantAccounts },
    { name: t('pages.dashboard.bucketCompliant'), count: s.compliantAccounts }
  ]
})
const kpiPieSlices = computed(() => buildPieSlices(kpiFunnelBuckets.value))

// The KPI card's rows: [label, numerator, denominator] keys of the summary (and of its comparison).
const kpiRatios = [
  ['kpiInScope', 'inScopeAccounts', 'totalAccounts'],
  ['kpiOnboarded', 'onboardedAccounts', 'inScopeAccounts'],
  ['kpiManaged', 'managedAccounts', 'onboardedAccounts'],
  ['kpiCompliant', 'compliantAccounts', 'managedAccounts']
]
const kpiLabel = key => ({
  kpiInScope: t('pages.dashboard.kpiInScope'),
  kpiOnboarded: t('pages.dashboard.kpiOnboarded'),
  kpiManaged: t('pages.dashboard.kpiManaged'),
  kpiCompliant: t('pages.dashboard.kpiCompliant')
})[key]
const kpiComparison = computed(() => kpiSummary.value?.comparison ?? null)
function kpiChange(numeratorKey, denominatorKey) {
  const s = kpiSummary.value, c = kpiComparison.value
  const points = c && pointsChange(s[numeratorKey], s[denominatorKey], c[numeratorKey], c[denominatorKey])
  return points === null || points === undefined || points === false ? '' : t('common.kpiCompare.points', { points: formatPoints(points) })
}

async function loadKpiSummary() {
  try {
    errors.value.kpiSummary = null
    const response = await fetch(withScope(withCompare('/api/reports/kpi-summary', compare.value), scope.value))
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    kpiSummary.value = await response.json()
  } catch (err) {
    errors.value.kpiSummary = err.message
  }
}

async function load() {
  loading.value = true
  errors.value = {}
  await rights.ensureLoaded()

  const tasks = [
    loadStageFunnel(),
    loadKpiSummary(),
    loadCount('overdueAtRisk', withScope('/api/reports/overdue-at-risk', scope.value)).then(count => { overdueAtRiskCount.value = count }),
    // D-438: the overdue worklist's own list (status Overdue), so the count follows the filters.
    loadCount('overdueReview', withScope('/api/risk-exceptions?status=Overdue&pageSize=1', scope.value)).then(count => { overdueReviewCount.value = count })
  ]

  // ApproveExceptions-gated (RiskExceptionsController) -- most roles don't
  // hold it (D-94), so this card is skipped rather than attempted and 403'd.
  if (rights.hasPermission('ApproveExceptions')) {
    tasks.push(loadCount('activeExceptions', withScope('/api/risk-exceptions?status=AwaitingMe&pageSize=1', scope.value)).then(count => { activeExceptionsCount.value = count }))
  }

  await Promise.all(tasks)
  loading.value = false
}

onMounted(load)
onMounted(async () => {
  try {
    const response = await fetch('/api/goals')
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    const body = await response.json()
    goals.value = Array.isArray(body) ? body : []
  } catch (err) {
    goalsError.value = err.message
  }
})
</script>

<template>
  <div>
    <h1>{{ t('pages.dashboard.title') }}</h1>
    <ScopeFilters v-model="scope" />
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>

    <template v-else>
      <!-- D-330: what needs someone's attention first, as cards side by side; then the two charts side by side. -->
      <div class="dash-attention">
        <section class="dash-card">
          <h2>{{ t('pages.dashboard.overdueAtRiskTitle') }}</h2>
          <p v-if="errors.overdueAtRisk" role="alert">{{ errors.overdueAtRisk }}</p>
          <p v-else>
            {{ t('pages.dashboard.overdueAtRiskCount', { count: formatCount(overdueAtRiskCount) }) }}
            <router-link :to="withFilters('reports-overdue-worklist')">{{ t('pages.dashboard.viewWorklist') }}</router-link>
          </p>
        </section>

        <section class="dash-card">
          <h2>{{ t('pages.dashboard.exceptionsTitle') }}</h2>
          <p v-if="errors.overdueReview" role="alert">{{ errors.overdueReview }}</p>
          <p v-else>
            {{ t('pages.dashboard.overdueReviewCount', { count: formatCount(overdueReviewCount) }) }}
            <router-link :to="withFilters('risk-exceptions-overdue-worklist')">{{ t('pages.dashboard.viewWorklist') }}</router-link>
          </p>

          <template v-if="rights.hasPermission('ApproveExceptions')">
            <p v-if="errors.activeExceptions" role="alert">{{ errors.activeExceptions }}</p>
            <p v-else>
              {{ t('pages.dashboard.activeExceptionsCount', { count: formatCount(activeExceptionsCount) }) }}
              <router-link :to="withFilters('risk-exceptions-approval-worklist')">{{ t('pages.dashboard.viewWorklist') }}</router-link>
            </p>
          </template>
        </section>

        <section v-if="goals.length > 0 || goalsError" class="dash-card dash-goals">
          <h2>{{ t('pages.dashboard.goalsTitle') }}</h2>
          <p v-if="goalsError" role="alert">{{ goalsError }}</p>
          <ul v-else class="dash-goal-list">
            <li v-for="goal in goals" :key="goal.goalKey">
              <router-link :to="{ name: 'reports-trends', query: { goal: String(goal.goalKey) } }">{{ goal.goalName }}</router-link>:
              {{ t('pages.dashboard.goalLine', { current: goal.progress?.currentPercent === null || goal.progress?.currentPercent === undefined ? '—' : goalPercent(goal.progress.currentPercent), target: goalPercent(goal.targetPercent), date: goalDate(goal.targetDate) }) }}
              <strong class="goal-status" :class="`goal-status-${goal.progress?.status ?? 'NoData'}`">{{ goalStatusLabel(t, goal.progress?.status) }}</strong>
              <template v-if="goal.progress?.projectedDate && goal.progress.status !== 'Met'"> {{ t('pages.dashboard.goalProjected', { date: goalDate(goal.progress.projectedDate) }) }}</template>
            </li>
          </ul>
          <p><router-link :to="{ name: 'reports-goals' }">{{ t('pages.dashboard.viewGoals') }}</router-link></p>
        </section>
      </div>

      <div class="dash-charts">
      <section>
        <h2>{{ t('pages.dashboard.accountsByStage') }}</h2>
        <p v-if="errors.stageFunnel" role="alert">{{ errors.stageFunnel }}</p>
        <div v-else class="stage-funnel-layout">
          <div>
            <table>
              <thead>
                <tr><th>{{ t('pages.dashboard.stage') }}</th><th>{{ t('pages.dashboard.accounts') }}</th></tr>
              </thead>
              <tbody>
                <tr v-for="stage in stageFunnel" :key="stage.stageName">
                  <td>{{ stage.stageName }}</td>
                  <td>
                    <!-- UI review W2-1: the count opens the accounts behind it (the list's default view, which hides deleted
                         accounts, as this count does). -->
                    <router-link v-if="stage.accountCount > 0" :to="withFilters('account-progress-list', { stage: stage.stageName })"
                                 :aria-label="t('pages.dashboard.showStageAccounts', { count: formatCount(stage.accountCount), stage: stage.stageName })">{{ formatCount(stage.accountCount) }}</router-link>
                    <template v-else>{{ formatCount(stage.accountCount) }}</template>
                  </td>
                </tr>
              </tbody>
            </table>
            <p>{{ t('pages.dashboard.completeCount', { count: formatCount(completedCount) }) }}</p>
          </div>
          <div v-if="pieSlices.length > 0" class="pie-with-legend">
            <svg class="stage-funnel-pie" viewBox="0 0 100 100" aria-hidden="true">
              <path v-for="slice in pieSlices" :key="slice.name" :d="slice.d" :fill="slice.color">
                <title>{{ t('pages.dashboard.sliceTitle', { name: slice.name, count: formatCount(slice.count) }) }}</title>
              </path>
            </svg>
            <!-- D-330: the key to the colours. Hidden from screen readers, like the pie: the table says the same. -->
            <ul class="pie-legend" aria-hidden="true">
              <li v-for="slice in pieSlices" :key="slice.name"><span class="pie-swatch" :style="{ background: slice.color }"></span>{{ t('pages.dashboard.sliceTitle', { name: slice.name, count: formatCount(slice.count) }) }}</li>
            </ul>
          </div>
        </div>
        <p><router-link :to="withFilters('reports-stage-status-summary')">{{ t('pages.dashboard.viewStageStatus') }}</router-link></p>
      </section>

      <section>
        <h2>{{ t('pages.dashboard.kpiTitle') }}</h2>
        <KpiCompareSelect v-model="compare" />
        <p v-if="errors.kpiSummary" role="alert">{{ errors.kpiSummary }}</p>
        <div v-else-if="kpiSummary" class="stage-funnel-layout">
          <table>
            <thead>
              <tr>
                <th>{{ t('pages.dashboard.kpi') }}</th><th>{{ t('pages.dashboard.percentage') }}</th>
                <th v-if="kpiComparison">{{ t('common.kpiCompare.change', { date: formatSnapshotDate(kpiComparison.snapshotDate) }) }}</th>
              </tr>
            </thead>
            <tbody>
              <!-- D-438: untracked accounts have no Application, Safe or owner, so this row is left out when filtered. -->
              <tr v-if="isScopeEmpty(scope)"><td>{{ t('pages.dashboard.kpiTracked') }}</td><td>{{ kpiSummary.discoveredAccounts ? formatPercent(kpiSummary.totalAccounts / kpiSummary.discoveredAccounts) : t('pages.dashboard.notApplicable') }}</td><td v-if="kpiComparison"></td></tr>
              <tr v-for="[labelKey, numeratorKey, denominatorKey] in kpiRatios" :key="labelKey">
                <td>{{ kpiLabel(labelKey) }}</td>
                <td>{{ kpiSummary[denominatorKey] ? formatPercent(kpiSummary[numeratorKey] / kpiSummary[denominatorKey]) : t('pages.dashboard.notApplicable') }}</td>
                <td v-if="kpiComparison">{{ kpiChange(numeratorKey, denominatorKey) }}</td>
              </tr>
            </tbody>
          </table>
          <div v-if="kpiPieSlices.length > 0" class="pie-with-legend">
            <svg class="stage-funnel-pie" viewBox="0 0 100 100" aria-hidden="true">
              <path v-for="slice in kpiPieSlices" :key="slice.name" :d="slice.d" :fill="slice.color">
                <title>{{ t('pages.dashboard.sliceTitle', { name: slice.name, count: formatCount(slice.count) }) }}</title>
              </path>
            </svg>
            <ul class="pie-legend" aria-hidden="true">
              <li v-for="slice in kpiPieSlices" :key="slice.name"><span class="pie-swatch" :style="{ background: slice.color }"></span>{{ t('pages.dashboard.sliceTitle', { name: slice.name, count: formatCount(slice.count) }) }}</li>
            </ul>
          </div>
        </div>
        <p v-if="kpiSummary && !kpiComparison && compareDays(compare) > 0"><small>{{ t('common.kpiCompare.none', { days: compareDays(compare) }) }}</small></p>
        <p><router-link :to="withFilters('reports-kpi-summary', compare === COMPARE_DEFAULT ? {} : { compare })">{{ t('pages.dashboard.viewKpiSummary') }}</router-link></p>
      </section>

      </div>
    </template>
  </div>
</template>

<style scoped>
.dash-goal-list { margin: 0; padding-left: 1.2em; }
.goal-status-Met, .goal-status-OnTrack { color: var(--color-success-text); }
.goal-status-AtRisk { color: var(--color-error-text); }
.stage-funnel-layout {
  display: flex;
  align-items: flex-start;
  gap: var(--space-5);
  flex-wrap: wrap;
}
.stage-funnel-pie {
  width: 10em;
  height: 10em;
  flex-shrink: 0;
}
.dash-attention {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(20rem, 1fr));
  gap: var(--space-3);
  margin-bottom: var(--space-5);
}
.dash-card {
  border: 1px solid var(--color-border);
  border-radius: 6px;
  padding: var(--space-3);
}
.dash-card h2 {
  margin-bottom: var(--space-2);
}
.dash-card p:last-child {
  margin-bottom: 0;
}
.dash-charts {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(32rem, 1fr));
  gap: var(--space-5);
}
@media (max-width: 900px) {
  .dash-charts {
    grid-template-columns: 1fr;
  }
}
.pie-with-legend {
  display: flex;
  align-items: flex-start;
  gap: var(--space-3);
  flex-wrap: wrap;
}
.pie-legend {
  list-style: none;
  margin: 0;
  padding: 0;
  font-size: 0.875rem;
}
.pie-legend li {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  margin-bottom: var(--space-1);
}
.pie-swatch {
  display: inline-block;
  width: 0.9em;
  height: 0.9em;
  border: 1px solid var(--color-border);
  flex-shrink: 0;
}
</style>
