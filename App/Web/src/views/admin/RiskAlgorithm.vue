<script setup>
// D-414: Admin > Risk Score, Algorithm (moved from Global Application Configuration): how an account's risk score is
// combined from what it can reach. A change marks every score to recalculate (D-306).
import { ref, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'

const { t } = useI18n()

const algorithm = ref(null)
const error = ref(null)
const message = ref(null)
const saving = ref(false)

onMounted(async () => {
  try {
    const response = await fetch('/api/admin/risk-score/algorithm')
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    algorithm.value = (await response.json()).activeRiskAlgorithm
  } catch (err) {
    error.value = err.message
  }
})

async function save() {
  error.value = null
  message.value = null
  saving.value = true
  try {
    const response = await fetch('/api/admin/risk-score/algorithm', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ activeRiskAlgorithm: algorithm.value })
    })
    if (!response.ok) {
      const problem = await response.json().catch(() => null)
      error.value = problem?.detail ?? t('common.requestFailed', { status: response.status })
      return
    }
    const body = await response.json()
    message.value = body.rescore ? t('admin.riskAlgorithm.savedRescore') : t('common.saved')
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <div>
    <p>{{ t('admin.riskAlgorithm.intro') }}</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="algorithm === null && !error" role="status">{{ t('common.loading') }}</p>
    <form v-if="algorithm !== null" @submit.prevent="save">
      <fieldset>
        <legend>{{ t('admin.riskAlgorithm.label') }}</legend>
        <label class="choice">
          <input v-model="algorithm" type="radio" name="algorithm" value="DominantPlusTail" />
          <strong>{{ t('admin.riskAlgorithm.dominantPlusTail') }}</strong>: {{ t('admin.riskAlgorithm.dominantPlusTailHelp') }}
        </label>
        <label class="choice">
          <input v-model="algorithm" type="radio" name="algorithm" value="CombinedExposure" />
          <strong>{{ t('admin.riskAlgorithm.combinedExposure') }}</strong>: {{ t('admin.riskAlgorithm.combinedExposureHelp') }}
        </label>
      </fieldset>
      <p><small>{{ t('admin.riskAlgorithm.changeHelp') }}</small></p>
      <p><button type="submit" class="btn-primary" :disabled="saving">{{ t('common.save') }}</button></p>
    </form>
  </div>
</template>

<style scoped>
.choice {
  display: block;
  margin: var(--space-1) 0;
}
</style>
