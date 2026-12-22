<script setup>
// D-444: changes one of the user's scheduled reports: its name, format, schedule and recipients. The report and its
// filters stay as subscribed (subscribe again from the report for other filters).
import { ref, reactive, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import ReportScheduleFields from '../components/ReportScheduleFields.vue'
import { problemMessage } from '../utils/problemText'

const props = defineProps({
  subscriptionKey: { type: String, required: true }
})

const { t } = useI18n()
const router = useRouter()

const loading = ref(true)
const loadError = ref(null)
const saveError = ref(null)
const saving = ref(false)
const subscription = ref(null)
const rules = ref(null)
const form = reactive({ subscriptionName: '', format: 'xlsx', frequency: 'Daily', runTime: '07:00', runDayOfWeek: null, runDayOfMonth: null, recipients: '' })

onMounted(async () => {
  try {
    const [response, rulesResponse] = await Promise.all([
      fetch(`/api/report-subscriptions/${props.subscriptionKey}`),
      fetch('/api/report-subscriptions/rules')
    ])
    if (response.status === 404) throw new Error(t('pages.scheduledReportEdit.notFound'))
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    subscription.value = await response.json()
    if (rulesResponse.ok) rules.value = await rulesResponse.json()
    const s = subscription.value
    Object.assign(form, {
      subscriptionName: s.subscriptionName, format: s.format, frequency: s.frequency, runTime: s.runTime,
      runDayOfWeek: s.runDayOfWeek, runDayOfMonth: s.runDayOfMonth, recipients: s.recipients
    })
  } catch (err) {
    loadError.value = err.message
  } finally {
    loading.value = false
  }
})

async function save() {
  saving.value = true
  saveError.value = null
  try {
    const response = await fetch(`/api/report-subscriptions/${props.subscriptionKey}`, {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ ...form })
    })
    if (!response.ok) throw new Error(await problemMessage(response, t('common.saveFailed', { status: response.status })))
    router.push({ name: 'scheduled-reports' })
  } catch (err) {
    saveError.value = err.message
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <div>
    <h2>{{ t('pages.scheduledReportEdit.title') }}</h2>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="loadError" role="alert">{{ loadError }}</p>

    <form v-else @submit.prevent="save">
      <p>
        {{ t('pages.scheduledReportEdit.report') }}
        <router-link :to="subscription.pagePath">{{ subscription.reportTitle }}</router-link>
      </p>
      <p class="hint">{{ t('pages.scheduledReportEdit.reportHint') }}</p>
      <p><label class="field-label"><span class="field-label-text">{{ t('shell.scheduleReport.name') }}</span> <input v-model="form.subscriptionName" name="subscriptionName" required maxlength="200" /></label></p>
      <ReportScheduleFields :value="form" :rules="rules" id-prefix="scheduled-report-edit" />
      <p v-if="saveError" role="alert">{{ saveError }}</p>
      <button type="submit" class="btn-primary" :disabled="saving">{{ t('common.save') }}</button>
      <button type="button" @click="router.push({ name: 'scheduled-reports' })">{{ t('common.cancel') }}</button>
    </form>
  </div>
</template>
