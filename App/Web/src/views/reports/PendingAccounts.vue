<script setup>
// D-391: CyberArk's Pending Accounts list (the accounts its discovery found and nobody has onboarded yet), as
// Self-Hosted Direct last read it. A source of its own: nothing here is in Account Progress until someone tracks it.
// Like DNA Accounts (D-342): filter, sort (click a heading; shift-click adds a column), and with
// ManageDiscoveredAccounts tick accounts and Track in BlueTrack makes each a BlueTrack account at the first stage.
// One CyberArk already has is linked to it and moves to Onboarded.
import { ref, computed, onMounted, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useTotalCount } from '../../composables/useTotalCount'
import { usePageSizeStore } from '../../stores/pageSize'
import { useRightsStore } from '../../stores/rights'
import FilterCountSummary from '../../components/FilterCountSummary.vue'
import Pager from '../../components/Pager.vue'
import EmptyListMessage from '../../components/EmptyListMessage.vue'
import ReportExportButtons from '../../components/ReportExportButtons.vue'
import { formatDate } from '../../utils/formatDate'
import { formatUtcDateTime } from '../../utils/formatLocale'
import { formatCount } from '../../utils/formatCount'
import { problemMessage } from '../../utils/problemText'

const { t } = useI18n()
const { totalCount, filteredCount, readTotalCount } = useTotalCount()
const pageSizeStore = usePageSizeStore()
const rights = useRightsStore()

const summary = ref(null)
const rows = ref([])
const platformType = ref('')
const privileged = ref('')
const enabled = ref('')
const tracked = ref('')
const search = ref('')
const page = ref(1)
const loading = ref(true)
const error = ref(null)
const notice = ref(null)
const selected = ref(new Set())
const tracking = ref(false)
const pageCount = computed(() => Math.max(1, Math.ceil((filteredCount.value ?? 0) / pageSizeStore.current)))
const canTrack = computed(() => rights.hasPermission('ManageDiscoveredAccounts'))

// The sortable headings: field (as the API's sort takes it) and label. Keys written out (D-227).
const columns = [
  { field: 'PlatformType', labelKey: 'reports.pendingAccounts.platformType' },
  { field: 'Address', labelKey: 'reports.pendingAccounts.address' },
  { field: 'UserName', labelKey: 'reports.pendingAccounts.userName' },
  { field: 'IsPrivileged', labelKey: 'reports.pendingAccounts.privileged' },
  { field: 'IsEnabled', labelKey: 'reports.pendingAccounts.enabled' },
  { field: 'OsGroups', labelKey: 'reports.pendingAccounts.groups' },
  { field: 'LastLogonAt', labelKey: 'reports.pendingAccounts.lastLogon' },
  { field: 'PasswordLastSetAt', labelKey: 'reports.pendingAccounts.passwordSet' },
  { field: 'DiscoveredAt', labelKey: 'reports.pendingAccounts.discovered' },
  { field: 'DependencyCount', labelKey: 'reports.pendingAccounts.dependencies' },
  { field: 'Tracked', labelKey: 'reports.pendingAccounts.inBlueTrack' }
]
const DESCENDING_FIRST = ['LastLogonAt', 'PasswordLastSetAt', 'DiscoveredAt', 'DependencyCount', 'IsPrivileged']
const sortColumns = ref([])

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
      : [{ field, descending: DESCENDING_FIRST.includes(field) }]
  } else if (existing === -1) {
    sortColumns.value = [...sortColumns.value, { field, descending: false }]
  } else {
    const updated = [...sortColumns.value]
    updated[existing] = { ...updated[existing], descending: !updated[existing].descending }
    sortColumns.value = updated
  }
  page.value = 1
  load()
}

const sortQuery = computed(() => sortColumns.value.map(s => `${s.field}:${s.descending ? 'desc' : 'asc'}`).join(','))

// The filters, as both the list and its export take them.
const filterParams = computed(() => ({
  platformType: platformType.value || undefined,
  privileged: privileged.value || undefined,
  enabled: enabled.value || undefined,
  tracked: tracked.value || undefined,
  search: search.value.trim() || undefined,
  sort: sortQuery.value || undefined
}))

async function load() {
  loading.value = true
  error.value = null
  try {
    const params = new URLSearchParams({ page: String(page.value), pageSize: String(pageSizeStore.current) })
    for (const [key, value] of Object.entries(filterParams.value)) if (value !== undefined) params.set(key, value)
    const response = await fetch(`/api/reports/pending-accounts?${params.toString()}`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    readTotalCount(response)
    rows.value = await response.json()
    selected.value = new Set()
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
}

async function loadSummary() {
  const response = await fetch('/api/reports/pending-accounts/summary')
  if (response.ok) summary.value = await response.json()
}

function applyFilters() {
  page.value = 1
  load()
}

function onPageChange(newPage) {
  page.value = newPage
  load()
}

const untrackedOnPage = computed(() => rows.value.filter(r => !r.trackedAccountKey))
const allSelected = computed(() => untrackedOnPage.value.length > 0 && untrackedOnPage.value.every(r => selected.value.has(r.pendingAccountKey)))

function toggleRow(row, on) {
  const next = new Set(selected.value)
  if (on) next.add(row.pendingAccountKey)
  else next.delete(row.pendingAccountKey)
  selected.value = next
}

function toggleAll(on) {
  selected.value = on ? new Set(untrackedOnPage.value.map(r => r.pendingAccountKey)) : new Set()
}

async function trackSelected() {
  tracking.value = true
  error.value = null
  notice.value = null
  try {
    const response = await fetch('/api/reports/pending-accounts/track', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ pendingAccountKeys: [...selected.value] })
    })
    if (!response.ok) {
      error.value = await problemMessage(response, t('common.requestFailed', { status: response.status }))
      return
    }
    const result = await response.json()
    notice.value = t('reports.pendingAccounts.trackedMessage', { count: formatCount(result.tracked) }, result.tracked)
    if (result.linked > 0) notice.value += ' ' + t('reports.pendingAccounts.linkedMessage', { count: formatCount(result.linked) }, result.linked)
    await Promise.all([load(), loadSummary()])
  } finally {
    tracking.value = false
  }
}

const yesNo = value => value === true ? t('reports.pendingAccounts.yes') : value === false ? t('reports.pendingAccounts.no') : ''

watch([platformType, privileged, enabled, tracked], applyFilters)

onMounted(async () => {
  await Promise.all([loadSummary(), load()])
})
</script>

<template>
  <div>
    <h2>{{ t('reports.pendingAccounts.title') }}</h2>
    <p class="hint">{{ t('reports.pendingAccounts.hint') }}</p>
    <p v-if="summary?.readAt" class="hint read-at">
      {{ t('reports.pendingAccounts.readAt', { when: formatUtcDateTime(summary.readAt), count: formatCount(summary.accountCount), tracked: formatCount(summary.trackedCount) }, summary.accountCount) }}
    </p>
    <p v-if="summary && !summary.isOn" class="hint not-on">{{ t('reports.pendingAccounts.notOn') }}</p>
    <form class="filter-row" @submit.prevent="applyFilters">
      <label class="field-label"><span class="field-label-text">{{ t('reports.pendingAccounts.platformType') }}</span>
        <select v-model="platformType">
          <option value="">{{ t('reports.pendingAccounts.allPlatformTypes') }}</option>
          <option v-for="p in summary?.platformTypes ?? []" :key="p" :value="p">{{ p }}</option>
        </select></label>
      <label class="field-label"><span class="field-label-text">{{ t('reports.pendingAccounts.privileged') }}</span>
        <select v-model="privileged">
          <option value="">{{ t('reports.pendingAccounts.either') }}</option>
          <option value="true">{{ t('reports.pendingAccounts.yes') }}</option>
          <option value="false">{{ t('reports.pendingAccounts.no') }}</option>
        </select></label>
      <label class="field-label"><span class="field-label-text">{{ t('reports.pendingAccounts.enabled') }}</span>
        <select v-model="enabled">
          <option value="">{{ t('reports.pendingAccounts.either') }}</option>
          <option value="true">{{ t('reports.pendingAccounts.yes') }}</option>
          <option value="false">{{ t('reports.pendingAccounts.no') }}</option>
        </select></label>
      <label class="field-label"><span class="field-label-text">{{ t('reports.pendingAccounts.inBlueTrack') }}</span>
        <select v-model="tracked">
          <option value="">{{ t('reports.pendingAccounts.either') }}</option>
          <option value="false">{{ t('reports.pendingAccounts.notTracked') }}</option>
          <option value="true">{{ t('reports.pendingAccounts.tracked') }}</option>
        </select></label>
      <label class="field-label"><span class="field-label-text">{{ t('reports.pendingAccounts.search') }}</span>
        <input v-model="search" type="search" /></label>
      <button type="submit">{{ t('reports.pendingAccounts.apply') }}</button>
    </form>
    <ReportExportButtons path="/api/reports/pending-accounts/export" :params="filterParams" />
    <p v-if="notice" role="status">{{ notice }}</p>
    <p v-if="canTrack && rows.length" class="track-row">
      <button type="button" :disabled="selected.size === 0 || tracking" @click="trackSelected">
        {{ t('reports.pendingAccounts.trackSelected', { count: formatCount(selected.size) }) }}
      </button>
      <small>{{ ' ' + t('reports.pendingAccounts.trackHint') }}</small>
    </p>
    <FilterCountSummary :shown="rows.length" :filtered-count="filteredCount" :total="totalCount" :page="page" :page-size="pageSizeStore.current" />
    <Pager :page="page" :page-count="pageCount" @update:page="onPageChange" @page-size-change="applyFilters" />
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="error" role="alert">{{ t('reports.pendingAccounts.loadFailed', { error }) }}</p>
    <table v-else-if="rows.length">
      <thead>
        <tr>
          <th v-if="canTrack">
            <input type="checkbox" :checked="allSelected" :disabled="untrackedOnPage.length === 0" :aria-label="t('reports.pendingAccounts.selectAll')" @change="toggleAll($event.target.checked)" />
          </th>
          <th v-for="col in columns" :key="col.field" :aria-sort="ariaSortFor(col.field)">
            <button type="button" class="sort-button" @click="toggleSort(col.field, $event)">
              {{ t(col.labelKey) }} <span aria-hidden="true">{{ sortIndicator(col.field) }}</span>
            </button>
          </th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in rows" :key="row.pendingAccountKey">
          <td v-if="canTrack">
            <input v-if="!row.trackedAccountKey" type="checkbox" :checked="selected.has(row.pendingAccountKey)"
                   :aria-label="t('reports.pendingAccounts.selectRow', { account: `${row.userName}@${row.address}` })" @change="toggleRow(row, $event.target.checked)" />
          </td>
          <td>
            {{ row.platformType }}<template v-if="row.accountType"><br /><small>{{ row.accountType }}</small></template>
          </td>
          <td>
            {{ row.address }}<template v-if="row.osVersion"><br /><small>{{ row.osVersion }}</small></template>
          </td>
          <td>
            {{ row.userName }}<template v-if="row.userDisplayName"><br /><small>{{ row.userDisplayName }}</small></template>
            <template v-if="row.organizationalUnit"><br /><small class="ou">{{ row.organizationalUnit }}</small></template>
          </td>
          <td>
            {{ yesNo(row.isPrivileged) }}<template v-if="row.privilegedCriteria"><br /><small>{{ row.privilegedCriteria }}</small></template>
          </td>
          <td>{{ yesNo(row.isEnabled) }}</td>
          <td>{{ row.osGroups }}</td>
          <td>{{ formatDate(row.lastLogonAt) }}</td>
          <td>
            {{ formatDate(row.passwordLastSetAt) }}<template v-if="row.passwordNeverExpires"><br /><small>{{ t('reports.pendingAccounts.neverExpires') }}</small></template>
          </td>
          <td>{{ formatDate(row.discoveredAt) }}</td>
          <td>{{ row.dependencyCount === null || row.dependencyCount === undefined ? '' : formatCount(row.dependencyCount) }}</td>
          <td class="in-bluetrack">
            <template v-if="row.trackedAccountKey">
              <router-link :to="{ name: 'account-progress-detail', params: { accountKey: row.trackedAccountKey } }">{{ row.trackedAccountName }}</router-link>
              <template v-if="row.trackedSource"><br /><small>{{ row.trackedSource }}</small></template>
              <template v-if="row.trackedBy"><br /><small>{{ t('reports.pendingAccounts.trackedBy', { by: row.trackedBy }) }}</small></template>
            </template>
            <template v-else>{{ t('reports.pendingAccounts.no') }}</template>
          </td>
        </tr>
      </tbody>
    </table>
    <EmptyListMessage :show="!loading && !error && rows.length === 0" :message="totalCount === 0 ? t('reports.pendingAccounts.emptyNone') : t('reports.pendingAccounts.emptyFiltered')" />
  </div>
</template>

<style scoped>
.sort-button {
  background: none;
  border: none;
  padding: 0;
  font: inherit;
  font-weight: bold;
  color: inherit;
  cursor: pointer;
}
</style>
