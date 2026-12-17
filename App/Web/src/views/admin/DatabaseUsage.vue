<script setup>
// D-392: where BlueTrack's database space goes: the data and log files and how full they are, the recovery model and
// why the log can't be reused, the last backups, the space by part of BlueTrack, and every table, largest first.
// Findings say what the numbers suggest (a log waiting for a log backup is the usual cause of a database that keeps
// growing); changing the recovery model or backups is the database administrator's call, so the page only explains.
import { ref, computed, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import ReportExportButtons from '../../components/ReportExportButtons.vue'
import { formatBytes } from '../../utils/formatBytes'
import { formatCount } from '../../utils/formatCount'
import { formatPercent, formatUtcDateTime } from '../../utils/formatLocale'

const { t } = useI18n()

const usage = ref(null)
const error = ref(null)
const loading = ref(true)
const showAllTables = ref(false)
const TABLES_SHOWN = 25

// Keys written out in full (D-227).
const areaKeys = {
  History: 'admin.databaseUsage.area_History',
  Audit: 'admin.databaseUsage.area_Audit',
  Staging: 'admin.databaseUsage.area_Staging',
  RunLogs: 'admin.databaseUsage.area_RunLogs',
  Discovery: 'admin.databaseUsage.area_Discovery',
  Targets: 'admin.databaseUsage.area_Targets',
  Risk: 'admin.databaseUsage.area_Risk',
  Accounts: 'admin.databaseUsage.area_Accounts',
  Other: 'admin.databaseUsage.area_Other'
}
const findingKeys = {
  LogWaitsForLogBackup: 'admin.databaseUsage.finding_LogWaitsForLogBackup',
  LogLargerThanData: 'admin.databaseUsage.finding_LogLargerThanData',
  NoFullBackupSeen: 'admin.databaseUsage.finding_NoFullBackupSeen'
}
const areaLabel = area => (areaKeys[area] ? t(areaKeys[area]) : area)

const summary = computed(() => usage.value?.summary ?? null)
const total = computed(() => (summary.value?.dataBytes ?? 0) + (summary.value?.logBytes ?? 0))
const share = (part, whole) => (whole ? part / whole : null)
const dataReserved = computed(() => usage.value?.tables.reduce((sum, table) => sum + table.reservedBytes, 0) ?? 0)
// D-393: the retention settings and the last purge.
const purge = computed(() => usage.value?.purge ?? null)
const purgeStatusKeys = {
  Running: 'admin.databaseUsage.purgeStatus_Running',
  Succeeded: 'admin.databaseUsage.purgeStatus_Succeeded',
  Failed: 'admin.databaseUsage.purgeStatus_Failed'
}
const purgeStatus = status => (purgeStatusKeys[status] ? t(purgeStatusKeys[status]) : status)
const kept = days => (days > 0 ? t('admin.databaseUsage.purgeKeptDays', { days: formatCount(days) }) : t('admin.databaseUsage.purgeKeptForever'))
const tablesShown = computed(() => (showAllTables.value ? usage.value?.tables : usage.value?.tables.slice(0, TABLES_SHOWN)) ?? [])

onMounted(async () => {
  try {
    const response = await fetch('/api/admin/database-usage')
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    usage.value = await response.json()
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
})
</script>

<template>
  <div>
    <h2>{{ t('admin.databaseUsage.title') }}</h2>
    <p class="hint">{{ t('admin.databaseUsage.intro') }}</p>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="error" role="alert">{{ t('admin.databaseUsage.loadFailed', { error }) }}</p>
    <template v-else-if="usage">
      <ul v-if="usage.findings.length" class="usage-findings">
        <li v-for="f in usage.findings" :key="f" :class="`finding-${f}`">{{ findingKeys[f] ? t(findingKeys[f]) : f }}</li>
      </ul>

      <h3>{{ t('admin.databaseUsage.filesTitle') }}</h3>
      <dl class="usage-summary">
        <dt>{{ t('admin.databaseUsage.database') }}</dt><dd><code>{{ summary.databaseName }}</code></dd>
        <dt>{{ t('admin.databaseUsage.total') }}</dt><dd class="usage-total">{{ formatBytes(total) }}</dd>
        <dt>{{ t('admin.databaseUsage.dataFile') }}</dt>
        <dd class="usage-data">{{ t('admin.databaseUsage.fileUse', { size: formatBytes(summary.dataBytes), used: formatBytes(summary.dataUsedBytes), percent: formatPercent(share(summary.dataUsedBytes, summary.dataBytes)) }) }}</dd>
        <dt>{{ t('admin.databaseUsage.logFile') }}</dt>
        <dd class="usage-log">{{ t('admin.databaseUsage.fileUse', { size: formatBytes(summary.logBytes), used: formatBytes(summary.logUsedBytes), percent: formatPercent(share(summary.logUsedBytes, summary.logBytes)) }) }}</dd>
        <dt>{{ t('admin.databaseUsage.recoveryModel') }}</dt><dd class="usage-recovery">{{ summary.recoveryModel }}</dd>
        <dt>{{ t('admin.databaseUsage.logReuseWait') }}</dt><dd class="usage-log-wait">{{ summary.logReuseWait }}</dd>
        <template v-if="usage.backups">
          <dt>{{ t('admin.databaseUsage.lastFullBackup') }}</dt><dd>{{ formatUtcDateTime(usage.backups.lastFullBackup) || t('admin.databaseUsage.none') }}</dd>
          <dt>{{ t('admin.databaseUsage.lastDifferentialBackup') }}</dt><dd>{{ formatUtcDateTime(usage.backups.lastDifferentialBackup) || t('admin.databaseUsage.none') }}</dd>
          <dt>{{ t('admin.databaseUsage.lastLogBackup') }}</dt><dd class="usage-last-log-backup">{{ formatUtcDateTime(usage.backups.lastLogBackup) || t('admin.databaseUsage.none') }}</dd>
        </template>
      </dl>
      <p v-if="!usage.backups" class="hint backups-unknown">{{ t('admin.databaseUsage.backupsUnknown') }}</p>

      <template v-if="purge">
        <h3>{{ t('admin.databaseUsage.purgeTitle') }}</h3>
        <p class="hint">{{ t('admin.databaseUsage.purgeHint') }}</p>
        <dl class="usage-purge">
          <dt>{{ t('admin.databaseUsage.purgeDeletedAccounts') }}</dt><dd class="purge-accounts">{{ kept(purge.deletedAccountRetentionDays) }}</dd>
          <dt>{{ t('admin.databaseUsage.purgeHistory') }}</dt><dd class="purge-history">{{ kept(purge.historyRetentionDays) }}</dd>
          <dt>{{ t('admin.databaseUsage.purgeRunLogs') }}</dt><dd class="purge-run-logs">{{ kept(purge.runLogRetentionDays) }}</dd>
          <dt>{{ t('admin.databaseUsage.purgeLastRun') }}</dt>
          <dd class="purge-last-run">
            <template v-if="purge.lastRun">
              {{ t('admin.databaseUsage.purgeRunResult', {
                when: formatUtcDateTime(purge.lastRun.startedAt), status: purgeStatus(purge.lastRun.status),
                accounts: formatCount(purge.lastRun.accountsRemoved), history: formatCount(purge.lastRun.historyRowsRemoved),
                runLogs: formatCount(purge.lastRun.runLogRowsRemoved) }) }}
              <span v-if="purge.lastRun.errorMessage" class="purge-error">{{ t('admin.databaseUsage.purgeRunError', { error: purge.lastRun.errorMessage }) }}</span>
            </template>
            <template v-else>{{ t('admin.databaseUsage.purgeNever') }}</template>
          </dd>
        </dl>
      </template>

      <h3>{{ t('admin.databaseUsage.areasTitle') }}</h3>
      <p class="hint">{{ t('admin.databaseUsage.areasHint') }}</p>
      <table class="usage-areas">
        <thead>
          <tr>
            <th>{{ t('admin.databaseUsage.colArea') }}</th>
            <th>{{ t('admin.databaseUsage.colSize') }}</th>
            <th>{{ t('admin.databaseUsage.colShare') }}</th>
            <th>{{ t('admin.databaseUsage.colRows') }}</th>
            <th>{{ t('admin.databaseUsage.colTables') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="a in usage.areas" :key="a.area">
            <td>{{ areaLabel(a.area) }}</td>
            <td>{{ formatBytes(a.reservedBytes) }}</td>
            <td>{{ formatPercent(share(a.reservedBytes, dataReserved)) }}</td>
            <td>{{ formatCount(a.rowCount) }}</td>
            <td>{{ formatCount(a.tableCount) }}</td>
          </tr>
        </tbody>
      </table>

      <h3>{{ t('admin.databaseUsage.tablesTitle') }}</h3>
      <ReportExportButtons path="/api/admin/database-usage/export" />
      <table class="usage-tables">
        <thead>
          <tr>
            <th>{{ t('admin.databaseUsage.colTable') }}</th>
            <th>{{ t('admin.databaseUsage.colArea') }}</th>
            <th>{{ t('admin.databaseUsage.colRows') }}</th>
            <th>{{ t('admin.databaseUsage.colSize') }}</th>
            <th>{{ t('admin.databaseUsage.colData') }}</th>
            <th>{{ t('admin.databaseUsage.colIndexes') }}</th>
            <th>{{ t('admin.databaseUsage.colUnused') }}</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in tablesShown" :key="`${row.schemaName}.${row.tableName}`">
            <td><code>{{ row.schemaName }}.{{ row.tableName }}</code></td>
            <td>{{ areaLabel(row.area) }}</td>
            <td>{{ formatCount(row.rowCount) }}</td>
            <td>{{ formatBytes(row.reservedBytes) }}</td>
            <td>{{ formatBytes(row.dataBytes) }}</td>
            <td>{{ formatBytes(row.indexBytes) }}</td>
            <td>{{ formatBytes(row.unusedBytes) }}</td>
          </tr>
        </tbody>
      </table>
      <p v-if="usage.tables.length > TABLES_SHOWN">
        <button type="button" class="show-all-tables" @click="showAllTables = !showAllTables">
          {{ showAllTables ? t('admin.databaseUsage.showFewer', { count: formatCount(TABLES_SHOWN) }) : t('admin.databaseUsage.showAll', { count: formatCount(usage.tables.length) }) }}
        </button>
      </p>
    </template>
  </div>
</template>
