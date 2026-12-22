<script setup>
// D-444: the user's scheduled reports, from the user menu: each one's report (a link to the page with its filters),
// schedule, recipients, next run and last result, with Edit, Pause/Resume, Send now and Delete. An administrator
// (ManageApplicationConfiguration) also sees everyone else's, and can pause, resume or delete them.
import { ref, computed, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRightsStore } from '../stores/rights'
import { confirmDelete } from '../composables/useConfirmDialog'
import { describeSchedule } from '../utils/reportQuery'
import { formatDateTime } from '../utils/formatLocale'
import { problemMessage } from '../utils/problemText'

const { t, locale } = useI18n()
const rights = useRightsStore()
const isAdmin = computed(() => rights.hasPermission('ManageApplicationConfiguration'))
const canSchedule = computed(() => rights.hasPermission('ScheduleReports'))

const mine = ref([])
const others = ref([])
const loading = ref(true)
const error = ref(null)
const message = ref(null)
const busyKey = ref(null)

async function getJson(url) {
  const response = await fetch(url)
  if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
  return response.json()
}

async function load() {
  loading.value = true
  error.value = null
  try {
    mine.value = await getJson('/api/report-subscriptions')
    if (isAdmin.value) {
      const mineKeys = new Set(mine.value.map(s => s.subscriptionKey))
      others.value = (await getJson('/api/report-subscriptions?all=true')).filter(s => !mineKeys.has(s.subscriptionKey))
    }
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
}

onMounted(load)

const RESULT_KEYS = {
  Sent: 'pages.scheduledReports.results.Sent',
  SentAsLink: 'pages.scheduledReports.results.SentAsLink',
  NotSignedIn: 'pages.scheduledReports.results.NotSignedIn',
  NoPermission: 'pages.scheduledReports.results.NoPermission',
  TooManyRows: 'pages.scheduledReports.results.TooManyRows',
  NotFound: 'pages.scheduledReports.results.NotFound',
  BadRecipients: 'pages.scheduledReports.results.BadRecipients',
  MailFailed: 'pages.scheduledReports.results.MailFailed',
  Failed: 'pages.scheduledReports.results.Failed'
}

function resultText(s) {
  if (!s.lastResult) return t('pages.scheduledReports.notRunYet')
  return RESULT_KEYS[s.lastResult] ? t(RESULT_KEYS[s.lastResult]) : s.lastResult
}

const failed = s => s.lastResult && !['Sent', 'SentAsLink'].includes(s.lastResult)

async function act(s, action, done) {
  busyKey.value = s.subscriptionKey
  error.value = null
  message.value = null
  try {
    const response = await fetch(`/api/report-subscriptions/${s.subscriptionKey}/${action}`, { method: 'POST' })
    if (!response.ok) throw new Error(await problemMessage(response, t('common.saveFailed', { status: response.status })))
    message.value = t(done, { name: s.subscriptionName })
    await load()
  } catch (err) {
    error.value = err.message
  } finally {
    busyKey.value = null
  }
}

async function remove(s) {
  if (!(await confirmDelete(t('pages.scheduledReports.confirmDelete', { name: s.subscriptionName })))) return
  busyKey.value = s.subscriptionKey
  error.value = null
  message.value = null
  try {
    const response = await fetch(`/api/report-subscriptions/${s.subscriptionKey}`, { method: 'DELETE' })
    if (!response.ok) throw new Error(await problemMessage(response, t('common.deleteFailed', { status: response.status })))
    message.value = t('pages.scheduledReports.deleted', { name: s.subscriptionName })
    await load()
  } catch (err) {
    error.value = err.message
  } finally {
    busyKey.value = null
  }
}

const sections = computed(() => [
  { key: 'mine', heading: null, rows: mine.value, owner: true },
  ...(isAdmin.value ? [{ key: 'others', heading: t('pages.scheduledReports.othersHeading'), rows: others.value, owner: false }] : [])
])
</script>

<template>
  <div>
    <h2>{{ t('pages.scheduledReports.title') }}</h2>
    <p>{{ t('pages.scheduledReports.intro') }}</p>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>

    <template v-else>
      <section v-for="section in sections" :key="section.key" :class="`scheduled-reports-${section.key}`">
        <h3 v-if="section.heading">{{ section.heading }}</h3>
        <p v-if="section.rows.length === 0" class="hint">
          {{ section.owner ? (canSchedule ? t('pages.scheduledReports.noneMine') : t('pages.scheduledReports.noneMineNoPermission')) : t('pages.scheduledReports.noneOthers') }}
        </p>
        <table v-else class="scheduled-reports-table">
          <thead>
            <tr>
              <th scope="col">{{ t('pages.scheduledReports.name') }}</th>
              <th v-if="!section.owner" scope="col">{{ t('pages.scheduledReports.owner') }}</th>
              <th scope="col">{{ t('pages.scheduledReports.report') }}</th>
              <th scope="col">{{ t('pages.scheduledReports.schedule') }}</th>
              <th scope="col">{{ t('pages.scheduledReports.recipients') }}</th>
              <th scope="col">{{ t('pages.scheduledReports.nextRun') }}</th>
              <th scope="col">{{ t('pages.scheduledReports.lastRun') }}</th>
              <th scope="col"><span class="visually-hidden">{{ t('pages.scheduledReports.actions') }}</span></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="s in section.rows" :key="s.subscriptionKey">
              <td>{{ s.subscriptionName }}</td>
              <td v-if="!section.owner">{{ s.ownerName }}</td>
              <td><router-link :to="s.pagePath">{{ s.reportTitle }}</router-link> <span class="hint">({{ s.format === 'csv' ? t('shell.scheduleReport.formatCsv') : t('shell.scheduleReport.formatExcel') }})</span></td>
              <td>{{ describeSchedule(t, locale, s) }}</td>
              <td class="scheduled-reports-recipients">{{ s.recipients }}</td>
              <td>{{ s.isPaused ? t('pages.scheduledReports.paused') : formatDateTime(s.nextRunAt) }}</td>
              <td>
                <template v-if="s.lastRunAt">{{ formatDateTime(s.lastRunAt) }}: </template>
                <span :class="{ 'scheduled-reports-failed': failed(s) }">{{ resultText(s) }}</span>
                <span v-if="s.lastDetail && failed(s)" class="hint"> {{ s.lastDetail }}</span>
              </td>
              <td class="scheduled-reports-actions">
                <router-link v-if="section.owner && canSchedule" :to="{ name: 'scheduled-report-edit', params: { subscriptionKey: String(s.subscriptionKey) } }"
                  :aria-label="t('common.editNamed', { name: s.subscriptionName })">{{ t('common.edit') }}</router-link>
                <button v-if="s.isPaused" type="button" :disabled="busyKey !== null" @click="act(s, 'resume', 'pages.scheduledReports.resumed')">{{ t('pages.scheduledReports.resume') }}</button>
                <button v-else type="button" :disabled="busyKey !== null" @click="act(s, 'pause', 'pages.scheduledReports.pausedMessage')">{{ t('pages.scheduledReports.pause') }}</button>
                <button v-if="section.owner && canSchedule && !s.isPaused" type="button" :disabled="busyKey !== null" @click="act(s, 'send-now', 'pages.scheduledReports.sendingNow')">{{ t('pages.scheduledReports.sendNow') }}</button>
                <button type="button" :disabled="busyKey !== null" :aria-label="t('common.deleteNamed', { name: s.subscriptionName })" @click="remove(s)">{{ t('common.delete') }}</button>
              </td>
            </tr>
          </tbody>
        </table>
      </section>
      <p class="hint">{{ t('pages.scheduledReports.timesHint') }}</p>
    </template>
  </div>
</template>

<style scoped>
.scheduled-reports-table {
  width: 100%;
}

.scheduled-reports-recipients {
  overflow-wrap: anywhere;
}

.scheduled-reports-actions {
  white-space: nowrap;
}

.scheduled-reports-actions > * + * {
  margin-left: var(--space-2);
}

.scheduled-reports-failed {
  color: var(--color-error-text);
}
</style>
