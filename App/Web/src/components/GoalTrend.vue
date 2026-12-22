<script setup>
// D-443: one program goal on Trends: its share at each period's snapshot in the range (the goal's own scope, not the
// page's Application and Safe), the target as a line to its date, and the projection at the last 4 weeks' pace from
// the latest snapshot to the target (or to the chart's edge). Time runs on a linear day axis, so the target date and
// the projection sit at their real distance from the snapshots. A data table has the same numbers.
import { ref, computed, watch } from 'vue'
import { Line } from 'vue-chartjs'
import { Chart as ChartJS, LineElement, PointElement, LinearScale, Legend, Tooltip } from 'chart.js'
import { useI18n } from 'vue-i18n'
import { useChartTheme } from '../utils/chartTheme'
import { formatPercent, formatShortDate } from '../utils/formatLocale'
import { formatCount } from '../utils/formatCount'
import { goalDate, goalPercent, goalStatusLabel, goalMeasureText, goalScopeText, goalTargetText, goalPaceText } from '../utils/goals'

ChartJS.register(LineElement, PointElement, LinearScale, Legend, Tooltip)

const props = defineProps({
  goalKey: { type: [String, Number], required: true },
  from: { type: String, required: true },
  to: { type: String, required: true },
  granularity: { type: String, default: 'day' }
})

const { t } = useI18n()
const theme = useChartTheme()
const data = ref(null)
const loading = ref(false)
const error = ref(null)
const showTable = ref(false)
let requestId = 0

async function load() {
  const id = ++requestId
  loading.value = true
  error.value = null
  try {
    const query = new URLSearchParams({ from: props.from, to: props.to, granularity: props.granularity })
    const response = await fetch(`/api/goals/${encodeURIComponent(props.goalKey)}/series?${query.toString()}`)
    if (response.status === 404) throw new Error(t('reports.trends.goalNotFound'))
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    const body = await response.json()
    if (id === requestId) data.value = body
  } catch (err) {
    if (id !== requestId) return
    error.value = err.message
    data.value = null
  } finally {
    if (id === requestId) loading.value = false
  }
}

watch(() => [props.goalKey, props.from, props.to, props.granularity], load, { immediate: true })

// Days since 1970-01-01 for a yyyy-MM-dd date (UTC, so no daylight-saving gaps), and back.
const DAY = 86400000
function dayNumber(value) {
  const [y, m, d] = String(value).slice(0, 10).split('-').map(Number)
  return Math.round(Date.UTC(y, m - 1, d) / DAY)
}
function dayLabel(n) {
  const date = new Date(n * DAY)
  return formatShortDate(new Date(date.getUTCFullYear(), date.getUTCMonth(), date.getUTCDate()))
}

const goal = computed(() => data.value?.goal ?? null)
const progress = computed(() => goal.value?.progress ?? null)
const points = computed(() => (data.value?.points ?? []).filter(p => p.percent !== null))
const isWeek = computed(() => data.value?.granularity === 'week')

const chart = computed(() => {
  if (!goal.value) return null
  const actual = points.value.map(p => ({ x: dayNumber(p.snapshotDate), y: p.percent }))
  const targetX = dayNumber(goal.value.targetDate)
  const firstX = actual.length > 0 ? actual[0].x : targetX
  const edge = Math.max(targetX, ...actual.map(p => p.x))
  const target = Number(goal.value.targetPercent)
  const datasets = [
    { label: t('reports.trends.goalActual'), data: actual, borderColor: theme.value.line, backgroundColor: theme.value.line, borderWidth: 2, pointRadius: 3 },
    { label: t('reports.trends.goalTarget'), data: [{ x: Math.min(firstX, targetX), y: target }, { x: targetX, y: target }], borderColor: theme.value.riskNone, backgroundColor: theme.value.riskNone, borderWidth: 2, borderDash: [6, 4], pointRadius: [0, 4] }
  ]
  const p = progress.value
  if (p?.snapshotDate && p.currentPercent !== null && p.pacePerWeek !== null && p.status !== 'Met') {
    const startX = dayNumber(p.snapshotDate)
    const perDay = p.pacePerWeek / 7
    let endX = p.projectedDate ? dayNumber(p.projectedDate) : edge
    if (endX > edge) endX = edge
    const endY = Math.min(100, Math.max(0, p.currentPercent + perDay * (endX - startX)))
    if (endX > startX) {
      datasets.push({ label: t('reports.trends.goalProjection'), data: [{ x: startX, y: p.currentPercent }, { x: endX, y: endY }], borderColor: theme.value.line, backgroundColor: theme.value.line, borderWidth: 2, borderDash: [2, 4], pointRadius: [0, 3] })
    }
  }
  return { datasets }
})

const options = computed(() => {
  const colors = theme.value
  return {
    responsive: true,
    maintainAspectRatio: false,
    animation: false,
    parsing: false,
    plugins: {
      legend: { position: 'bottom', labels: { color: colors.text, boxWidth: 12 } },
      tooltip: {
        callbacks: {
          title: items => dayLabel(items[0].parsed.x),
          label: item => t('reports.trends.tooltipLabel', { series: item.dataset.label, value: formatPercent(item.parsed.y / 100) })
        }
      }
    },
    scales: {
      x: { type: 'linear', ticks: { color: colors.text, maxRotation: 0, autoSkip: true, maxTicksLimit: 8, callback: v => dayLabel(v) }, grid: { display: false }, border: { color: colors.grid } },
      y: { beginAtZero: true, max: 100, ticks: { color: colors.text, callback: v => formatPercent(v / 100) }, grid: { color: colors.grid }, border: { display: false } }
    }
  }
})

const summary = computed(() => {
  if (!goal.value) return ''
  const p = progress.value
  const parts = [t('reports.trends.goalSummary', { measure: goalMeasureText(t, goal.value), scope: goalScopeText(t, goal.value), target: goalTargetText(t, goal.value) })]
  if (p?.currentPercent !== null && p?.currentPercent !== undefined) parts.push(t('reports.trends.goalNow', { percent: goalPercent(p.currentPercent), date: goalDate(p.snapshotDate) }))
  if (p?.pacePerWeek !== null && p?.pacePerWeek !== undefined) parts.push(goalPaceText(t, p))
  if (p?.projectedDate) parts.push(t('reports.trends.goalProjected', { date: goalDate(p.projectedDate) }))
  return parts.join(' · ')
})
</script>

<template>
  <section class="trends-chart goal-trend" aria-labelledby="trends-goal-title">
    <h3 id="trends-goal-title">{{ goal ? t('reports.trends.goalTitle', { name: goal.goalName }) : t('reports.trends.goalTitleLoading') }}</h3>
    <p v-if="loading && !goal" role="status">{{ t('common.loading') }}</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <template v-if="goal">
      <p>
        {{ summary }}
        <strong class="goal-status" :class="`goal-status-${progress?.status ?? 'NoData'}`">{{ goalStatusLabel(t, progress?.status) }}</strong>
      </p>
      <p v-if="points.length === 0" role="status">{{ t('reports.trends.goalNoPoints') }}</p>
      <div class="trends-canvas" role="img" :aria-label="t('reports.trends.goalChartLabel', { name: goal.goalName })">
        <Line :data="chart" :options="options" />
      </div>
      <button type="button" aria-controls="trends-goal-table" :aria-expanded="showTable ? 'true' : 'false'" @click="showTable = !showTable">
        {{ showTable ? t('reports.trends.hideTable') : t('reports.trends.showTable') }}
      </button>
      <table id="trends-goal-table" :class="{ 'visually-hidden': !showTable }">
        <caption>{{ t('reports.trends.goalTitle', { name: goal.goalName }) }}</caption>
        <thead>
          <tr>
            <th scope="col">{{ isWeek ? t('reports.trends.week') : t('reports.trends.day') }}</th>
            <th scope="col">{{ t('reports.trends.goalCounted') }}</th>
            <th scope="col">{{ t('reports.trends.inScope') }}</th>
            <th scope="col">{{ t('reports.trends.goalActual') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="p in data.points" :key="p.periodStart">
            <th scope="row">{{ goalDate(p.snapshotDate) }}</th>
            <td>{{ formatCount(p.goalAccounts) }}</td>
            <td>{{ formatCount(p.inScopeAccounts) }}</td>
            <td>{{ goalPercent(p.percent) }}</td>
          </tr>
        </tbody>
      </table>
    </template>
  </section>
</template>

<style scoped>
.trends-chart { margin-top: var(--space-5); }
.trends-canvas { position: relative; height: 300px; max-width: 960px; margin-bottom: var(--space-2); }
.goal-status-Met, .goal-status-OnTrack { color: var(--color-success-text); }
.goal-status-AtRisk { color: var(--color-error-text); }
</style>
