<script setup>
// D-442: a record's History: who changed what and when, on the record and its direct parts (an account's risk score,
// deletion, links and risk exceptions; a Safe's Application and access reviews; an Application's Safes and
// exceptions), and for an account the stage, status and risk level changes the nightly snapshot saw that no edit
// explains. Closed at first; opening it loads the 50 newest changes, and Show more the next 50.
import { ref, computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRightsStore } from '../stores/rights'
import { formatUtcDateTime, formatShortDate } from '../utils/formatLocale'

const props = defineProps({
  // account, safe, application, target, access-group or exception
  kind: { type: String, required: true },
  recordKey: { type: [Number, String], required: true }
})

const PAGE_SIZE = 50

// The Audit Log's entity name for the record itself (its own events; the History also shows its parts').
const AUDIT_ENTITY = {
  account: 'fact_account_progress',
  safe: 'dim_safe',
  application: 'dim_application',
  target: 'dim_target',
  'access-group': 'dim_access_group',
  exception: 'risk_exception'
}

const { t } = useI18n()
const rights = useRightsStore()

const FIELD_LABELS = {
  CurrentStageKey: () => t('common.recordHistory.fields.stage'),
  StageKey: () => t('common.recordHistory.fields.stage'),
  CurrentStatusKey: () => t('common.recordHistory.fields.status'),
  StatusKey: () => t('common.recordHistory.fields.status'),
  RiskLevelKey: () => t('common.recordHistory.fields.riskLevel'),
  AccountTypeKey: () => t('common.recordHistory.fields.accountType'),
  SORKey: () => t('common.recordHistory.fields.sourceOfRecord'),
  ApplicationKey: () => t('common.recordHistory.fields.application'),
  OwnerName: () => t('common.recordHistory.fields.owner'),
  OwnerPerson: () => t('common.recordHistory.fields.ownerPerson'),
  BusinessUnit: () => t('common.recordHistory.fields.businessUnit'),
  TargetRemediationDate: () => t('common.recordHistory.fields.targetRemediationDate'),
  ActualCompletionDate: () => t('common.recordHistory.fields.actualCompletionDate'),
  Notes: () => t('common.recordHistory.fields.notes'),
  ExceptionKey: () => t('common.recordHistory.fields.exception'),
  OverrideRiskScore: () => t('common.recordHistory.fields.riskScoreOverride')
}
const PART_LABELS = {
  progress: () => t('common.recordHistory.parts.progress'),
  account: () => t('common.recordHistory.parts.account'),
  riskScore: () => t('common.recordHistory.parts.riskScore'),
  exception: () => t('common.recordHistory.parts.exception'),
  reconciliation: () => t('common.recordHistory.parts.reconciliation'),
  safe: () => t('common.recordHistory.parts.safe'),
  accountReview: () => t('common.recordHistory.parts.accountReview'),
  application: () => t('common.recordHistory.parts.application'),
  safeMapping: () => t('common.recordHistory.parts.safeMapping'),
  target: () => t('common.recordHistory.parts.target'),
  accessGroup: () => t('common.recordHistory.parts.accessGroup'),
  snapshot: () => t('common.recordHistory.parts.snapshot')
}

const fieldLabel = name => FIELD_LABELS[name]?.() ?? name
const partLabel = entry => {
  const part = PART_LABELS[entry.part]?.() ?? entry.part
  return entry.partLabel ? `${part}: ${entry.partLabel}` : part
}
const valueText = (name, value) => name ?? value ?? t('common.recordHistory.empty')
const isSnapshot = entry => entry.auditEventKey === null || entry.auditEventKey === undefined
const when = entry => (isSnapshot(entry) ? formatShortDate(entry.occurredAt) : formatUtcDateTime(entry.occurredAt))

const opened = ref(false)
const entries = ref([])
const hasMore = ref(false)
const loading = ref(false)
const error = ref(null)
let page = 0

const auditLogLink = computed(() => (rights.hasPermission('ViewAuditLog')
  ? { name: 'admin-audit-log', query: { entityName: AUDIT_ENTITY[props.kind], entityKey: String(props.recordKey) } }
  : null))

async function loadPage() {
  loading.value = true
  error.value = null
  try {
    const response = await fetch(`/api/history/${props.kind}/${encodeURIComponent(props.recordKey)}?page=${page + 1}&pageSize=${PAGE_SIZE}`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    const body = await response.json()
    page += 1
    entries.value = [...entries.value, ...body.entries]
    hasMore.value = body.hasMore
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
}

function onToggle(event) {
  if (!event.target.open || opened.value) return
  opened.value = true
  loadPage()
}
</script>

<template>
  <details class="record-history" @toggle="onToggle">
    <summary><h3 class="record-history-title">{{ t('common.recordHistory.title') }}</h3></summary>
    <template v-if="opened">
      <p class="hint">{{ t('common.recordHistory.intro') }}
        <RouterLink v-if="auditLogLink" :to="auditLogLink">{{ t('common.recordHistory.openAuditLog') }}</RouterLink>
      </p>
      <p v-if="error" class="error" role="alert">{{ t('common.recordHistory.loadFailed', { reason: error }) }}</p>
      <p v-if="!loading && !error && entries.length === 0">{{ t('common.recordHistory.none') }}</p>
      <table v-if="entries.length > 0" class="record-history-table">
        <thead>
          <tr>
            <th scope="col">{{ t('common.recordHistory.when') }}</th>
            <th scope="col">{{ t('common.recordHistory.who') }}</th>
            <th scope="col">{{ t('common.recordHistory.what') }}</th>
            <th scope="col">{{ t('common.recordHistory.changes') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="(entry, index) in entries" :key="entry.auditEventKey ?? `s${index}`">
            <td>{{ when(entry) }}</td>
            <td>{{ isSnapshot(entry) ? t('common.recordHistory.nightly') : entry.performedBy }}</td>
            <td>
              <span>{{ isSnapshot(entry) ? t('common.recordHistory.nightlyChange') : entry.eventType }}</span>
              <span class="record-history-part"> ({{ partLabel(entry) }})</span>
              <div v-if="entry.detail" class="hint">{{ entry.detail }}</div>
              <div v-if="entry.reason" class="hint">{{ t('common.recordHistory.reason', { reason: entry.reason }) }}</div>
            </td>
            <td>
              <ul v-if="entry.changes.length > 0" class="record-history-changes">
                <li v-for="change in entry.changes" :key="change.fieldName">
                  {{ t('common.recordHistory.change', { field: fieldLabel(change.fieldName), from: valueText(change.oldName, change.oldValue), to: valueText(change.newName, change.newValue) }) }}
                </li>
              </ul>
            </td>
          </tr>
        </tbody>
      </table>
      <p v-if="loading">{{ t('common.loading') }}</p>
      <button v-if="hasMore && !loading" type="button" @click="loadPage">{{ t('common.recordHistory.showMore') }}</button>
    </template>
  </details>
</template>

<style scoped>
.record-history { margin-top: var(--space-3, 1rem); }
.record-history summary { cursor: pointer; }
.record-history-title { display: inline; font-size: 1.1em; }
.record-history-table { width: 100%; }
.record-history-changes { margin: 0; padding-left: 1.2em; }
.record-history-part { color: var(--text-muted, #555); }
</style>
