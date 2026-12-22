<script setup>
// D-444: Schedule... beside Export CSV / Export Excel (ScheduleReports). Opens a short form (name, format, schedule,
// recipients) that subscribes to this export with the page's current filters and sort; the email links back to this
// page with the same filters. The API checks, as the user, that they may run the export.
import { ref, reactive, computed, inject } from 'vue'
import { routeLocationKey } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useRightsStore } from '../stores/rights'
import { exportQuery } from '../utils/reportQuery'
import ReportScheduleFields from './ReportScheduleFields.vue'

const props = defineProps({
  // The report's export endpoint, e.g. '/api/reports/risk-score/export'.
  path: { type: String, required: true },
  // The page's current filters and sort, as ReportExportButtons sends them.
  params: { type: Object, default: () => ({}) }
})

const { t } = useI18n()
const route = inject(routeLocationKey, null)
const rights = useRightsStore()
const canSchedule = computed(() => rights.hasPermission('ScheduleReports'))

const open = ref(false)
const rules = ref(null)
const saving = ref(false)
const error = ref(null)
const done = ref(false)
const reportTitle = computed(() => (route?.meta?.breadcrumb ? t(route.meta.breadcrumb) : t('shell.scheduleReport.defaultTitle')))
const form = reactive({ subscriptionName: '', format: 'xlsx', frequency: 'Weekly', runTime: '07:00', runDayOfWeek: 1, runDayOfMonth: null, recipients: '' })

async function toggle() {
  open.value = !open.value
  done.value = false
  error.value = null
  if (!open.value) return
  if (!form.subscriptionName) form.subscriptionName = reportTitle.value
  if (rules.value) return
  try {
    const response = await fetch('/api/report-subscriptions/rules')
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    rules.value = await response.json()
    if (!form.recipients && rules.value.ownEmail) form.recipients = rules.value.ownEmail
  } catch (err) {
    error.value = err.message
  }
}

async function save() {
  saving.value = true
  error.value = null
  try {
    const response = await fetch('/api/report-subscriptions', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({
        ...form,
        reportTitle: reportTitle.value,
        exportPath: props.path,
        query: exportQuery(props.params).toString(),
        pagePath: route?.fullPath ?? '/'
      })
    })
    if (!response.ok) {
      const problem = await response.json().catch(() => null)
      throw new Error(problem?.detail ?? problem?.title ?? t('common.saveFailed', { status: response.status }))
    }
    open.value = false
    done.value = true
  } catch (err) {
    error.value = err.message
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <template v-if="canSchedule">
    <button type="button" class="schedule-report-toggle" aria-controls="schedule-report-form" :aria-expanded="open ? 'true' : 'false'" @click="toggle">
      {{ t('shell.scheduleReport.button') }}
    </button>
    <span v-if="done" role="status">
      {{ t('shell.scheduleReport.saved') }}
      <router-link :to="{ name: 'scheduled-reports' }">{{ t('shell.userMenu.scheduledReports') }}</router-link>
    </span>
    <form v-if="open" id="schedule-report-form" class="schedule-report-form" :aria-label="t('shell.scheduleReport.formLabel')" @submit.prevent="save">
      <p class="hint">{{ t('shell.scheduleReport.intro', { report: reportTitle }) }}</p>
      <p><label class="field-label"><span class="field-label-text">{{ t('shell.scheduleReport.name') }}</span> <input v-model="form.subscriptionName" name="subscriptionName" required maxlength="200" /></label></p>
      <ReportScheduleFields :value="form" :rules="rules" id-prefix="schedule-report" />
      <p v-if="error" role="alert" class="schedule-report-error">{{ error }}</p>
      <button type="submit" class="btn-primary" :disabled="saving">{{ saving ? t('shell.scheduleReport.saving') : t('shell.scheduleReport.save') }}</button>
      <button type="button" @click="toggle">{{ t('common.cancel') }}</button>
    </form>
    <p v-else-if="error" role="alert" class="schedule-report-error">{{ error }}</p>
  </template>
</template>

<style scoped>
.schedule-report-form {
  flex-basis: 100%;
  padding: var(--space-3);
  border: 1px solid var(--color-border);
}

.schedule-report-error {
  flex-basis: 100%;
  margin: 0;
  color: var(--color-error-text);
}
</style>
