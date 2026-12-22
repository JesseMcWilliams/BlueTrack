<script setup>
// Design_Risk-Scoring.md, D-101-105, Phase A: single add/edit/delete for
// Access Groups -- a privileged-access group in the MANAGED environment
// (e.g. an AD "Server Admins" group), distinct from CyberArk's own
// dim_group (Safe permissions) and web.identity_group_role_map (this
// app's own login/authorization mapping). Phase B adds bulk CSV upload for
// the group inventory itself plus its two mapping feeds (which Targets it
// reaches, which Accounts belong to it).
//
// D-121: promoted out of the Admin hub to a top-level nav entry (Analyst
// now has ManageAccessGroups too, same as Admin); adds SOR Type (a new
// controlled dimension, web.dim_sor_type) and SOR Address (free text) --
// additive alongside the existing GroupScope/FoundOnTargetKey, which are
// unchanged -- plus surfaces the already-existing DiscoverySource column,
// previously never shown here. Also adds this page's first-ever filter/sort
// support (scope/SOR type, sortable column headers) and the app-wide
// "Showing N of M total" count summary (X-Total-Count).
//
// D-124 Phase 4: Add/Edit moved to its own routed page (AccessGroupEdit.vue,
// access-group-create/access-group-edit) -- this page no longer owns an
// inline editing/startCreate/startEdit/cancelEdit form at all; "+ New
// Access Group" and each row's "Edit" are now router-link navigations.
//
// D-124 Phase 5: the 3 always-visible inline "Bulk Import" sections (and
// their importState/onFileChange/importFile script logic) moved off this
// page onto AccessGroupsBulkImport.vue, reached via the "Bulk Actions"
// header link below.
import RecordLink from '../components/RecordLink.vue'
import { ref, computed, onMounted, watch, nextTick } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useListStateStore } from '../stores/listState'
import { readText, readOneOf, readPage, parseSort, compactQuery, sameQuery } from '../utils/listQuery'
import { useTotalCount } from '../composables/useTotalCount'
import { useLatestRequest } from '../composables/useLatestRequest'
import { confirmDelete } from '../composables/useConfirmDialog'
import { usePageSizeStore } from '../stores/pageSize'
import FilterCountSummary from '../components/FilterCountSummary.vue'
import ReportExportButtons from '../components/ReportExportButtons.vue'
import Pager from '../components/Pager.vue'
import SelectionBar from '../components/SelectionBar.vue'
import BulkFieldEditor from '../components/BulkFieldEditor.vue'
import BulkReasonForm from '../components/BulkReasonForm.vue'
import BulkResultSummary from '../components/BulkResultSummary.vue'
import { useListSelectionStore } from '../stores/listSelection'
import { useBulkAction } from '../composables/useBulkAction'
import { formatCount } from '../utils/formatCount'
import { formatDate } from '../utils/formatDate'
import { useI18n } from 'vue-i18n'
import EmptyListMessage from '../components/EmptyListMessage.vue'
import SavedViews from '../components/SavedViews.vue'
import ColumnChooser from '../components/ColumnChooser.vue'
import { useListColumns } from '../composables/useListColumns'

const { t } = useI18n()

const router = useRouter()
const route = useRoute()
const listState = useListStateStore()
const items = ref([])
const sorTypes = ref([])
const error = ref(null)
const loading = ref(true)

const { totalCount, filteredCount, readTotalCount } = useTotalCount()
const latestRequest = useLatestRequest()
const pageSizeStore = usePageSizeStore()

const scopeFilter = ref('')
const sorTypeFilter = ref('')
// D-409: one tag ('' = any), from the tags in use.
const tagFilter = ref('')
const tagsInUse = ref([])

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
  { field: 'groupName', labelKey: 'pages.accessGroups.colName' },
  { field: 'groupIdentifier', labelKey: 'pages.accessGroups.colIdentifier' },
  { field: 'groupScope', labelKey: 'pages.accessGroups.colScope' },
  { field: 'sorTypeName', labelKey: 'pages.accessGroups.colSorType' },
  { field: 'baseRiskScore', labelKey: 'pages.accessGroups.colBaseRisk' },
  { field: 'computedRiskScore', labelKey: 'pages.accessGroups.colComputedRisk' }
]

// D-441: the columns the user chose for this list (the first, the record's name, always shows first); exports keep every column.
const listColumns = useListColumns('access-groups', [
  ...columns.map(c => ({ key: c.field, labelKey: c.labelKey, sortable: true })),
  { key: 'tags', labelKey: 'pages.accessGroups.colTags', sortable: false },
  { key: 'sorAddress', labelKey: 'pages.accessGroups.colSorAddress', sortable: false },
  { key: 'discoverySource', labelKey: 'pages.accessGroups.colDiscoverySource', sortable: false },
])
const { visibleColumns } = listColumns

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
  groupScope: scopeFilter.value || undefined,
  sorTypeName: sorTypeFilter.value || undefined,
  tag: tagFilter.value || undefined,
  sort: sortQueryParam.value || undefined
}))
const sortQueryParam = computed(() =>
  sortColumns.value.map(s => `${s.field}:${s.descending ? 'desc' : 'asc'}`).join(','))

// UI review W4 (D-252's pattern): the filters, sort and page are in the page address, so a filtered list survives
// opening a record and coming back, a reload and a pasted link.
const LIST_ROUTE = 'access-groups'
const QUERY_DEFAULTS = { page: 1 }
let applyingAddress = false

function applyAddress(query) {
  scopeFilter.value = readOneOf(query, 'scope', ['Domain', 'Local'], '')
  sorTypeFilter.value = readText(query, 'sorType')
  tagFilter.value = readText(query, 'tag')
  sortColumns.value = parseSort(readText(query, 'sort'), columns.map(c => c.field))
  page.value = readPage(query)
}

function currentAddress() {
  return compactQuery({ scope: scopeFilter.value, sorType: sorTypeFilter.value, tag: tagFilter.value, sort: sortQueryParam.value, page: page.value }, QUERY_DEFAULTS)
}

applyAddress(route.query)
listState.remember(LIST_ROUTE, currentAddress())

function writeAddress() {
  if (applyingAddress) return
  const query = currentAddress()
  listState.remember(LIST_ROUTE, query)
  if (!sameQuery(query, route.query)) router.replace({ query })
}

async function load() {
  const request = latestRequest.begin()
  loading.value = true
  error.value = null // UI review W4-6: a retry clears the last failure
  try {
    const params = new URLSearchParams()
    if (scopeFilter.value) params.set('groupScope', scopeFilter.value)
    if (sorTypeFilter.value) params.set('sorTypeName', sorTypeFilter.value)
    if (tagFilter.value) params.set('tag', tagFilter.value)
    if (sortQueryParam.value) params.set('sort', sortQueryParam.value)
    params.set('page', page.value)
    params.set('pageSize', pageSizeStore.current)

    const groupsResponse = await fetch(`/api/admin/access-groups?${params.toString()}`)
    if (!groupsResponse.ok) throw new Error(t('common.requestFailed', { status: groupsResponse.status }))
    const body = await groupsResponse.json()
    if (!latestRequest.isCurrent(request)) return
    readTotalCount(groupsResponse)
    items.value = body
    listState.rememberOrder(LIST_ROUTE, body.map(x => x.accessGroupKey))   // D-425: Previous and Next on a record's page
  } catch (err) {
    if (latestRequest.isCurrent(request)) {
      error.value = err.message
      items.value = [] // UI review W4-6: not the stale rows of the last good load
    }
  } finally {
    if (latestRequest.isCurrent(request)) loading.value = false
  }
}

onMounted(async () => {
  try {
    const sorTypesResponse = await fetch('/api/admin/access-groups/sor-types')
    if (sorTypesResponse.ok) sorTypes.value = await sorTypesResponse.json()
  } catch {
    // Non-fatal -- the SOR Type dropdown just won't have options if this fails.
  }
  await Promise.all([load(), loadTags()])
})

// D-124 Phase 3: a filter/sort change resets to page 1 -- see Targets.vue's
// identical comment for why page-size/Prev/Next changes are handled separately.
// D-409: the tags in use, for the Tag filter (shared with Targets). Non-fatal: the filter just has no options.
async function loadTags() {
  try {
    const response = await fetch('/api/admin/access-groups/tags')
    if (response.ok) tagsInUse.value = (await response.json()).map(tag => tag?.tagName).filter(Boolean)
  } catch {
    // Non-fatal.
  }
}

watch([scopeFilter, sorTypeFilter, tagFilter, sortQueryParam], () => {
  if (applyingAddress) return
  page.value = 1
  load()
})

watch([scopeFilter, sorTypeFilter, tagFilter, sortQueryParam, page], writeAddress, { flush: 'post' })

// Back and Forward (or a link to this list while it is open) change the address under the page: show what it says.
watch(() => route.query, async (query) => {
  if (route.name !== LIST_ROUTE || sameQuery(query, currentAddress())) return
  applyingAddress = true
  applyAddress(query)
  await nextTick()
  applyingAddress = false
  listState.remember(LIST_ROUTE, currentAddress())
  load()
})

// D-190: bulk edit and bulk delete (reason required) through the shared
// selection bar, as on Account Progress.
const selection = useListSelectionStore('accessGroups')
const { saving: bulkSaving, result: bulkResult, error: bulkError, run: runBulk } = useBulkAction(selection)
const bulkPanel = ref(null) // 'edit' | 'delete'
const pageKeys = computed(() => items.value.map(i => i.accessGroupKey))
const keysUrl = computed(() => {
  const params = new URLSearchParams()
  if (scopeFilter.value) params.set('groupScope', scopeFilter.value)
  if (sorTypeFilter.value) params.set('sorTypeName', sorTypeFilter.value)
  if (tagFilter.value) params.set('tag', tagFilter.value)
  return `/api/admin/access-groups/keys?${params.toString()}`
})
const bulkFields = computed(() => [
  { field: 'GroupScope', label: t('pages.accessGroups.fieldScope'), type: 'select', required: true, options: [{ value: 'Domain', label: t('pages.accessGroups.domain') }, { value: 'Local', label: t('pages.accessGroups.local') }] },
  { field: 'BaseRiskScore', label: t('pages.accessGroups.fieldBaseRiskScore'), type: 'number' },
  { field: 'Description', label: t('common.description'), type: 'text' },
  // D-409: comma-separated.
  { field: 'AddTags', label: t('pages.accessGroups.fieldAddTags'), type: 'text', placeholder: t('pages.accessGroups.tagsPlaceholder') },
  { field: 'RemoveTags', label: t('pages.accessGroups.fieldRemoveTags'), type: 'text', placeholder: t('pages.accessGroups.tagsPlaceholder') }
])

async function bulkEdit(payload) {
  if (await runBulk('/api/admin/access-groups/bulk-edit', payload, t('pages.accessGroups.verbUpdated'))) {
    bulkPanel.value = null
    await load()
  }
}

async function bulkDelete(reason) {
  if (await runBulk('/api/admin/access-groups/bulk-delete', { reason }, t('pages.accessGroups.verbDeleted'))) {
    bulkPanel.value = null
    await load()
  }
}

async function remove(item) {
  // D-129/D-131: a structured Name/Scope/Address/Source summary (rendered
  // indented, set off from the title/warning) -- Access Group's own
  // fields map onto this exactly (GroupScope/SorAddress/DiscoverySource).
  const message = {
    title: t('pages.accessGroups.confirmTitle'),
    details: [
      t('pages.accessGroups.confirmName', { name: item.groupName }),
      t('pages.accessGroups.confirmScope', { scope: item.groupScope }),
      t('pages.accessGroups.confirmAddress', { address: item.sorAddress ?? '—' }),
      t('pages.accessGroups.confirmSource', { source: item.discoverySource ?? '—' })
    ],
    warning: t('pages.accessGroups.confirmWarning')
  }
  if (!(await confirmDelete(message))) return
  const response = await fetch(`/api/admin/access-groups/${item.accessGroupKey}`, { method: 'DELETE' })
  if (!response.ok) {
    error.value = t('pages.accessGroups.deleteFailed', { status: response.status })
    return
  }
  await load()
}
</script>

<template>
  <div>
    <h1>{{ t('pages.accessGroups.title') }}</h1>
    <p>{{ t('pages.accessGroups.intro') }}</p>
    <p>
      <button type="button" class="btn-primary" @click="router.push({ name: 'access-group-create' })">{{ t('pages.accessGroups.newAccessGroup') }}</button>
      <button type="button" @click="router.push({ name: 'access-groups-bulk-import' })">{{ t('pages.accessGroups.bulkActions') }}</button>
    </p>
    <p v-if="error" role="alert">{{ error }}</p>

    <!-- D-440: saved views of this list. -->
    <SavedViews list="access-groups" :columns="listColumns.visible.value" @apply-columns="listColumns.setColumns" />
    <ColumnChooser :columns="listColumns" />
    <p class="filter-row">
      <label class="field-label"><span class="field-label-text">{{ t('pages.accessGroups.scope') }}</span>
        <select v-model="scopeFilter">
          <option value="">{{ t('pages.accessGroups.all') }}</option>
          <option value="Domain">{{ t('pages.accessGroups.domain') }}</option>
          <option value="Local">{{ t('pages.accessGroups.local') }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('pages.accessGroups.sorType') }}</span>
        <select v-model="sorTypeFilter">
          <option value="">{{ t('pages.accessGroups.all') }}</option>
          <option v-for="type in sorTypes" :key="type.sorTypeKey" :value="type.sorTypeName">{{ type.sorTypeName }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('pages.accessGroups.tag') }}</span>
        <select v-model="tagFilter">
          <option value="">{{ t('pages.accessGroups.all') }}</option>
          <option v-for="tag in tagsInUse" :key="tag" :value="tag">{{ tag }}</option>
          <option v-if="tagFilter && !tagsInUse.some(tag => tag.toLowerCase() === tagFilter.toLowerCase())" :value="tagFilter">{{ tagFilter }}</option>
        </select>
      </label>
    </p>
    <SelectionBar :selection="selection" :page-keys="pageKeys" :filtered-count="filteredCount" :keys-url="keysUrl" :toggle-label="t('pages.accessGroups.selectToggle')">
      <button type="button" class="btn-primary" :disabled="selection.count === 0" @click="bulkPanel = 'edit'">{{ t('pages.accessGroups.bulkEdit') }}</button>
      <button type="button" :disabled="selection.count === 0" @click="bulkPanel = 'delete'">{{ t('pages.accessGroups.deleteEllipsis') }}</button>
    </SelectionBar>
    <BulkFieldEditor v-if="bulkPanel === 'edit'" :fields="bulkFields" :count="selection.count" :saving="bulkSaving" @apply="bulkEdit" @cancel="bulkPanel = null" />
    <BulkReasonForm v-if="bulkPanel === 'delete'" :action="t('pages.accessGroups.deleteAction', { count: formatCount(selection.count) })" :button-label="t('common.delete')" :saving="bulkSaving" @submit="bulkDelete" @cancel="bulkPanel = null" />
    <p v-if="bulkError" role="alert">{{ bulkError }}</p>
    <BulkResultSummary v-if="bulkResult" :result="bulkResult" />
    <ReportExportButtons path="/api/admin/access-groups/export" :params="exportParams" />
    <FilterCountSummary :shown="items.length" :filtered-count="filteredCount" :total="totalCount" :page="page" :page-size="pageSizeStore.current" />
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="onPageSizeChange" />

    <p v-if="loading" role="status">{{ t('common.loading') }}</p>

    <template v-else>
      <table>
        <thead>
          <tr>
            <th v-if="selection.enabled"><span class="visually-hidden">{{ t('pages.accessGroups.selected') }}</span></th>
            <!-- D-441: the columns the user chose, in their order (ColumnChooser). -->
            <th v-for="col in visibleColumns" :key="col.key" :aria-sort="col.sortable ? ariaSortFor(col.key) : undefined">
              <button v-if="col.sortable" type="button" @click="toggleSort(col.key, $event)">
                {{ t(col.labelKey) }} <span aria-hidden="true">{{ sortIndicator(col.key) }}</span>
              </button>
              <template v-else>{{ t(col.labelKey) }}</template>
            </th>
            <th></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="item in items" :key="item.accessGroupKey">
            <td v-if="selection.enabled"><input type="checkbox" :checked="selection.isSelected(item.accessGroupKey)" :aria-label="t('pages.accessGroups.selectRow', { name: item.groupName })" @change="selection.toggle(item.accessGroupKey)" /></td>
            <template v-for="col in visibleColumns" :key="col.key">
              <td v-if="col.key === 'groupName'"><router-link :to="{ name: 'access-group-edit', params: { accessGroupKey: item.accessGroupKey } }">{{ item.groupName }}</router-link></td>
              <td v-else-if="col.key === 'groupIdentifier'">{{ item.groupIdentifier }}</td>
              <td v-else-if="col.key === 'groupScope'">{{ item.groupScope }}<span v-if="item.foundOnTargetName"> (<RecordLink kind="target" :record-key="item.foundOnTargetKey" :label="item.foundOnTargetName" />)</span></td>
              <td v-else-if="col.key === 'sorTypeName'">{{ item.sorTypeName ?? '—' }}</td>
              <td v-else-if="col.key === 'baseRiskScore'">{{ formatCount(item.baseRiskScore) }}</td>
              <td v-else-if="col.key === 'computedRiskScore'">{{ formatCount(item.computedRiskScore) || t('pages.accessGroups.notYetCalculated') }}<span v-if="item.isRiskScoreStale">{{ ' ' + t('pages.accessGroups.stale') }}</span></td>
              <td v-else-if="col.key === 'tags'">{{ (item.tags ?? []).join(', ') }}</td>
              <td v-else-if="col.key === 'sorAddress'">{{ item.sorAddress ?? '—' }}</td>
              <td v-else-if="col.key === 'discoverySource'">{{ item.discoverySource ?? '—' }}<span v-if="item.adMissingSince" class="ad-missing">{{ ' ' + t('pages.accessGroups.adMissing', { date: formatDate(item.adMissingSince) }) }}</span></td>
            </template>
            <td>
              <button @click="remove(item)" :aria-label="t('common.deleteNamed', { name: item.groupName })">{{ t('common.delete') }}</button>
            </td>
          </tr>
        </tbody>
      </table>
      <EmptyListMessage :show="!loading && !error && items.length === 0" :message="totalCount === 0 ? t('pages.accessGroups.emptyNone') : t('pages.accessGroups.emptyFiltered')" />
      <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="onPageSizeChange" />
      <p><small>{{ t('pages.accessGroups.sortHint') }}</small></p>
    </template>
  </div>
</template>
