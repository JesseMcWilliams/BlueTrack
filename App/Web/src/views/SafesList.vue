<script setup>
// D-423: the Safes list. Every Safe with its Application, active accounts, highest risk score, CPM, direct members
// and Safe Access Policy result; filter, sort (shift-click adds a second key), paging and export. The filters, sort
// and page are kept in the address (useAddressState), and remembered for the way back from a Safe's page.
import RecordLink from '../components/RecordLink.vue'
import { ref, computed, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { useTotalCount } from '../composables/useTotalCount'
import { useLatestRequest } from '../composables/useLatestRequest'
import { useAddressState } from '../composables/useAddressState'
import { usePageSizeStore } from '../stores/pageSize'
import { useListStateStore } from '../stores/listState'
import { readText, readOneOf, readPage, parseSort, compactQuery } from '../utils/listQuery'
import FilterCountSummary from '../components/FilterCountSummary.vue'
import Pager from '../components/Pager.vue'
import ReportExportButtons from '../components/ReportExportButtons.vue'
import SavedViews from '../components/SavedViews.vue'
import ColumnChooser from '../components/ColumnChooser.vue'
import { useListColumns } from '../composables/useListColumns'

const { t } = useI18n()
const { totalCount, filteredCount, readTotalCount } = useTotalCount()
const latestRequest = useLatestRequest()
const pageSizeStore = usePageSizeStore()
const listState = useListStateStore()

const POLICY_RESULTS = ['Compliant', 'Failing', 'NoPolicy', 'NotChecked']
// The policy results are values the API knows, shown with a translated label.
const POLICY_RESULT_KEYS = {
  Compliant: 'pages.safesList.resultCompliant',
  Failing: 'pages.safesList.resultFailing',
  NoPolicy: 'pages.safesList.resultNoPolicy',
  NotChecked: 'pages.safesList.resultNotChecked'
}

const columns = [
  { field: 'safeName', labelKey: 'pages.safesList.colSafe' },
  { field: 'source', labelKey: 'pages.safesList.colSource' },
  { field: 'applicationCode', labelKey: 'pages.safesList.colApplication' },
  { field: 'accountCount', labelKey: 'pages.safesList.colAccounts' },
  { field: 'highestRiskScore', labelKey: 'pages.safesList.colHighestRisk' },
  { field: 'managingCPM', labelKey: 'pages.safesList.colCpm' },
  { field: 'memberCount', labelKey: 'pages.safesList.colMembers' },
  { field: 'policyResult', labelKey: 'pages.safesList.colPolicy' }
]

// D-441: the columns the user chose for this list (the first, the record's name, always shows first); exports keep every column.
const listColumns = useListColumns('safes', [
  ...columns.map(c => ({ key: c.field, labelKey: c.labelKey, sortable: true })),
])
const { visibleColumns } = listColumns

const safes = ref([])
const sources = ref([])
const error = ref(null)
const loading = ref(true)
const search = ref('')
const sourceFilter = ref('')
const policyFilter = ref('')
const unassignedOnly = ref(false)
const sortColumns = ref([])
const page = ref(1)
const pageCount = computed(() => Math.max(1, Math.ceil((filteredCount.value ?? 0) / pageSizeStore.current)))

const sortQueryParam = computed(() => sortColumns.value.map(s => `${s.field}:${s.descending ? 'desc' : 'asc'}`).join(','))
const filterParams = computed(() => ({
  search: search.value.trim() || undefined,
  source: sourceFilter.value || undefined,
  policyResult: policyFilter.value || undefined,
  unassigned: unassignedOnly.value ? 'true' : undefined,
  sort: sortQueryParam.value || undefined
}))

function policyLabel(result) {
  return POLICY_RESULT_KEYS[result] ? t(POLICY_RESULT_KEYS[result]) : result
}

function sortIndicator(field) {
  const idx = sortColumns.value.findIndex(s => s.field === field)
  if (idx === -1) return ''
  const arrow = sortColumns.value[idx].descending ? '▼' : '▲'
  return sortColumns.value.length > 1 ? `${arrow}${idx + 1}` : arrow
}

function ariaSortFor(field) {
  if (sortColumns.value.length === 0 || sortColumns.value[0].field !== field) return 'none'
  return sortColumns.value[0].descending ? 'descending' : 'ascending'
}

function toggleSort(field, event) {
  const existing = sortColumns.value.findIndex(s => s.field === field)
  if (!event.shiftKey) {
    sortColumns.value = existing === 0 && sortColumns.value.length === 1
      ? [{ field, descending: !sortColumns.value[0].descending }]
      : [{ field, descending: false }]
  } else if (existing === -1) {
    sortColumns.value = [...sortColumns.value, { field, descending: false }]
  } else {
    const updated = [...sortColumns.value]
    updated[existing] = { ...updated[existing], descending: !updated[existing].descending }
    sortColumns.value = updated
  }
  restart()
}

async function load() {
  const request = latestRequest.begin()
  loading.value = true
  error.value = null
  try {
    const params = new URLSearchParams()
    for (const [key, value] of Object.entries(filterParams.value)) if (value !== undefined) params.set(key, value)
    params.set('page', page.value)
    params.set('pageSize', pageSizeStore.current)
    const response = await fetch(`/api/safe-list?${params.toString()}`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    const body = await response.json()
    if (!latestRequest.isCurrent(request)) return
    readTotalCount(response)
    safes.value = body
    listState.rememberOrder('safes', body.map(s => s.safeKey))   // D-425: Previous and Next on a record's page
  } catch (err) {
    if (latestRequest.isCurrent(request)) {
      error.value = err.message
      safes.value = []
    }
  } finally {
    if (latestRequest.isCurrent(request)) loading.value = false
  }
}

function onPageChange(newPage) {
  page.value = newPage
  load()
}

function restart() {
  page.value = 1
  load()
}

function clearFilters() {
  search.value = ''
  sourceFilter.value = ''
  policyFilter.value = ''
  unassignedOnly.value = false
  restart()
}

useAddressState({
  sources: () => [search.value, sourceFilter.value, policyFilter.value, unassignedOnly.value, sortQueryParam.value, page.value],
  apply(query) {
    search.value = readText(query, 'search')
    sourceFilter.value = readText(query, 'source')
    policyFilter.value = readOneOf(query, 'policy', POLICY_RESULTS, '')
    unassignedOnly.value = readText(query, 'unassigned') === 'true'
    sortColumns.value = parseSort(readText(query, 'sort'), columns.map(c => c.field))
    page.value = readPage(query)
  },
  current: () => compactQuery({
    search: search.value.trim(),
    source: sourceFilter.value,
    policy: policyFilter.value,
    unassigned: unassignedOnly.value ? 'true' : '',
    sort: sortQueryParam.value,
    page: page.value
  }, { page: 1 }),
  onApplied: load,
  remember: (query) => listState.remember('safes', query)
})

onMounted(async () => {
  try {
    const response = await fetch('/api/safe-list/sources')
    if (response.ok) sources.value = await response.json()
  } catch {
    // Non-fatal: the Source filter just has no choices.
  }
  await load()
})
</script>

<template>
  <div>
    <h2>{{ t('pages.safesList.title') }}</h2>
    <p class="hint">{{ t('pages.safesList.intro') }}</p>
    <!-- D-440: saved views of this list. -->
    <SavedViews list="safes" :columns="listColumns.visible.value" @apply-columns="listColumns.setColumns" />
    <ColumnChooser :columns="listColumns" />
    <form class="filter-row" @submit.prevent="restart">
      <label class="field-label"><span class="field-label-text">{{ t('pages.safesList.search') }}</span>
        <input v-model="search" type="search" maxlength="300" @change="restart" />
      </label>
      <label v-if="sources.length > 1" class="field-label"><span class="field-label-text">{{ t('pages.safesList.source') }}</span>
        <select v-model="sourceFilter" @change="restart">
          <option value="">{{ t('pages.safesList.all') }}</option>
          <option v-for="source in sources" :key="source" :value="source">{{ source }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('pages.safesList.policy') }}</span>
        <select v-model="policyFilter" @change="restart">
          <option value="">{{ t('pages.safesList.all') }}</option>
          <option v-for="result in POLICY_RESULTS" :key="result" :value="result">{{ policyLabel(result) }}</option>
        </select>
      </label>
      <label><input v-model="unassignedOnly" type="checkbox" @change="restart" /> {{ t('pages.safesList.unassignedOnly') }}</label>
      <button type="button" @click="clearFilters">{{ t('pages.safesList.clearFilters') }}</button>
    </form>
    <ReportExportButtons path="/api/safe-list/export" :params="filterParams" />
    <FilterCountSummary :shown="safes.length" :filtered-count="filteredCount" :total="totalCount" :page="page" :page-size="pageSizeStore.current" />
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="restart" />
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="error" role="alert">{{ t('pages.safesList.couldNotLoad', { error }) }}</p>
    <p v-else-if="safes.length === 0">{{ t('pages.safesList.none') }}</p>
    <table v-else>
      <thead>
        <tr>
          <!-- D-441: the columns the user chose, in their order (ColumnChooser). -->
          <th v-for="col in visibleColumns" :key="col.key" :aria-sort="col.sortable ? ariaSortFor(col.key) : undefined">
            <button v-if="col.sortable" type="button" @click="toggleSort(col.key, $event)">
              {{ t(col.labelKey) }} <span aria-hidden="true">{{ sortIndicator(col.key) }}</span>
            </button>
            <template v-else>{{ t(col.labelKey) }}</template>
          </th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="safe in safes" :key="safe.safeKey">
          <template v-for="col in visibleColumns" :key="col.key">
            <td v-if="col.key === 'safeName'"><router-link :to="{ name: 'safe-detail', params: { safeKey: safe.safeKey } }">{{ safe.safeName }}</router-link></td>
            <td v-else-if="col.key === 'source'">{{ safe.source }}</td>
            <td v-else-if="col.key === 'applicationCode'"><RecordLink v-if="safe.applicationKey" kind="application" :record-key="safe.applicationKey" :label="t('pages.safeDetail.applicationValue', { name: safe.applicationName, code: safe.applicationCode })" /></td>
            <td v-else-if="col.key === 'accountCount'">{{ safe.accountCount }}</td>
            <td v-else-if="col.key === 'highestRiskScore'">
              <template v-if="safe.highestRiskScore !== null">{{ safe.highestRiskScore }}<template v-if="safe.highestRiskBandName"> ({{ safe.highestRiskBandName }})</template></template>
            </td>
            <td v-else-if="col.key === 'managingCPM'">{{ safe.managingCPM }}</td>
            <td v-else-if="col.key === 'memberCount'">{{ safe.memberCount }}</td>
            <td v-else-if="col.key === 'policyResult'">{{ policyLabel(safe.policyResult) }}<template v-if="safe.policyName"> ({{ safe.policyName }})</template></td>
          </template>
        </tr>
      </tbody>
    </table>
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="restart" />
    <p><small>{{ t('pages.safesList.sortHint') }}</small></p>
  </div>
</template>
