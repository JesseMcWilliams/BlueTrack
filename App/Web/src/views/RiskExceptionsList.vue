<script setup>
// Calls GET /api/risk-exceptions (RiskExceptionsController) -- D-42:
// stacked filters (status/scope type) plus multi-column sort, same pattern
// as AccountProgressList.vue.
import RecordLink from '../components/RecordLink.vue'
import { ref, computed, watch, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useAddressState } from '../composables/useAddressState'
import { useListStateStore } from '../stores/listState'
import { readText, readOneOf, readPage, parseSort, compactQuery } from '../utils/listQuery'
import { useRightsStore } from '../stores/rights'
import { formatDate } from '../utils/formatDate'
import { useTotalCount } from '../composables/useTotalCount'
import { useLatestRequest } from '../composables/useLatestRequest'
import { usePageSizeStore } from '../stores/pageSize'
import FilterCountSummary from '../components/FilterCountSummary.vue'
import ReportExportButtons from '../components/ReportExportButtons.vue'
import Pager from '../components/Pager.vue'
import SelectionBar from '../components/SelectionBar.vue'
import BulkFieldEditor from '../components/BulkFieldEditor.vue'
import BulkReasonForm from '../components/BulkReasonForm.vue'
import BulkResultSummary from '../components/BulkResultSummary.vue'
import SavedViews from '../components/SavedViews.vue'
import ColumnChooser from '../components/ColumnChooser.vue'
import { useListColumns } from '../composables/useListColumns'
import { useListSelectionStore } from '../stores/listSelection'
import { useBulkAction } from '../composables/useBulkAction'
import { formatCount } from '../utils/formatCount'
import { useI18n } from 'vue-i18n'

const { t } = useI18n()

const router = useRouter()
const listState = useListStateStore()
const rights = useRightsStore()
const { totalCount, filteredCount, readTotalCount } = useTotalCount()
const latestRequest = useLatestRequest()
const pageSizeStore = usePageSizeStore()
const exceptions = ref([])
const error = ref(null)
const loading = ref(true)
// D-384: Active by default, so revoked exceptions are out of the way; All shows every status.
const statusFilter = ref('Active')
const scopeTypeFilter = ref('')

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

const sortColumns = ref([])

const columns = [
  { field: 'exceptionID', labelKey: 'pages.riskExceptionsList.colExceptionId' },
  { field: 'scopeName', labelKey: 'pages.riskExceptionsList.colScope' },
  { field: 'approvedByName', labelKey: 'pages.riskExceptionsList.colApprovedBy' },
  { field: 'approvalDate', labelKey: 'pages.riskExceptionsList.colApprovalDate' },
  { field: 'reviewDate', labelKey: 'pages.riskExceptionsList.colReviewDate' },
  { field: 'statusName', labelKey: 'pages.riskExceptionsList.colStatus' }
]

// D-441: the columns the user chose for this list (the first, the record's name, always shows first); exports keep every column.
const listColumns = useListColumns('risk-exceptions', [
  ...columns.map(c => ({ key: c.field, labelKey: c.labelKey, sortable: true })),
  { key: 'approvals', labelKey: 'pages.riskExceptionsList.colApprovals', sortable: false },
  { key: 'justification', labelKey: 'pages.riskExceptionsList.colJustification', sortable: false },
  { key: 'source', labelKey: 'pages.riskExceptionsList.colSource', sortable: false },
])
const { visibleColumns } = listColumns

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

// D-420: the export gets the list's filters and sort, not its page.
const exportParams = computed(() => ({
  status: statusFilter.value !== 'All' ? statusFilter.value : undefined,
  scopeType: scopeTypeFilter.value || undefined,
  sort: sortQueryParam.value || undefined
}))
const sortQueryParam = computed(() =>
  sortColumns.value.map(s => `${s.field}:${s.descending ? 'desc' : 'asc'}`).join(','))

async function load() {
  const request = latestRequest.begin()
  loading.value = true
  error.value = null
  try {
    const params = new URLSearchParams()
    if (statusFilter.value !== 'All') params.set('status', statusFilter.value)
    if (scopeTypeFilter.value) params.set('scopeType', scopeTypeFilter.value)
    if (sortQueryParam.value) params.set('sort', sortQueryParam.value)
    params.set('page', page.value)
    params.set('pageSize', pageSizeStore.current)

    const response = await fetch(`/api/risk-exceptions?${params.toString()}`)
    if (!response.ok) {
      throw new Error(t('common.requestFailed', { status: response.status }))
    }
    const body = await response.json()
    if (!latestRequest.isCurrent(request)) return
    readTotalCount(response)
    exceptions.value = body
    listState.rememberOrder('risk-exceptions-list', body.map(e => e.exceptionKey))   // D-425: Previous and Next on a record's page
  } catch (err) {
    if (latestRequest.isCurrent(request)) error.value = err.message
  } finally {
    if (latestRequest.isCurrent(request)) loading.value = false
  }
}

// UI review W4 (D-252's pattern): the filters, sort and page are in the page address, so a filtered list survives
// opening an exception and coming back, a reload and a pasted link.
const { isApplying } = useAddressState({
  sources: () => [statusFilter.value, scopeTypeFilter.value, sortQueryParam.value, page.value],
  apply(query) {
    statusFilter.value = readOneOf(query, 'status', ['All', 'Active', 'Pending', 'Rejected', 'Expired', 'Revoked'], 'Active')
    scopeTypeFilter.value = readOneOf(query, 'scopeType', ['Account', 'Application'], '')
    sortColumns.value = parseSort(readText(query, 'sort'), columns.map(c => c.field))
    page.value = readPage(query)
  },
  current: () => compactQuery({ status: statusFilter.value, scopeType: scopeTypeFilter.value, sort: sortQueryParam.value, page: page.value }, { status: 'Active', page: 1 }),
  remember: (query) => listState.remember('risk-exceptions-list', query),
  onApplied: load
})

onMounted(load)

// D-190: bulk re-approve (new review date) and bulk revoke (reason
// required) through the shared selection bar, for ApproveExceptions.
const canApprove = computed(() => rights.hasPermission('ApproveExceptions'))
const selection = useListSelectionStore('riskExceptions')
const { saving: bulkSaving, result: bulkResult, error: bulkError, run: runBulk } = useBulkAction(selection)
const bulkPanel = ref(null) // 'extend' | 'revoke' | 'approve' | 'reject'
const newReviewDate = ref('')
const approveComment = ref('')
const pageKeys = computed(() => exceptions.value.map(e => e.exceptionKey))
const keysUrl = computed(() => {
  const params = new URLSearchParams()
  if (statusFilter.value !== 'All') params.set('status', statusFilter.value)
  if (scopeTypeFilter.value) params.set('scopeType', scopeTypeFilter.value)
  return `/api/risk-exceptions/keys?${params.toString()}`
})

async function bulkExtend() {
  if (await runBulk('/api/risk-exceptions/bulk-extend-review', { newReviewDate: newReviewDate.value }, t('pages.riskExceptionsList.verbReapproved'))) {
    bulkPanel.value = null
    await load()
  }
}

// D-426: one approval from the signed-in user on each selected Pending exception (comment optional), or a rejection (comment required).
async function bulkApprove() {
  if (await runBulk('/api/risk-exceptions/bulk-approve', { comment: approveComment.value.trim() || null }, t('pages.riskExceptionsList.verbApproved'))) {
    bulkPanel.value = null
    approveComment.value = ''
    await load()
  }
}

async function bulkReject(comment) {
  if (await runBulk('/api/risk-exceptions/bulk-reject', { comment }, t('pages.riskExceptionsList.verbRejected'))) {
    bulkPanel.value = null
    await load()
  }
}

async function bulkRevoke(reason) {
  if (await runBulk('/api/risk-exceptions/bulk-revoke', { reason }, t('pages.riskExceptionsList.verbRevoked'))) {
    bulkPanel.value = null
    await load()
  }
}
// D-124 Phase 3: a filter/sort change resets to page 1 -- see Targets.vue's
// identical comment for why page-size/Prev/Next changes are handled separately.
watch([statusFilter, scopeTypeFilter, sortQueryParam], () => {
  if (isApplying()) return
  page.value = 1
  load()
})
</script>

<template>
  <div>
    <h1>{{ t('pages.riskExceptionsList.title') }}</h1>
    <p v-if="canApprove || rights.hasPermission('RequestExceptions')">
      <button type="button" class="btn-primary" @click="router.push({ name: 'risk-exception-create' })">{{ t('pages.riskExceptionsList.newException') }}</button>
      <button v-if="canApprove" type="button" @click="router.push({ name: 'risk-exceptions-bulk-import' })">{{ t('pages.riskExceptionsList.bulkActions') }}</button>
    </p>
    <!-- UI review W3-6: the two worklists are reachable from here, not only from the Dashboard. -->
    <p>
      <router-link :to="{ name: 'risk-exceptions-overdue-worklist' }">{{ t('pages.riskExceptionsList.overdueLink') }}</router-link>
      <template v-if="rights.hasPermission('ApproveExceptions')">
        |
        <router-link :to="{ name: 'risk-exceptions-approval-worklist' }">{{ t('pages.riskExceptionsList.approvalLink') }}</router-link>
      </template>
    </p>
    <!-- D-440: saved views of this list. -->
    <SavedViews list="risk-exceptions" :columns="listColumns.visible.value" @apply-columns="listColumns.setColumns" />
    <ColumnChooser :columns="listColumns" />
    <p class="filter-row">
      <label class="field-label"><span class="field-label-text">{{ t('pages.riskExceptionsList.status') }}</span>
        <select v-model="statusFilter">
          <option value="All">{{ t('pages.riskExceptionsList.all') }}</option>
          <option value="Active">{{ t('common.active') }}</option>
          <option value="Pending">{{ t('pages.riskExceptionsList.pending') }}</option>
          <option value="Rejected">{{ t('pages.riskExceptionsList.rejected') }}</option>
          <option value="Expired">{{ t('pages.riskExceptionsList.expired') }}</option>
          <option value="Revoked">{{ t('pages.riskExceptionsList.revoked') }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('pages.riskExceptionsList.scope') }}</span>
        <select v-model="scopeTypeFilter">
          <option value="">{{ t('pages.riskExceptionsList.all') }}</option>
          <option value="Account">{{ t('pages.riskExceptionsList.account') }}</option>
          <option value="Application">{{ t('pages.riskExceptionsList.application') }}</option>
        </select>
      </label>
    </p>
    <template v-if="canApprove">
      <SelectionBar :selection="selection" :page-keys="pageKeys" :filtered-count="filteredCount" :keys-url="keysUrl" :toggle-label="t('pages.riskExceptionsList.selectToggle')">
        <button type="button" class="btn-primary" :disabled="selection.count === 0" @click="bulkPanel = 'extend'">{{ t('pages.riskExceptionsList.extendReviewEllipsis') }}</button>
        <button type="button" :disabled="selection.count === 0" @click="bulkPanel = 'revoke'">{{ t('pages.riskExceptionsList.revokeEllipsis') }}</button>
        <button type="button" :disabled="selection.count === 0" @click="bulkPanel = 'approve'">{{ t('pages.riskExceptionsList.approveEllipsis') }}</button>
        <button type="button" :disabled="selection.count === 0" @click="bulkPanel = 'reject'">{{ t('pages.riskExceptionsList.rejectEllipsis') }}</button>
      </SelectionBar>
      <form v-if="bulkPanel === 'approve'" class="bulk-panel" @submit.prevent="bulkApprove">
        <label class="field-label"><span class="field-label-text">{{ t('pages.riskExceptionsList.approveCommentLabel', { count: formatCount(selection.count) }) }}</span> <input v-model="approveComment" size="60" maxlength="1000" /></label>
        <button type="submit" class="btn-primary" :disabled="bulkSaving">{{ t('pages.riskExceptionsList.approve') }}</button>
        <button type="button" @click="bulkPanel = null">{{ t('common.cancel') }}</button>
        <br /><small>{{ t('pages.riskExceptionsList.approveHint') }}</small>
      </form>
      <BulkReasonForm v-if="bulkPanel === 'reject'" :action="t('pages.riskExceptionsList.rejectAction', { count: formatCount(selection.count) })" :button-label="t('pages.riskExceptionsList.reject')" :saving="bulkSaving" @submit="bulkReject" @cancel="bulkPanel = null" />
      <form v-if="bulkPanel === 'extend'" class="bulk-panel" @submit.prevent="bulkExtend">
        <label class="field-label"><span class="field-label-text">{{ t('pages.riskExceptionsList.newReviewDate', { count: formatCount(selection.count) }) }}</span> <input v-model="newReviewDate" type="date" required /></label>
        <button type="submit" class="btn-primary" :disabled="bulkSaving || !newReviewDate">{{ t('pages.riskExceptionsList.extendReview') }}</button>
        <button type="button" @click="bulkPanel = null">{{ t('common.cancel') }}</button>
        <br /><small>{{ t('pages.riskExceptionsList.extendHint') }}</small>
      </form>
      <BulkReasonForm v-if="bulkPanel === 'revoke'" :action="t('pages.riskExceptionsList.revokeAction', { count: formatCount(selection.count) })" :button-label="t('pages.riskExceptionsList.revoke')" :saving="bulkSaving" @submit="bulkRevoke" @cancel="bulkPanel = null" />
      <p v-if="bulkError" role="alert">{{ bulkError }}</p>
      <BulkResultSummary v-if="bulkResult" :result="bulkResult" />
    </template>
    <ReportExportButtons path="/api/risk-exceptions/export" :params="exportParams" />
    <FilterCountSummary :shown="exceptions.length" :filtered-count="filteredCount" :total="totalCount" :page="page" :page-size="pageSizeStore.current" />
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="onPageSizeChange" />
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="error" role="alert">{{ t('pages.riskExceptionsList.couldNotLoad', { error }) }}</p>
    <p v-else-if="exceptions.length === 0">{{ t('pages.riskExceptionsList.noneFound') }}</p>
    <table v-else>
      <thead>
        <tr>
          <th v-if="canApprove && selection.enabled"><span class="visually-hidden">{{ t('pages.riskExceptionsList.selected') }}</span></th>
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
        <tr v-for="exception in exceptions" :key="exception.exceptionKey">
          <td v-if="canApprove && selection.enabled"><input type="checkbox" :checked="selection.isSelected(exception.exceptionKey)" :aria-label="t('pages.riskExceptionsList.selectRow', { id: exception.exceptionID })" @change="selection.toggle(exception.exceptionKey)" /></td>
          <template v-for="col in visibleColumns" :key="col.key">
            <td v-if="col.key === 'exceptionID'"><router-link :to="{ name: 'risk-exception-edit', params: { exceptionKey: exception.exceptionKey } }">{{ exception.exceptionID }}</router-link></td>
            <td v-else-if="col.key === 'scopeName'">
              {{ exception.scopeType }}:
              <!-- UI review W3-6: the account is one click away; D-424: so is the application, for those who may open it. -->
              <router-link v-if="exception.accountKey" :to="{ name: 'account-progress-detail', params: { accountKey: exception.accountKey } }" @click.stop>{{ exception.scopeName }}</router-link>
              <RecordLink v-else kind="application" :record-key="exception.applicationKey ?? null" :label="exception.scopeName" @click.stop />
            </td>
            <td v-else-if="col.key === 'approvedByName'">{{ exception.approvedByName }}</td>
            <td v-else-if="col.key === 'approvalDate'">{{ formatDate(exception.approvalDate) }}</td>
            <td v-else-if="col.key === 'reviewDate'">{{ formatDate(exception.reviewDate) }}</td>
            <td v-else-if="col.key === 'statusName'">{{ exception.statusName }}</td>
            <td v-else-if="col.key === 'approvals'">{{ exception.approvalsRequired > 0 ? t('pages.riskExceptionsList.approvalsValue', { count: exception.approvalCount, required: exception.approvalsRequired }) : '' }}</td>
            <td v-else-if="col.key === 'justification'">{{ exception.justification }}</td>
            <td v-else-if="col.key === 'source'">
              <template v-if="exception.sourceTool">
                <a v-if="exception.sourceUrl" :href="exception.sourceUrl" target="_blank" rel="noopener noreferrer">{{ exception.sourceTool }} {{ exception.sourceExceptionId }}</a>
                <template v-else>{{ exception.sourceTool }} {{ exception.sourceExceptionId }}</template>
              </template>
            </td>
          </template>
        </tr>
      </tbody>
    </table>
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="onPageSizeChange" />
    <p><small>{{ t('pages.riskExceptionsList.sortHint') }}</small></p>
  </div>
</template>
