<script setup>
// D-443: add or change a program goal (ManageGoals). What it counts (% Compliant, at or past a stage, or a status),
// for which accounts (everything, one Application or one business unit), the target share and its date.
import { ref, computed, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { flash, savedMessage } from '../../composables/useFlash'

const { t } = useI18n()
const props = defineProps({ goalKey: { type: [String, Number], required: false, default: null } })
const router = useRouter()
const isEditMode = computed(() => props.goalKey !== null && props.goalKey !== undefined)

// Statuses outside the KPI's "in scope" can't be a goal (the API refuses them too).
const OUT_OF_SCOPE = ['Risk Accepted / Excluded', 'Archived']

const loading = ref(true)
const saving = ref(false)
const loadError = ref(null)
const saveError = ref(null)
const stages = ref([])
const statuses = ref([])
const applications = ref([])
const businessUnits = ref([])

const editing = ref({ goalName: '', measure: 'Compliant', stageKey: '', statusKey: '', scope: 'all', applicationKey: '', businessUnit: '', targetPercent: 90, targetDate: '' })

const statusOptions = computed(() => statuses.value.filter(s => !OUT_OF_SCOPE.includes(s.name)))

onMounted(async () => {
  try {
    const [reference, scopeOptions] = await Promise.all([
      fetch('/api/account-progress/reference-data'),
      fetch('/api/reports/scope-filter-options')
    ])
    if (!reference.ok) throw new Error(t('common.requestFailed', { status: reference.status }))
    const lists = await reference.json()
    stages.value = lists.dim_blueprint_stage ?? []
    statuses.value = lists.dim_progress_status ?? []
    if (scopeOptions.ok) {
      const options = await scopeOptions.json()
      applications.value = options.applications ?? []
      businessUnits.value = options.businessUnits ?? []
    }
    if (isEditMode.value) {
      const response = await fetch(`/api/goals/${props.goalKey}`)
      if (response.status === 404) throw new Error(t('reports.goalEdit.notFound'))
      if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
      const goal = await response.json()
      editing.value = {
        goalName: goal.goalName,
        measure: goal.measure,
        stageKey: goal.stageKey === null ? '' : String(goal.stageKey),
        statusKey: goal.statusKey === null ? '' : String(goal.statusKey),
        scope: goal.applicationKey ? 'application' : goal.businessUnit ? 'businessUnit' : 'all',
        applicationKey: goal.applicationKey ? String(goal.applicationKey) : '',
        businessUnit: goal.businessUnit ?? '',
        targetPercent: goal.targetPercent,
        targetDate: String(goal.targetDate).slice(0, 10)
      }
    }
  } catch (err) {
    loadError.value = err.message
  }
  loading.value = false
})

async function save() {
  saveError.value = null
  saving.value = true
  try {
    const e = editing.value
    const body = {
      goalName: e.goalName,
      measure: e.measure,
      stageKey: e.measure === 'Stage' && e.stageKey !== '' ? Number(e.stageKey) : null,
      statusKey: e.measure === 'Status' && e.statusKey !== '' ? Number(e.statusKey) : null,
      applicationKey: e.scope === 'application' && e.applicationKey !== '' ? Number(e.applicationKey) : null,
      businessUnit: e.scope === 'businessUnit' ? e.businessUnit : null,
      targetPercent: Number(e.targetPercent),
      targetDate: e.targetDate || null
    }
    const response = await fetch(isEditMode.value ? `/api/goals/${props.goalKey}` : '/api/goals', {
      method: isEditMode.value ? 'PUT' : 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(body)
    })
    if (!response.ok) {
      const problem = await response.json().catch(() => null)
      saveError.value = problem?.detail ?? t('common.saveFailed', { status: response.status })
      return
    }
    flash(savedMessage(t, e.goalName))
    router.push({ name: 'reports-goals' })
  } finally {
    saving.value = false
  }
}

function cancel() {
  router.push({ name: 'reports-goals' })
}
</script>

<template>
  <div>
    <h2>{{ isEditMode ? t('reports.goalEdit.editTitle') : t('reports.goalEdit.newTitle') }}</h2>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="loadError" role="alert">{{ loadError }}</p>

    <form v-else @submit.prevent="save">
      <p><label class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.name') }}</span> <input v-model="editing.goalName" required maxlength="200" /></label></p>

      <p>
        <label class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.measure') }}</span>
          <select v-model="editing.measure" name="measure">
            <option value="Compliant">{{ t('reports.goals.measureCompliant') }}</option>
            <option value="Stage">{{ t('reports.goalEdit.measureStage') }}</option>
            <option value="Status">{{ t('reports.goalEdit.measureStatus') }}</option>
          </select>
        </label>
        <label v-if="editing.measure === 'Stage'" class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.stage') }}</span>
          <select v-model="editing.stageKey" name="stageKey" required>
            <option value="" disabled>{{ t('reports.goalEdit.choose') }}</option>
            <option v-for="s in stages" :key="s.key" :value="String(s.key)">{{ s.name }}</option>
          </select>
        </label>
        <label v-if="editing.measure === 'Status'" class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.status') }}</span>
          <select v-model="editing.statusKey" name="statusKey" required>
            <option value="" disabled>{{ t('reports.goalEdit.choose') }}</option>
            <option v-for="s in statusOptions" :key="s.key" :value="String(s.key)">{{ s.name }}</option>
          </select>
        </label>
      </p>
      <p class="hint">{{ t('reports.goalEdit.measureHint') }}</p>

      <p>
        <label class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.scope') }}</span>
          <select v-model="editing.scope" name="scope">
            <option value="all">{{ t('reports.goals.scopeAll') }}</option>
            <option value="application">{{ t('reports.goalEdit.scopeApplication') }}</option>
            <option value="businessUnit">{{ t('reports.goalEdit.scopeBusinessUnit') }}</option>
          </select>
        </label>
        <label v-if="editing.scope === 'application'" class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.application') }}</span>
          <select v-model="editing.applicationKey" name="applicationKey" required>
            <option value="" disabled>{{ t('reports.goalEdit.choose') }}</option>
            <option v-for="a in applications" :key="a.applicationKey" :value="String(a.applicationKey)">{{ a.applicationName }}</option>
          </select>
        </label>
        <label v-if="editing.scope === 'businessUnit'" class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.businessUnit') }}</span>
          <input v-model="editing.businessUnit" name="businessUnit" list="goal-business-units" required maxlength="200" />
          <datalist id="goal-business-units">
            <option v-for="unit in businessUnits" :key="unit" :value="unit" />
          </datalist>
        </label>
      </p>

      <p>
        <label class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.targetPercent') }}</span>
          <input v-model="editing.targetPercent" type="number" min="0.1" max="100" step="0.1" required />
        </label>
        <label class="field-label"><span class="field-label-text">{{ t('reports.goalEdit.targetDate') }}</span>
          <input v-model="editing.targetDate" type="date" required />
        </label>
      </p>

      <p v-if="saveError" role="alert">{{ saveError }}</p>
      <button type="submit" class="btn-primary" :disabled="saving">{{ t('common.save') }}</button>
      <button type="button" @click="cancel">{{ t('common.cancel') }}</button>
    </form>
  </div>
</template>
