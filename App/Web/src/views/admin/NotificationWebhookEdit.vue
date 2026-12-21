<script setup>
// D-432: add or edit a notification webhook. Its URL is never typed here: it is the password of a stored credential
// (Admin > Credentials & LDAP), so it stays in the Secrets Store. Choosing the credential also needs ManageCredentials,
// the permission that lists them (GET /api/admin/credentials); without it, an existing webhook keeps its credential.
import { ref, computed, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { flash, savedMessage } from '../../composables/useFlash'
import { problemMessage } from '../../utils/problemText'
import { useI18n } from 'vue-i18n'

const { t } = useI18n()

const props = defineProps({ webhookKey: { type: [String, Number], required: false, default: null } })
const router = useRouter()
const isEditMode = computed(() => props.webhookKey !== null && props.webhookKey !== undefined)

const webhook = ref({ displayName: '', format: 'Teams', credentialKey: null, isActive: true, notificationTypeNames: [] })
const credentialName = ref(null)
const credentials = ref([])
const canChooseCredential = ref(false)
const types = ref([])
const loading = ref(true)
const loadError = ref(null)
const saveError = ref(null)
const saving = ref(false)

const formats = ['Teams', 'Slack', 'Json']
// Literal keys, so the i18n coverage test can see each one is used.
const formatLabels = computed(() => ({
  Teams: t('admin.notificationWebhookEdit.formats.Teams'),
  Slack: t('admin.notificationWebhookEdit.formats.Slack'),
  Json: t('admin.notificationWebhookEdit.formats.Json')
}))
const formatHints = computed(() => ({
  Teams: t('admin.notificationWebhookEdit.formatHints.Teams'),
  Slack: t('admin.notificationWebhookEdit.formatHints.Slack'),
  Json: t('admin.notificationWebhookEdit.formatHints.Json')
}))

onMounted(async () => {
  try {
    const [credentialsResponse, typesResponse] = await Promise.all([
      fetch('/api/admin/credentials'),
      fetch('/api/admin/notifications/types')
    ])
    canChooseCredential.value = credentialsResponse.ok
    credentials.value = credentialsResponse.ok ? await credentialsResponse.json() : []
    types.value = typesResponse.ok ? await typesResponse.json() : []
    if (isEditMode.value) {
      const response = await fetch('/api/admin/notifications/webhooks')
      if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
      const match = (await response.json()).find(w => String(w.webhookKey) === String(props.webhookKey))
      if (!match) throw new Error(t('admin.notificationWebhookEdit.notFound'))
      webhook.value = {
        displayName: match.displayName,
        format: match.format,
        credentialKey: match.credentialKey,
        isActive: match.isActive,
        notificationTypeNames: [...match.notificationTypeNames]
      }
      credentialName.value = match.credentialName
    }
  } catch (err) {
    loadError.value = err.message
  } finally {
    loading.value = false
  }
})

async function save() {
  saveError.value = null
  if (webhook.value.credentialKey === null) {
    saveError.value = t('admin.notificationWebhookEdit.chooseCredential')
    return
  }
  saving.value = true
  try {
    const url = isEditMode.value ? `/api/admin/notifications/webhooks/${props.webhookKey}` : '/api/admin/notifications/webhooks'
    const response = await fetch(url, {
      method: isEditMode.value ? 'PUT' : 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(webhook.value)
    })
    if (!response.ok) {
      saveError.value = await problemMessage(response, t('admin.notificationWebhookEdit.saveFailed', { status: response.status }))
      return
    }
    flash(savedMessage(t, webhook.value.displayName))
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
    <h2>{{ isEditMode ? t('admin.notificationWebhookEdit.editTitle') : t('admin.notificationWebhookEdit.title') }}</h2>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="loadError" role="alert">{{ loadError }}</p>
    <form v-else @submit.prevent="save">
      <p><label class="field-label"><span class="field-label-text">{{ t('admin.notificationWebhookEdit.name') }}</span> <input v-model="webhook.displayName" required maxlength="200" data-testid="webhook-name" /></label></p>
      <p>
        <label class="field-label"><span class="field-label-text">{{ t('admin.notificationWebhookEdit.format') }}</span>
          <select v-model="webhook.format" data-testid="webhook-format">
            <option v-for="format in formats" :key="format" :value="format">{{ formatLabels[format] }}</option>
          </select>
        </label>
      </p>
      <p><small>{{ formatHints[webhook.format] }}</small></p>
      <p v-if="canChooseCredential">
        <label class="field-label"><span class="field-label-text">{{ t('admin.notificationWebhookEdit.credential') }}</span>
          <select v-model="webhook.credentialKey" data-testid="webhook-credential">
            <option :value="null" disabled>{{ t('admin.notificationWebhookEdit.chooseCredentialOption') }}</option>
            <option v-for="credential in credentials" :key="credential.credentialKey" :value="credential.credentialKey">{{ credential.credentialName }}</option>
          </select>
        </label>
      </p>
      <p v-else data-testid="webhook-credential-locked">
        {{ t('admin.notificationWebhookEdit.credential') }} {{ credentialName ?? '—' }}
        <br /><small>{{ t('admin.notificationWebhookEdit.credentialPermission') }}</small>
      </p>
      <p><small>{{ t('admin.notificationWebhookEdit.credentialHint') }}</small></p>
      <p><label><input v-model="webhook.isActive" type="checkbox" data-testid="webhook-active" /> {{ t('common.active') }}</label></p>
      <fieldset data-testid="webhook-types">
        <legend>{{ t('admin.notificationWebhookEdit.typesLegend') }}</legend>
        <label v-for="type in types" :key="type.notificationTypeName" style="display: block">
          <input v-model="webhook.notificationTypeNames" type="checkbox" :value="type.notificationTypeName" />
          {{ type.notificationTypeName }}<span v-if="!type.isEnabled"> {{ t('admin.notificationWebhookEdit.typeOff') }}</span>
        </label>
        <p><small>{{ t('admin.notificationWebhookEdit.typesHint') }}</small></p>
      </fieldset>
      <p v-if="saveError" role="alert">{{ saveError }}</p>
      <button type="submit" class="btn-primary" :disabled="saving">{{ isEditMode ? t('common.save') : t('admin.notificationWebhookEdit.add') }}</button>
      <button type="button" @click="cancel">{{ t('common.cancel') }}</button>
    </form>
  </div>
</template>
