<script setup>
// Design_Risk-Scoring.md, D-101-105, Phase A: single add/edit/delete for
// the Target inventory. Each Target's identifiers (web.target_identifier)
// are a small nested collection edited alongside the Target itself --
// replace-all-on-save (TargetRepository's own comment on why).
// Phase B adds bulk CSV upload (Target inventory + direct Account->Target
// links) against RiskScoringImportController.
//
// D-121: promoted out of the Admin hub to a top-level nav entry (Analyst
// now has ManageTargets too, same as Admin) -- and, since this page
// previously had zero filter/sort support at all, this adds it fresh:
// stacked filters (type/application) plus sortable column headers, same
// click/shift-click multi-column sort pattern as the D-42 pages, plus the
// app-wide "Showing N of M total" count summary (X-Total-Count).
//
// D-124 Phase 2: TargetType is now a real dimension table
// (web.dim_target_type, code + DisplayName) instead of the old hardcoded
// TARGET_TYPES array with zero database enforcement -- fetched from
// GET /api/admin/targets/target-types, same pattern as AccessGroups.vue's
// SOR Type dropdown. The filter/form <select>s bind TargetTypeKey (the FK),
// not the raw code string, and show DisplayName ('LDAP Directory', not
// 'LdapDirectory'; 'Active Directory' is a new, distinct entry).
//
// D-124 Phase 4: Add/Edit moved to its own routed page (TargetEdit.vue,
// target-create/target-edit) -- this page no longer owns an inline
// editing/startCreate/startEdit/cancelEdit form at all; "+ New Target" and
// each row's "Edit" are now router-link navigations.
//
// D-124 Phase 5: the 2 always-visible inline "Bulk Import" sections (and
// their importFile/onInventoryFileChange/onAccountTargetFileChange script
// logic) moved off this page onto TargetsBulkImport.vue, reached via the
// "Bulk Actions" header link below -- the "Link a Single Account to a
// Target" section stays here, since it's a single-record form (no file
// upload), not a bulk import.
//
// D-229: a target linked to another (Target Match Review's Link) is hidden
// unless "Linked targets: Show" is chosen, as Account Progress's linked feed
// accounts (D-212); a shown one carries a Linked badge to its primary.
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
import { useI18n } from 'vue-i18n'
import EmptyListMessage from '../components/EmptyListMessage.vue'
import Combobox from '../components/Combobox.vue'
import SavedViews from '../components/SavedViews.vue'
import ColumnChooser from '../components/ColumnChooser.vue'
import { useListColumns } from '../composables/useListColumns'
import { problemMessage } from '../utils/problemText'

const { t } = useI18n()

const router = useRouter()
const route = useRoute()
const listState = useListStateStore()

// UI review W4-3: both ends of the link are found by typing, not picked from the current page or typed blind.
const linkAccount = ref(null)
const linkTarget = ref(null)
const linkError = ref(null)
const linkResetKey = ref(0) // remounts the two searches so their text clears after a link is made
const linkSaved = ref(false)

async function searchLinkAccounts(text) {
  const response = await fetch(`/api/account-progress?search=${encodeURIComponent(text)}&pageSize=10`)
  if (!response.ok) throw new Error(t('pages.targets.searchFailed', { status: response.status }))
  return response.json()
}

async function searchLinkTargets(text) {
  const response = await fetch(`/api/admin/targets/search?q=${encodeURIComponent(text)}`)
  if (!response.ok) throw new Error(t('pages.targets.searchFailed', { status: response.status }))
  return response.json()
}

function linkAccountLabel(account) {
  const name = account.userName || account.accountName
  return account.address ? `${name} (${account.address})` : name
}

async function createAccountTargetLink() {
  linkError.value = null
  linkSaved.value = false
  if (!linkAccount.value || !linkTarget.value) {
    linkError.value = t('pages.targets.linkChoose')
    return
  }
  const response = await fetch('/api/admin/risk-scoring/account-target-links', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ accountName: linkAccount.value.accountName, targetKey: linkTarget.value.targetKey })
  })
  if (!response.ok) {
    linkError.value = await problemMessage(response, t('pages.targets.linkFailed', { status: response.status }))
    return
  }
  linkSaved.value = true
  linkAccount.value = null
  linkTarget.value = null
  linkResetKey.value += 1
}

const items = ref([])
const applications = ref([])
const identifierTypes = ref([])
// D-124 Phase 2: web.dim_target_type is now a real dimension table (code +
// DisplayName) fetched from the API, replacing the old hardcoded
// TARGET_TYPES array -- the filter/form <select>s bind TargetTypeKey, not
// the raw code string, and show DisplayName ('LDAP Directory', not
// 'LdapDirectory').
const targetTypes = ref([])
const error = ref(null)
const loading = ref(true)

const { totalCount, filteredCount, readTotalCount } = useTotalCount()
const latestRequest = useLatestRequest()
const pageSizeStore = usePageSizeStore()

const typeFilter = ref('')
const applicationFilter = ref('')
const linkedFilter = ref('Hide')
// D-383: text in a target's name or any identifier (hostname, FQDN, IP, ...).
const searchFilter = ref('')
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
  { field: 'targetName', labelKey: 'pages.targets.colName' },
  { field: 'targetType', labelKey: 'pages.targets.colType' },
  { field: 'applicationName', labelKey: 'pages.targets.colApplication' },
  { field: 'domain', labelKey: 'pages.targets.colDomain' },   // D-408
  { field: 'riskScore', labelKey: 'pages.targets.colRiskScore' },
  { field: 'accountCount', labelKey: 'pages.targets.colAccounts' }   // D-407
]

// D-441: the columns the user chose for this list (the first, the record's name, always shows first); exports keep every column.
const listColumns = useListColumns('targets', [
  ...columns.map(c => ({ key: c.field, labelKey: c.labelKey, sortable: true })),
  { key: 'tags', labelKey: 'pages.targets.colTags', sortable: false },
  { key: 'identifiers', labelKey: 'pages.targets.colIdentifiers', sortable: false },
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
  targetTypeKey: typeFilter.value || undefined,
  applicationKey: applicationFilter.value || undefined,
  linked: linkedFilter.value !== 'Hide' ? linkedFilter.value : undefined,
  search: searchFilter.value.trim() || undefined,
  tag: tagFilter.value || undefined,
  sort: sortQueryParam.value || undefined
}))
const sortQueryParam = computed(() =>
  sortColumns.value.map(s => `${s.field}:${s.descending ? 'desc' : 'asc'}`).join(','))

// UI review W4 (D-252's pattern): the filters, sort and page are in the page address, so a filtered list survives
// opening a record and coming back, a reload and a pasted link.
const LIST_ROUTE = 'targets'
const QUERY_DEFAULTS = { linked: 'Hide', page: 1 }
let applyingAddress = false

function applyAddress(query) {
  typeFilter.value = readText(query, 'type')
  searchFilter.value = readText(query, 'search')
  applicationFilter.value = readText(query, 'application')
  linkedFilter.value = readOneOf(query, 'linked', ['Hide', 'Show'], 'Hide')
  tagFilter.value = readText(query, 'tag')
  sortColumns.value = parseSort(readText(query, 'sort'), columns.map(c => c.field))
  page.value = readPage(query)
}

function currentAddress() {
  return compactQuery({ search: searchFilter.value.trim(), type: typeFilter.value, application: applicationFilter.value, linked: linkedFilter.value, tag: tagFilter.value, sort: sortQueryParam.value, page: page.value }, QUERY_DEFAULTS)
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
    if (typeFilter.value) params.set('targetTypeKey', typeFilter.value)
    if (applicationFilter.value) params.set('applicationKey', applicationFilter.value)
    if (linkedFilter.value !== 'Hide') params.set('linked', linkedFilter.value)
    if (searchFilter.value.trim()) params.set('search', searchFilter.value.trim())
    if (tagFilter.value) params.set('tag', tagFilter.value)
    if (sortQueryParam.value) params.set('sort', sortQueryParam.value)
    params.set('page', page.value)
    params.set('pageSize', pageSizeStore.current)

    const [targetsResponse, typesResponse] = await Promise.all([
      fetch(`/api/admin/targets?${params.toString()}`),
      fetch('/api/admin/targets/identifier-types')
    ])
    if (!targetsResponse.ok) throw new Error(t('common.requestFailed', { status: targetsResponse.status }))
    if (!typesResponse.ok) throw new Error(t('common.requestFailed', { status: typesResponse.status }))
    const targetsBody = await targetsResponse.json()
    const typesBody = await typesResponse.json()
    if (!latestRequest.isCurrent(request)) return
    readTotalCount(targetsResponse)
    items.value = targetsBody
    listState.rememberOrder(LIST_ROUTE, targetsBody.map(x => x.targetKey))   // D-425: Previous and Next on a record's page
    identifierTypes.value = typesBody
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
    const appsResponse = await fetch('/api/applications')
    if (appsResponse.ok) applications.value = await appsResponse.json()
  } catch {
    // Non-fatal -- the application filter just won't have dropdown options if this fails.
  }
  try {
    const targetTypesResponse = await fetch('/api/admin/targets/target-types')
    if (targetTypesResponse.ok) targetTypes.value = await targetTypesResponse.json()
  } catch {
    // Non-fatal -- the Type dropdown just won't have options if this fails.
  }
  await Promise.all([load(), loadTags()])
})

// D-124 Phase 3: a filter/sort change resets to page 1 (the previous page
// number might not even exist under the new filter) -- a page-size change
// is handled separately by onPageSizeChange, and a plain Prev/Next click by
// onPageChange, neither of which should reset anything else.
// D-409: the tags in use, for the Tag filter (shared with Access Groups). Non-fatal: the filter just has no options.
async function loadTags() {
  try {
    const response = await fetch('/api/admin/targets/tags')
    if (response.ok) tagsInUse.value = (await response.json()).map(tag => tag?.tagName).filter(Boolean)
  } catch {
    // Non-fatal.
  }
}

watch([typeFilter, applicationFilter, linkedFilter, tagFilter, sortQueryParam], () => {
  if (applyingAddress) return
  page.value = 1
  load()
})

watch([typeFilter, applicationFilter, linkedFilter, tagFilter, sortQueryParam, page], writeAddress, { flush: 'post' })

// D-383: the search box searches after a short pause in typing, as Account Progress's (D-306).
const TYPING_PAUSE_MS = 400
let typingTimer = null
watch(searchFilter, () => {
  if (applyingAddress) return
  clearTimeout(typingTimer)
  typingTimer = setTimeout(() => {
    typingTimer = null
    page.value = 1
    writeAddress()
    load()
  }, TYPING_PAUSE_MS)
})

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
const selection = useListSelectionStore('targets')
const { saving: bulkSaving, result: bulkResult, error: bulkError, run: runBulk } = useBulkAction(selection)
const bulkPanel = ref(null) // 'edit' | 'delete'
const pageKeys = computed(() => items.value.map(i => i.targetKey))
const keysUrl = computed(() => {
  const params = new URLSearchParams()
  if (typeFilter.value) params.set('targetTypeKey', typeFilter.value)
  if (applicationFilter.value) params.set('applicationKey', applicationFilter.value)
  if (linkedFilter.value !== 'Hide') params.set('linked', linkedFilter.value)
  if (searchFilter.value.trim()) params.set('search', searchFilter.value.trim())
  if (tagFilter.value) params.set('tag', tagFilter.value)
  return `/api/admin/targets/keys?${params.toString()}`
})
const bulkFields = computed(() => [
  { field: 'TargetTypeKey', label: t('pages.targets.fieldType'), type: 'select', required: true, options: targetTypes.value.map(type => ({ value: type.targetTypeKey, label: type.displayName })) },
  { field: 'ApplicationKey', label: t('pages.targets.fieldApplication'), type: 'select', options: applications.value.map(a => ({ value: a.applicationKey, label: a.applicationName })) },
  { field: 'RiskScore', label: t('pages.targets.fieldRiskScore'), type: 'number' },
  { field: 'Description', label: t('common.description'), type: 'text' },
  { field: 'DomainName', label: t('pages.targets.fieldDomain'), type: 'text' },   // D-408: blank reads it from the FQDN
  // D-409: comma-separated.
  { field: 'AddTags', label: t('pages.targets.fieldAddTags'), type: 'text', placeholder: t('pages.targets.tagsPlaceholder') },
  { field: 'RemoveTags', label: t('pages.targets.fieldRemoveTags'), type: 'text', placeholder: t('pages.targets.tagsPlaceholder') }
])

async function bulkEdit(payload) {
  if (await runBulk('/api/admin/targets/bulk-edit', payload, t('pages.targets.verbUpdated'))) {
    bulkPanel.value = null
    await load()
  }
}

async function bulkDelete(reason) {
  if (await runBulk('/api/admin/targets/bulk-delete', { reason }, t('pages.targets.verbDeleted'))) {
    bulkPanel.value = null
    await load()
  }
}

async function remove(item) {
  // D-129/D-131: a structured Name/Scope/Address/Source summary (rendered
  // indented, set off from the title/warning) -- Target has no literal
  // Scope/Address field, so Scope shows its Target Type and Address shows
  // its first identifier value (a Target can have several; just the
  // first is shown, confirmed directly).
  const message = {
    title: t('pages.targets.confirmTitle'),
    details: [
      t('pages.targets.confirmName', { name: item.targetName }),
      t('pages.targets.confirmScope', { scope: item.targetTypeDisplayName }),
      t('pages.targets.confirmAddress', { address: item.identifiers[0]?.identifierValue ?? '—' }),
      t('pages.targets.confirmSource', { source: item.discoverySource ?? '—' })
    ],
    warning: t('pages.targets.confirmWarning')
  }
  if (!(await confirmDelete(message))) return
  const response = await fetch(`/api/admin/targets/${item.targetKey}`, { method: 'DELETE' })
  if (!response.ok) {
    error.value = t('pages.targets.deleteFailed', { status: response.status })
    return
  }
  await load()
}
</script>

<template>
  <div>
    <h1>{{ t('pages.targets.title') }}</h1>
    <p>{{ t('pages.targets.intro') }}</p>
    <p>
      <button type="button" class="btn-primary" @click="router.push({ name: 'target-create' })">{{ t('pages.targets.newTarget') }}</button>
      <button type="button" @click="router.push({ name: 'targets-bulk-import' })">{{ t('pages.targets.bulkActions') }}</button>
    </p>
    <p v-if="error" role="alert">{{ error }}</p>

    <!-- D-440: saved views of this list. -->
    <SavedViews list="targets" :columns="listColumns.visible.value" @apply-columns="listColumns.setColumns" />
    <ColumnChooser :columns="listColumns" />
    <p class="filter-row">
      <label class="field-label"><span class="field-label-text">{{ t('pages.targets.search') }}</span> <input v-model="searchFilter" type="search" :placeholder="t('pages.targets.searchPlaceholder')" /></label>
      <label class="field-label"><span class="field-label-text">{{ t('pages.targets.type') }}</span>
        <select v-model="typeFilter">
          <option value="">{{ t('pages.targets.all') }}</option>
          <option v-for="type in targetTypes" :key="type.targetTypeKey" :value="type.targetTypeKey">{{ type.displayName }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('pages.targets.application') }}</span>
        <select v-model="applicationFilter">
          <option value="">{{ t('pages.targets.all') }}</option>
          <option v-for="app in applications" :key="app.applicationKey" :value="app.applicationKey">{{ app.applicationName }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('pages.targets.tag') }}</span>
        <select v-model="tagFilter">
          <option value="">{{ t('pages.targets.all') }}</option>
          <option v-for="tag in tagsInUse" :key="tag" :value="tag">{{ tag }}</option>
          <option v-if="tagFilter && !tagsInUse.some(tag => tag.toLowerCase() === tagFilter.toLowerCase())" :value="tagFilter">{{ tagFilter }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('pages.targets.linkedTargets') }}</span>
        <select v-model="linkedFilter">
          <option value="Hide">{{ t('pages.targets.hide') }}</option>
          <option value="Show">{{ t('pages.targets.show') }}</option>
        </select>
      </label>
    </p>
    <SelectionBar :selection="selection" :page-keys="pageKeys" :filtered-count="filteredCount" :keys-url="keysUrl" :toggle-label="t('pages.targets.selectToggle')">
      <button type="button" class="btn-primary" :disabled="selection.count === 0" @click="bulkPanel = 'edit'">{{ t('pages.targets.bulkEdit') }}</button>
      <button type="button" :disabled="selection.count === 0" @click="bulkPanel = 'delete'">{{ t('pages.targets.deleteEllipsis') }}</button>
    </SelectionBar>
    <BulkFieldEditor v-if="bulkPanel === 'edit'" :fields="bulkFields" :count="selection.count" :saving="bulkSaving" @apply="bulkEdit" @cancel="bulkPanel = null" />
    <BulkReasonForm v-if="bulkPanel === 'delete'" :action="t('pages.targets.deleteAction', { count: formatCount(selection.count) })" :button-label="t('common.delete')" :saving="bulkSaving" @submit="bulkDelete" @cancel="bulkPanel = null" />
    <p v-if="bulkError" role="alert">{{ bulkError }}</p>
    <BulkResultSummary v-if="bulkResult" :result="bulkResult" />
    <ReportExportButtons path="/api/admin/targets/export" :params="exportParams" />
    <FilterCountSummary :shown="items.length" :filtered-count="filteredCount" :total="totalCount" :page="page" :page-size="pageSizeStore.current" />
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="onPageSizeChange" />

    <p v-if="loading" role="status">{{ t('common.loading') }}</p>

    <template v-else>
      <table>
        <thead>
          <tr>
            <th v-if="selection.enabled"><span class="visually-hidden">{{ t('pages.targets.selected') }}</span></th>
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
          <tr v-for="item in items" :key="item.targetKey">
            <td v-if="selection.enabled"><input type="checkbox" :checked="selection.isSelected(item.targetKey)" :aria-label="t('pages.targets.selectRow', { name: item.targetName })" @change="selection.toggle(item.targetKey)" /></td>
            <template v-for="col in visibleColumns" :key="col.key">
              <td v-if="col.key === 'targetName'">
                <router-link :to="{ name: 'target-edit', params: { targetKey: item.targetKey } }">{{ item.targetName }}</router-link>
                <router-link v-if="item.linkedToTargetKey" class="linked-badge" :to="{ name: 'target-edit', params: { targetKey: item.linkedToTargetKey } }"
                  :title="t('pages.targets.linkedTitle', { name: item.linkedToTargetName })">{{ t('pages.targets.linkedBadge') }}<span class="visually-hidden">{{ t('pages.targets.linkedHidden', { name: item.linkedToTargetName }) }}</span></router-link>
              </td>
              <td v-else-if="col.key === 'targetType'">{{ item.targetTypeDisplayName }}</td>
              <td v-else-if="col.key === 'applicationName'"><RecordLink kind="application" :record-key="item.applicationKey ?? null" :label="item.applicationName ?? ''" /></td>
              <!-- D-408: set by hand, or read from the FQDN (marked). -->
              <td v-else-if="col.key === 'domain'">{{ item.domain }}<span v-if="item.domain && !item.domainName" class="domain-derived" :title="t('pages.targets.domainFromFqdn')"> {{ t('pages.targets.domainFromFqdnMark') }}</span></td>
              <td v-else-if="col.key === 'riskScore'">{{ formatCount(item.riskScore) }}</td>
              <!-- D-407: its accounts, opening them on Accounts. -->
              <td v-else-if="col.key === 'accountCount'">
                <router-link v-if="item.accountCount" :to="{ name: 'account-progress-list', query: { target: String(item.targetKey) } }"
                  :aria-label="t('pages.targets.accountsLink', { count: formatCount(item.accountCount), name: item.targetName })">{{ formatCount(item.accountCount) }}</router-link>
                <template v-else>0</template>
              </td>
              <td v-else-if="col.key === 'tags'">{{ (item.tags ?? []).join(', ') }}</td>
              <td v-else-if="col.key === 'identifiers'">{{ item.identifiers.map(i => `${i.identifierType}=${i.identifierValue}`).join(', ') }}</td>
            </template>
            <td>
              <button @click="remove(item)" :aria-label="t('common.deleteNamed', { name: item.targetName })">{{ t('common.delete') }}</button>
            </td>
          </tr>
        </tbody>
      </table>
      <EmptyListMessage :show="!loading && !error && items.length === 0" :message="totalCount === 0 ? t('pages.targets.emptyNone') : t('pages.targets.emptyFiltered')" />
      <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="onPageSizeChange" />
      <p><small>{{ t('pages.targets.sortHint') }}</small></p>

      <h4>{{ t('pages.targets.linkHeading') }}</h4>
      <p v-if="linkError" role="alert">{{ linkError }}</p>
      <p v-if="linkSaved" role="status">{{ t('pages.targets.linked') }}</p>
      <form class="filter-row" @submit.prevent="createAccountTargetLink">
        <span class="field-label-text">{{ t('pages.targets.accountName') }}</span>
        <Combobox :key="`account-${linkResetKey}`" v-model="linkAccount" :label="t('pages.targets.accountName')" :search="searchLinkAccounts"
                  :item-key="account => account.accountKey" :item-label="linkAccountLabel" :placeholder="t('pages.targets.accountPlaceholder')" />
        <span class="field-label-text">{{ t('pages.targets.target') }}</span>
        <Combobox :key="`target-${linkResetKey}`" v-model="linkTarget" :label="t('pages.targets.target')" :search="searchLinkTargets"
                  :item-key="target => target.targetKey" :item-label="target => `${target.targetName} (${target.targetTypeDisplayName})`" :placeholder="t('pages.targets.targetPlaceholder')" />
        <button type="submit" class="btn-primary">{{ t('pages.targets.link') }}</button>
      </form>
    </template>
  </div>
</template>

<style scoped>
.linked-badge {
  margin-left: 0.5rem;
  font-size: 0.85em;
  opacity: 0.8;
}
.domain-derived {
  font-size: 0.85em;
}
</style>
