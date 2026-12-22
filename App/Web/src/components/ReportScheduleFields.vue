<script setup>
// D-444: a scheduled report's format, schedule and recipients, shared by Schedule... (ScheduleReport) and the page
// that changes one (ScheduledReportEdit). The schedule is server local time. The recipients are checked against
// the allowed email domains (Global Application Configuration) or the subscriber's own address; the API checks again.
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { weekdayName } from '../utils/reportQuery'

const props = defineProps({
  // { format, frequency, runTime, runDayOfWeek, runDayOfMonth, recipients }; its fields are changed in place.
  value: { type: Object, required: true },
  // GET /api/report-subscriptions/rules, or null while it loads.
  rules: { type: Object, default: null },
  // Keeps the fields' ids apart when two forms are on a page.
  idPrefix: { type: String, default: 'schedule' }
})

const { t, locale } = useI18n()
const s = props.value
const weekdays = computed(() => [0, 1, 2, 3, 4, 5, 6].map(day => ({ day, name: weekdayName(locale.value, day) })))
const monthDays = Array.from({ length: 28 }, (_, i) => i + 1)

const recipientsHint = computed(() => {
  const rules = props.rules
  if (!rules) return ''
  if (rules.allowedDomains.length > 0) {
    const domains = rules.allowedDomains.map(d => '@' + d).join(', ')
    return rules.ownEmail
      ? t('shell.scheduleReport.recipientsHintDomainsOwn', { domains, email: rules.ownEmail, max: rules.maxRecipients })
      : t('shell.scheduleReport.recipientsHintDomains', { domains, max: rules.maxRecipients })
  }
  return rules.ownEmail ? t('shell.scheduleReport.recipientsHintOwn', { email: rules.ownEmail }) : t('shell.scheduleReport.recipientsHintNone')
})

function onFrequency() {
  if (s.frequency === 'Weekly' && (s.runDayOfWeek === null || s.runDayOfWeek === undefined)) s.runDayOfWeek = 1
  if (s.frequency === 'Monthly' && (s.runDayOfMonth === null || s.runDayOfMonth === undefined)) s.runDayOfMonth = 1
}
</script>

<template>
  <div class="report-schedule-fields">
    <p>
      <label class="field-label"><span class="field-label-text">{{ t('shell.scheduleReport.format') }}</span>
        <select v-model="s.format" name="format">
          <option value="xlsx">{{ t('shell.scheduleReport.formatExcel') }}</option>
          <option value="csv">{{ t('shell.scheduleReport.formatCsv') }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('shell.scheduleReport.frequency') }}</span>
        <select v-model="s.frequency" name="frequency" @change="onFrequency">
          <option value="Daily">{{ t('shell.scheduleReport.daily') }}</option>
          <option value="Weekly">{{ t('shell.scheduleReport.weekly') }}</option>
          <option value="Monthly">{{ t('shell.scheduleReport.monthly') }}</option>
        </select>
      </label>
      <label v-if="s.frequency === 'Weekly'" class="field-label"><span class="field-label-text">{{ t('shell.scheduleReport.dayOfWeek') }}</span>
        <select v-model.number="s.runDayOfWeek" name="runDayOfWeek" required>
          <option v-for="w in weekdays" :key="w.day" :value="w.day">{{ w.name }}</option>
        </select>
      </label>
      <label v-if="s.frequency === 'Monthly'" class="field-label"><span class="field-label-text">{{ t('shell.scheduleReport.dayOfMonth') }}</span>
        <select v-model.number="s.runDayOfMonth" name="runDayOfMonth" required>
          <option v-for="d in monthDays" :key="d" :value="d">{{ d }}</option>
          <option :value="0">{{ t('shell.scheduleReport.lastDay') }}</option>
        </select>
      </label>
      <label class="field-label"><span class="field-label-text">{{ t('shell.scheduleReport.time') }}</span>
        <input v-model="s.runTime" name="runTime" type="time" required />
      </label>
    </p>
    <p class="hint">{{ t('shell.scheduleReport.timeHint') }}</p>
    <p>
      <label class="field-label" :for="`${idPrefix}-recipients`"><span class="field-label-text">{{ t('shell.scheduleReport.recipients') }}</span></label>
      <textarea :id="`${idPrefix}-recipients`" v-model="s.recipients" name="recipients" rows="2" cols="50" maxlength="2000" required :aria-describedby="`${idPrefix}-recipients-hint`"></textarea>
    </p>
    <p :id="`${idPrefix}-recipients-hint`" class="hint">{{ recipientsHint }}</p>
  </div>
</template>
