<script setup>
// Searchable/filterable view against /api/audit-log (AuditLogController) --
// filters map to query params, and a click on a row drills into its
// field-level changes (Design_Audit-Logging.md's Admin UI Requirements).
import { ref, computed, watch, onMounted } from 'vue'
import { useTotalCount } from '../../composables/useTotalCount'
import { useAddressState } from '../../composables/useAddressState'
import { readText, readPage, readDate, parseSort, compactQuery } from '../../utils/listQuery'
import { useLatestRequest } from '../../composables/useLatestRequest'
import { usePageSizeStore } from '../../stores/pageSize'
import FilterCountSummary from '../../components/FilterCountSummary.vue'
import Pager from '../../components/Pager.vue'
import ReportExportButtons from '../../components/ReportExportButtons.vue'
import { useI18n } from 'vue-i18n'
import { formatUtcDateTime } from '../../utils/formatLocale'
import Combobox from '../../components/Combobox.vue'
import AuditChainPanel from './AuditChainPanel.vue'

const { t } = useI18n()

const { totalCount, filteredCount, readTotalCount } = useTotalCount()
const latestRequest = useLatestRequest()
const pageSizeStore = usePageSizeStore()
const events = ref([])
const error = ref(null)
const loading = ref(true)

const eventTypeFilter = ref('')
// UI review W11-1: the event types the log can hold, for the Event Type choice; empty if the list can't be read, and the
// box is then free text as before.
const eventTypes = ref([])
const eventTypeOptions = computed(() => (eventTypeFilter.value && !eventTypes.value.includes(eventTypeFilter.value)
  ? [eventTypeFilter.value, ...eventTypes.value]
  : eventTypes.value))
const entityNameFilter = ref('')
// D-442: one record (with the entity name), e.g. from a record's History.
const entityKeyFilter = ref('')
const fromDateFilter = ref('')
const toDateFilter = ref('')

// D-231: the filters last submitted (Filter button). The grid's paging/sort
// reloads and the Export buttons both use these, never unsubmitted form edits.
const appliedFilters = ref({ eventType: '', entityName: '', entityKey: '', fromDate: '', toDate: '', performedByUserKey: '', performedByName: '' })
// UI review W11-1: who did it. The picked person (applied with the Filter button like the other filters).
const performerChoice = ref(null)

async function searchPerformers(text) {
  const response = await fetch(`/api/audit-log/performers?q=${encodeURIComponent(text)}`)
  if (!response.ok) throw new Error(t('admin.auditLogViewer.performersFailed', { status: response.status }))
  return response.json()
}

// D-124 Phase 3: pagination -- page is local to this page (not persisted);
// pageSize comes from the shared, server-persisted pageSize store.
const page = ref(1)
const pageCount = computed(() => Math.max(1, Math.ceil((filteredCount.value ?? 0) / pageSizeStore.current)))

function onPageChange(newPage) {
  page.value = newPage
  load()
}

function onPageSizeChange() {
  page.value = 1
  load()
}

// D-124 Phase 3: the filter form here submits explicitly (@submit.prevent
// ="loadFiltered" below), unlike the other five pages' watch-driven
// auto-reload -- still needs the same page-1 reset on every new filter
// submission.
function loadFiltered() {
  appliedFilters.value = {
    eventType: eventTypeFilter.value,
    entityName: entityNameFilter.value,
    entityKey: entityKeyFilter.value.trim(),
    fromDate: fromDateFilter.value,
    toDate: toDateFilter.value,
    performedByUserKey: performerChoice.value ? String(performerChoice.value.userKey) : '',
    performedByName: performerChoice.value?.displayName ?? ''
  }
  page.value = 1
  load()
}

const expandedEventKey = ref(null)
const fieldChanges = ref([])
const fieldChangesError = ref(null)

// D-42: multi-column sort, same click/shift-click pattern as Account
// Progress List and the Risk Exceptions list.
const sortColumns = ref([])
const columns = [
  { field: 'occurredAt', labelKey: 'admin.auditLogViewer.occurredAt' },
  { field: 'eventTypeName', labelKey: 'admin.auditLogViewer.eventType' },
  { field: 'performedByName', labelKey: 'admin.auditLogViewer.by' },
  { field: 'entityName', labelKey: 'admin.auditLogViewer.entity' }
]

function sortIndicator(field) {
  const idx = sortColumns.value.findIndex(s => s.field === field)
  if (idx === -1) return ''
  const arrow = sortColumns.value[idx].descending ? '▼' : '▲'
  return sortColumns.value.length > 1 ? `${arrow}${idx + 1}` : arrow
}

// D-92 (ARIA APG Sortable Table pattern) -- see AccountProgressList.vue's
// identical helper for why only the primary sort key is ever reflected here.
function ariaSortFor(field) {
  if (sortColumns.value.length === 0 || sortColumns.value[0].field !== field) return 'none'
  return sortColumns.value[0].descending ? 'descending' : 'ascending'
}

function toggleSort(field, event) {
  const existingIndex = sortColumns.value.findIndex(s => s.field === field)

  if (!event.shiftKey) {
    if (existingIndex === 0 && sortColumns.value.length === 1) {
      sortColumns.value = [{ field, descending: !sortColumns.value[0].descending }]
    } else {
      sortColumns.value = [{ field, descending: false }]
    }
    return
  }

  if (existingIndex === -1) {
    sortColumns.value = [...sortColumns.value, { field, descending: false }]
  } else {
    const updated = [...sortColumns.value]
    updated[existingIndex] = { ...updated[existingIndex], descending: !updated[existingIndex].descending }
    sortColumns.value = updated
  }
}

const sortQueryParam = computed(() =>
  sortColumns.value.map(s => `${s.field}:${s.descending ? 'desc' : 'asc'}`).join(','))

// D-231: what Export CSV / Export Excel send -- the applied filters and the current sort.
const exportParams = computed(() => {
  const { performedByName, ...filters } = appliedFilters.value // the name is only for the page's own label
  return { ...filters, sort: sortQueryParam.value }
})

async function load() {
  const request = latestRequest.begin()
  loading.value = true
  error.value = null
  try {
    const params = new URLSearchParams()
    const applied = appliedFilters.value
    if (applied.eventType) params.set('eventType', applied.eventType)
    if (applied.entityName) params.set('entityName', applied.entityName)
    if (applied.entityKey) params.set('entityKey', applied.entityKey)
    if (applied.fromDate) params.set('fromDate', applied.fromDate)
    if (applied.toDate) params.set('toDate', applied.toDate)
    if (applied.performedByUserKey) params.set('performedByUserKey', applied.performedByUserKey)
    if (sortQueryParam.value) params.set('sort', sortQueryParam.value)
    params.set('page', page.value)
    params.set('pageSize', pageSizeStore.current)

    const response = await fetch(`/api/audit-log?${params.toString()}`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    const body = await response.json()
    if (!latestRequest.isCurrent(request)) return
    readTotalCount(response)
    events.value = body
  } catch (err) {
    if (latestRequest.isCurrent(request)) error.value = err.message
  } finally {
    if (latestRequest.isCurrent(request)) loading.value = false
  }
}

// UI review W4 (D-252's pattern): the applied filters, sort and page are in the page address, so a view can be shared,
// repeated and reloaded.
const { isApplying } = useAddressState({
  sources: () => [appliedFilters.value, sortQueryParam.value, page.value],
  apply(query) {
    const applied = {
      eventType: readText(query, 'eventType'),
      entityName: readText(query, 'entityName'),
      entityKey: readText(query, 'entityKey'),
      fromDate: readDate(query, 'from'),
      toDate: readDate(query, 'to'),
      performedByUserKey: /^\d+$/.test(readText(query, 'by')) ? readText(query, 'by') : '',
      performedByName: readText(query, 'byName')
    }
    appliedFilters.value = applied
    performerChoice.value = applied.performedByUserKey ? { userKey: Number(applied.performedByUserKey), displayName: applied.performedByName || applied.performedByUserKey } : null
    eventTypeFilter.value = applied.eventType
    entityNameFilter.value = applied.entityName
    entityKeyFilter.value = applied.entityKey
    fromDateFilter.value = applied.fromDate
    toDateFilter.value = applied.toDate
    sortColumns.value = parseSort(readText(query, 'sort'), columns.map(c => c.field))
    page.value = readPage(query)
  },
  current: () => compactQuery({
    eventType: appliedFilters.value.eventType, entityName: appliedFilters.value.entityName, entityKey: appliedFilters.value.entityKey,
    from: appliedFilters.value.fromDate, to: appliedFilters.value.toDate, by: appliedFilters.value.performedByUserKey, byName: appliedFilters.value.performedByName, sort: sortQueryParam.value, page: page.value
  }, { page: 1 }),
  onApplied: load
})

onMounted(async () => {
  try {
    const response = await fetch('/api/audit-log/event-types')
    if (response.ok) {
      const names = await response.json()
      if (Array.isArray(names)) eventTypes.value = names
    }
  } catch {
    // Free text still works.
  }
})
onMounted(load)

// UI review W11-5: back to no filters, applied at once.
const anyFilter = computed(() => !!(eventTypeFilter.value || entityNameFilter.value || entityKeyFilter.value || appliedFilters.value.entityKey || fromDateFilter.value || toDateFilter.value
  || appliedFilters.value.eventType || appliedFilters.value.entityName || appliedFilters.value.fromDate || appliedFilters.value.toDate || performerChoice.value || appliedFilters.value.performedByUserKey))

function clearFilters() {
  eventTypeFilter.value = ''
  entityNameFilter.value = ''
  entityKeyFilter.value = ''
  fromDateFilter.value = ''
  toDateFilter.value = ''
  performerChoice.value = null
  loadFiltered()
}
// D-124 Phase 3: a sort change resets to page 1 -- see Targets.vue's
// identical comment for why page-size/Prev/Next changes are handled separately.
watch(sortQueryParam, () => {
  if (isApplying()) return
  page.value = 1
  load()
})

async function toggleFieldChanges(event) {
  if (expandedEventKey.value === event.auditEventKey) {
    expandedEventKey.value = null
    return
  }
  // UI review W11-3: a failed load used to be shown as "no field-level changes recorded".
  fieldChangesError.value = null
  fieldChanges.value = []
  try {
    const response = await fetch(`/api/audit-log/${event.auditEventKey}/field-changes`)
    if (response.ok) fieldChanges.value = await response.json()
    else fieldChangesError.value = t('admin.auditLogViewer.fieldChangesFailed', { reason: t('common.requestFailed', { status: response.status }) })
  } catch {
    fieldChangesError.value = t('admin.auditLogViewer.fieldChangesFailed', { reason: t('admin.auditLogViewer.noResponse') })
  }
  expandedEventKey.value = event.auditEventKey
}
</script>

<template>
  <div>
    <h2>{{ t('admin.auditLogViewer.title') }}</h2>
    <!-- D-295 -->
    <AuditChainPanel />

    <form class="filter-row" @submit.prevent="loadFiltered">
      <label class="field-label"><span class="field-label-text">{{ t('admin.auditLogViewer.eventTypeLabel') }}</span> <select v-if="eventTypes.length > 0" v-model="eventTypeFilter">
          <option value="">{{ t('admin.auditLogViewer.allEventTypes') }}</option>
          <option v-for="name in eventTypeOptions" :key="name" :value="name">{{ name }}</option>
        </select>
        <input v-else v-model="eventTypeFilter" :placeholder="t('admin.auditLogViewer.eventTypePlaceholder')" /></label>
      <label class="field-label"><span class="field-label-text">{{ t('admin.auditLogViewer.entityLabel') }}</span> <input v-model="entityNameFilter" :placeholder="t('admin.auditLogViewer.entityPlaceholder')" /></label>
      <label class="field-label"><span class="field-label-text">{{ t('admin.auditLogViewer.entityKeyLabel') }}</span> <input v-model="entityKeyFilter" class="entity-key-filter" size="10" /></label>
      <span class="field-label-text">{{ t('admin.auditLogViewer.byLabel') }}</span>
      <Combobox v-model="performerChoice" :label="t('admin.auditLogViewer.byLabel')" :search="searchPerformers" :item-key="p => p.userKey" :item-label="p => p.displayName" :placeholder="t('admin.auditLogViewer.byPlaceholder')" />
      <label class="field-label"><span class="field-label-text">{{ t('admin.auditLogViewer.fromLabel') }}</span> <input v-model="fromDateFilter" type="date" /></label>
      <label class="field-label"><span class="field-label-text">{{ t('admin.auditLogViewer.toLabel') }}</span> <input v-model="toDateFilter" type="date" /></label>
      <button type="submit" class="btn-primary">{{ t('admin.auditLogViewer.filter') }}</button>
      <button v-if="anyFilter" type="button" @click="clearFilters">{{ t('admin.auditLogViewer.clearFilters') }}</button>
    </form>

    <ReportExportButtons path="/api/audit-log/export" :params="exportParams" />
    <FilterCountSummary :shown="events.length" :filtered-count="filteredCount" :total="totalCount" :page="page" :page-size="pageSizeStore.current" />
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="onPageSizeChange" />
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="events.length === 0">{{ t('admin.auditLogViewer.noEvents') }}</p>

    <table v-else>
      <thead>
        <tr>
          <th v-for="col in columns" :key="col.field" :aria-sort="ariaSortFor(col.field)">
            <button type="button" @click="toggleSort(col.field, $event)">
              {{ t(col.labelKey) }} <span aria-hidden="true">{{ sortIndicator(col.field) }}</span>
            </button>
          </th>
          <th>{{ t('admin.auditLogViewer.detail') }}</th>
        </tr>
      </thead>
      <tbody>
        <template v-for="event in events" :key="event.auditEventKey">
          <tr>
            <td>
              <!-- D-330: a disclosure arrow and plain text, not a bordered button in every row. -->
              <button
                type="button"
                class="row-toggle"
                :aria-expanded="expandedEventKey === event.auditEventKey"
                :aria-controls="`audit-detail-${event.auditEventKey}`"
                @click="toggleFieldChanges(event)"
              >
                <span aria-hidden="true" class="row-toggle-mark">{{ expandedEventKey === event.auditEventKey ? '▾' : '▸' }}</span>
                <!-- UI review W11-4: local date and time (the stored time is UTC); the stored value is the tooltip. -->
                <time :datetime="event.occurredAt" :title="t('admin.auditLogViewer.storedUtc', { value: event.occurredAt })">{{ formatUtcDateTime(event.occurredAt) }}</time>
              </button>
            </td>
            <td>{{ event.eventTypeName }}</td>
            <td>{{ event.performedByName }}</td>
            <td>{{ event.entityName }} {{ event.entityKey }}</td>
            <td>{{ event.detail }}</td>
          </tr>
          <tr v-if="expandedEventKey === event.auditEventKey" :id="`audit-detail-${event.auditEventKey}`">
            <td colspan="5">
              <p v-if="event.reason"><strong>{{ t('admin.auditLogViewer.reason') }}</strong> {{ event.reason }}</p>
              <p v-if="fieldChangesError" role="alert">{{ fieldChangesError }}</p>
              <p v-else-if="fieldChanges.length === 0">{{ t('admin.auditLogViewer.noFieldChanges') }}</p>
              <table v-else>
                <thead><tr><th>{{ t('admin.auditLogViewer.field') }}</th><th>{{ t('admin.auditLogViewer.oldValue') }}</th><th>{{ t('admin.auditLogViewer.newValue') }}</th></tr></thead>
                <tbody>
                  <tr v-for="change in fieldChanges" :key="change.fieldName">
                    <td>{{ change.fieldName }}</td>
                    <td>{{ change.oldValue }}</td>
                    <td>{{ change.newValue }}</td>
                  </tr>
                </tbody>
              </table>
            </td>
          </tr>
        </template>
      </tbody>
    </table>
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="onPageSizeChange" />
  </div>
</template>
