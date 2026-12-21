<script setup>
// D-124 Phase 4: the "Add Recipient" form, moved off Notifications.vue. D-431: it also edits a recipient
// (admin-notification-recipient-edit), and limits one to chosen Applications: a limited recipient gets only the
// Application-related emails, with only their Applications' rows. The list comes from GET recipients (small and
// admin-curated), so edit mode finds the row by key rather than needing a GET-by-id endpoint.
import { ref, computed, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { flash, savedMessage } from '../../composables/useFlash'
import { problemMessage } from '../../utils/problemText'
import { useI18n } from 'vue-i18n'

const { t } = useI18n()

const props = defineProps({ recipientKey: { type: [String, Number], required: false, default: null } })
const router = useRouter()
const isEditMode = computed(() => props.recipientKey !== null && props.recipientKey !== undefined)

const recipient = ref({ email: '', displayName: '', isActive: true })
const limited = ref(false)
const applicationKeys = ref([])
const choices = ref([])
const loading = ref(true)
const loadError = ref(null)
const saveError = ref(null)
const saving = ref(false)

onMounted(async () => {
  try {
    const choicesResponse = await fetch('/api/admin/notifications/recipients/application-choices')
    choices.value = choicesResponse.ok ? await choicesResponse.json() : []
    if (isEditMode.value) {
      const response = await fetch('/api/admin/notifications/recipients')
      if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
      const match = (await response.json()).find(r => String(r.recipientKey) === String(props.recipientKey))
      if (!match) throw new Error(t('admin.notificationRecipientCreate.notFound'))
      recipient.value = { email: match.email, displayName: match.displayName ?? '', isActive: match.isActive }
      applicationKeys.value = [...(match.applicationKeys ?? [])]
      limited.value = applicationKeys.value.length > 0
    }
  } catch (err) {
    loadError.value = err.message
  } finally {
    loading.value = false
  }
})

async function save() {
  saveError.value = null
  if (limited.value && applicationKeys.value.length === 0) {
    saveError.value = t('admin.notificationRecipientCreate.chooseApplication')
    return
  }
  saving.value = true
  try {
    const url = isEditMode.value ? `/api/admin/notifications/recipients/${props.recipientKey}` : '/api/admin/notifications/recipients'
    const response = await fetch(url, {
      method: isEditMode.value ? 'PUT' : 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ ...recipient.value, applicationKeys: limited.value ? applicationKeys.value : [] })
    })
    if (!response.ok) {
      saveError.value = await problemMessage(response, t('admin.notificationRecipientCreate.addFailed', { status: response.status }))
      return
    }
    flash(savedMessage(t, recipient.value.email))
    router.push({ name: 'admin-notifications' })
  } finally {
    saving.value = false
  }
}

function cancel() {
  router.push({ name: 'admin-notifications' })
}
</script>

<template>
  <div>
    <h2>{{ isEditMode ? t('admin.notificationRecipientCreate.editTitle') : t('admin.notificationRecipientCreate.title') }}</h2>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="loadError" role="alert">{{ loadError }}</p>
    <form v-else @submit.prevent="save">
      <p><label class="field-label"><span class="field-label-text">{{ t('admin.notificationRecipientCreate.email') }}</span> <input v-model="recipient.email" type="email" required /></label></p>
      <p><label class="field-label"><span class="field-label-text">{{ t('admin.notificationRecipientCreate.displayName') }}</span> <input v-model="recipient.displayName" /></label></p>
      <fieldset data-testid="recipient-limit">
        <legend>{{ t('admin.notificationRecipientCreate.limitLegend') }}</legend>
        <label style="display: block"><input v-model="limited" type="radio" name="limited" :value="false" data-testid="recipient-every-email" /> {{ t('admin.notificationRecipientCreate.everyEmail') }}</label>
        <label style="display: block"><input v-model="limited" type="radio" name="limited" :value="true" data-testid="recipient-only-applications" /> {{ t('admin.notificationRecipientCreate.onlyApplications') }}</label>
        <p v-if="limited">
          <label class="field-label"><span class="field-label-text">{{ t('admin.notificationRecipientCreate.applications') }}</span>
            <select v-model="applicationKeys" multiple size="8" data-testid="recipient-applications">
              <option v-for="app in choices" :key="app.applicationKey" :value="app.applicationKey">{{ app.applicationCode ? `${app.applicationName} (${app.applicationCode})` : app.applicationName }}</option>
            </select>
          </label>
        </p>
        <p><small>{{ t('admin.notificationRecipientCreate.limitHint') }}</small></p>
      </fieldset>
      <p v-if="saveError" role="alert">{{ saveError }}</p>
      <button type="submit" class="btn-primary" :disabled="saving">{{ isEditMode ? t('common.save') : t('admin.notificationRecipientCreate.addRecipient') }}</button>
      <button type="button" @click="cancel">{{ t('common.cancel') }}</button>
    </form>
  </div>
</template>
