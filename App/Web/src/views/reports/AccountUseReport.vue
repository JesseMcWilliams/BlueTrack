<script setup>
// D-390: Reports > Logon and Reconcile Accounts. GET /api/reports/account-use (ViewDashboard): each account that
// current accounts use as their logon or reconcile account (PVWA's classic account details, Self-Hosted Direct),
// with how many use it and in which Safes, and its CPM health. Failing or deleted ones come first: each stops the
// accounts that depend on it. One BlueTrack doesn't track is named as PVWA gives it.
import RecordLink from '../../components/RecordLink.vue'
import { ref, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { formatDate } from '../../utils/formatDate'
import { formatCount } from '../../utils/formatCount'
import ReportExportButtons from '../../components/ReportExportButtons.vue'

const { t } = useI18n()
const items = ref([])
const error = ref(null)
const loading = ref(true)

onMounted(async () => {
  try {
    const response = await fetch('/api/reports/account-use')
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    items.value = await response.json()
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
})

const accountLabel = row => row.accountKey ? (row.userName || row.cyberArkName) : row.cyberArkName
</script>

<template>
  <div>
    <h2>{{ t('reports.accountUse.title') }}</h2>
    <p class="hint">{{ t('reports.accountUse.hint') }}</p>
    <ReportExportButtons path="/api/reports/account-use/export" />
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="error" role="alert">{{ t('reports.accountUse.loadFailed', { error }) }}</p>
    <p v-else-if="items.length === 0">{{ t('reports.accountUse.empty') }}</p>
    <table v-else>
      <thead>
        <tr>
          <th>{{ t('reports.accountUse.colAccount') }}</th>
          <th>{{ t('reports.accountUse.colAddress') }}</th>
          <th>{{ t('reports.accountUse.colSafe') }}</th>
          <th>{{ t('reports.accountUse.colLogonFor') }}</th>
          <th>{{ t('reports.accountUse.colReconcileFor') }}</th>
          <th>{{ t('reports.accountUse.colUsedInSafes') }}</th>
          <th>{{ t('reports.accountUse.colCpmStatus') }}</th>
          <th>{{ t('reports.accountUse.colLastVerified') }}</th>
          <th>{{ t('reports.accountUse.colLastReconciled') }}</th>
          <th>{{ t('reports.accountUse.colLastChanged') }}</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in items" :key="row.accountKey ?? row.cyberArkName">
          <td>
            <router-link v-if="row.accountKey && row.hasPage" :to="{ name: 'account-progress-detail', params: { accountKey: row.accountKey } }">{{ accountLabel(row) }}</router-link>
            <template v-else>{{ accountLabel(row) }}</template>
            <span v-if="!row.accountKey" class="not-tracked">{{ ' ' + t('reports.accountUse.notTracked') }}</span>
            <span v-else-if="row.isDeleted" class="deleted-badge">{{ ' ' + t('reports.accountUse.deleted') }}</span>
          </td>
          <td>{{ row.address ?? '' }}</td>
          <td><RecordLink kind="safe" :record-key="row.safeKey" :label="row.safeName ?? ''" /></td>
          <td>{{ formatCount(row.logonUses) }}</td>
          <td>{{ formatCount(row.reconcileUses) }}</td>
          <td>{{ row.usingSafes ?? '' }}</td>
          <td :class="{ 'cpm-failing': row.cpmStatus === 'failure' }">{{ row.cpmStatus ?? '' }}<template v-if="row.cpmFailureSince">{{ ' ' + t('reports.accountUse.failingSince', { date: formatDate(row.cpmFailureSince) }) }}</template></td>
          <td>{{ formatDate(row.lastVerifiedDate) }}</td>
          <td>{{ formatDate(row.lastReconciledDate) }}</td>
          <td>{{ formatDate(row.lastCPMModifiedDate) }}</td>
        </tr>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.hint {
  max-width: 60em;
}
.cpm-failing {
  color: var(--color-error-text);
  font-weight: bold;
}
</style>
