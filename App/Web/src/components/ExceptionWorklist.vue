<script setup>
// D-421: the two Risk Exception worklists (approval and overdue review) on GET /api/risk-exceptions with a fixed
// status, so they get the list's scope filter, sort, paging and export. Each page passes its status, its own text
// (already translated, so every key stays greppable in the page), whether to show Approved By, the sort it starts
// with, and the permission it needs (shown as noPermission without it; the API still enforces its own).
import RecordLink from './RecordLink.vue'
import { ref, computed, onMounted, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRightsStore } from '../stores/rights'
import { useTotalCount } from '../composables/useTotalCount'
import { useLatestRequest } from '../composables/useLatestRequest'
import { usePageSizeStore } from '../stores/pageSize'
import { formatDate } from '../utils/formatDate'
import FilterCountSummary from './FilterCountSummary.vue'
import Pager from './Pager.vue'
import ReportExportButtons from './ReportExportButtons.vue'
import ScopeFilters from './ScopeFilters.vue'
import { useRouteScope } from '../composables/useRouteScope'
import { appendScope, scopeQuery } from '../utils/scopeFilter'

const props = defineProps({
  status: { type: String, required: true },
  title: { type: String, required: true },
  intro: { type: String, required: true },
  none: { type: String, required: true },
  noPermission: { type: String, default: '' },
  showApprovedBy: { type: Boolean, default: false },
  showRequestedBy: { type: Boolean, default: false },   // D-426: the approval worklist
  initialSort: { type: Array, default: () => [] },
  requiredPermission: { type: String, default: null }
})

const { t } = useI18n()
const rights = useRightsStore()
const { totalCount, filteredCount, readTotalCount } = useTotalCount()
const latestRequest = useLatestRequest()
const pageSizeStore = usePageSizeStore()

const allowed = computed(() => !props.requiredPermission || rights.hasPermission(props.requiredPermission))
const exceptions = ref([])
const error = ref(null)
const loading = ref(true)
const scopeTypeFilter = ref('')
const page = ref(1)
const pageCount = computed(() => Math.max(1, Math.ceil((filteredCount.value ?? 0) / pageSizeStore.current)))
const sortColumns = ref([...props.initialSort])
// D-438: the dashboard's filters (from its exception cards), in the address; "scope" here is already Account/Application.
const filters = useRouteScope(() => restart())

const columns = computed(() => [
  { field: 'exceptionID', labelKey: 'pages.riskExceptionsList.colExceptionId' },
  { field: 'scopeName', labelKey: 'pages.riskExceptionsList.colScope' },
  ...(props.showApprovedBy ? [{ field: 'approvedByName', labelKey: 'pages.riskExceptionsList.colApprovedBy' }] : []),
  ...(props.showRequestedBy ? [{ field: 'requestedByName', labelKey: 'pages.riskExceptionsList.colRequestedBy' }] : []),
  { field: 'reviewDate', labelKey: 'pages.riskExceptionsList.colReviewDate' }
])

const sortQueryParam = computed(() => sortColumns.value.map(s => `${s.field}:${s.descending ? 'desc' : 'asc'}`).join(','))
const exportParams = computed(() => ({
  status: props.status,
  scopeType: scopeTypeFilter.value || undefined,
  sort: sortQueryParam.value || undefined,
  ...scopeQuery(filters.value)
}))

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
}

async function load() {
  if (!allowed.value) {
    loading.value = false
    return
  }
  const request = latestRequest.begin()
  loading.value = true
  error.value = null
  try {
    const params = new URLSearchParams({ status: props.status })
    if (scopeTypeFilter.value) params.set('scopeType', scopeTypeFilter.value)
    if (sortQueryParam.value) params.set('sort', sortQueryParam.value)
    params.set('page', page.value)
    params.set('pageSize', pageSizeStore.current)
    appendScope(params, filters.value)
    const response = await fetch(`/api/risk-exceptions?${params.toString()}`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    const body = await response.json()
    if (!latestRequest.isCurrent(request)) return
    readTotalCount(response)
    exceptions.value = body
  } catch (err) {
    if (latestRequest.isCurrent(request)) error.value = err.message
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

watch([scopeTypeFilter, sortQueryParam], restart)
onMounted(load)
</script>

<template>
  <div>
    <h2>{{ title }}</h2>
    <p>{{ intro }}</p>
    <p v-if="!allowed" role="alert">{{ noPermission }}</p>
    <template v-else>
      <ScopeFilters v-model="filters" />
      <p class="filter-row">
        <label class="field-label"><span class="field-label-text">{{ t('pages.riskExceptionsList.scope') }}</span>
          <select v-model="scopeTypeFilter">
            <option value="">{{ t('pages.riskExceptionsList.all') }}</option>
            <option value="Account">{{ t('pages.riskExceptionsList.account') }}</option>
            <option value="Application">{{ t('pages.riskExceptionsList.application') }}</option>
          </select>
        </label>
      </p>
      <ReportExportButtons path="/api/risk-exceptions/export" :params="exportParams" />
      <FilterCountSummary :shown="exceptions.length" :filtered-count="filteredCount" :total="totalCount" :page="page" :page-size="pageSizeStore.current" />
      <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="restart" />
      <p v-if="loading" role="status">{{ t('common.loading') }}</p>
      <p v-else-if="error" role="alert">{{ t('pages.riskExceptionsList.couldNotLoad', { error }) }}</p>
      <p v-else-if="exceptions.length === 0">{{ none }}</p>
      <table v-else>
        <thead>
          <tr>
            <th v-for="col in columns" :key="col.field" :aria-sort="ariaSortFor(col.field)">
              <button type="button" @click="toggleSort(col.field, $event)">
                {{ t(col.labelKey) }} <span aria-hidden="true">{{ sortIndicator(col.field) }}</span>
              </button>
            </th>
            <th>{{ t('pages.riskExceptionsList.colJustification') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="exception in exceptions" :key="exception.exceptionKey">
            <td><router-link :to="{ name: 'risk-exception-edit', params: { exceptionKey: exception.exceptionKey } }">{{ exception.exceptionID }}</router-link></td>
            <td>
              {{ exception.scopeType }}:
              <router-link v-if="exception.accountKey" :to="{ name: 'account-progress-detail', params: { accountKey: exception.accountKey } }">{{ exception.scopeName }}</router-link>
              <RecordLink v-else kind="application" :record-key="exception.applicationKey ?? null" :label="exception.scopeName" />
            </td>
            <td v-if="showApprovedBy">{{ exception.approvedByName }}</td>
            <td v-if="showRequestedBy">{{ exception.requestedByName }}</td>
            <td>{{ formatDate(exception.reviewDate) }}</td>
            <td>{{ exception.justification }}</td>
          </tr>
        </tbody>
      </table>
      <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="restart" />
      <p><small>{{ t('pages.riskExceptionsList.sortHint') }}</small></p>
    </template>
  </div>
</template>
