<script setup>
// D-243: New API Key. The key is in the response to the create and nowhere
// else (only its hash is stored), so this page shows it once and asks the
// admin to copy it before leaving.
import { ref, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import ApiKeyReveal from '../../components/ApiKeyReveal.vue'
import ApiKeyPermissions from '../../components/ApiKeyPermissions.vue'

const { t } = useI18n()
const router = useRouter()

const loading = ref(true)
const saving = ref(false)
const loadError = ref(null)
const saveError = ref(null)
const options = ref({ roles: [], permissions: [], defaultLifetimeDays: 90, maxLifetimeDays: 365, maxRateLimitPerMinute: 100000 })
const form = ref({ displayName: '', appRoleKey: null, lifetimeDays: 90, ownerEmail: '', rateLimitPerMinute: null, permissions: [] })
const created = ref(null)

// D-428: a new key starts read-only: its role's view permissions.
function defaultPermissions(appRoleKey) {
  const names = new Set(options.value.roles.find(r => r.appRoleKey === appRoleKey)?.permissionNames ?? [])
  return (options.value.permissions ?? []).filter(p => p.defaultForNewKey && names.has(p.permissionName)).map(p => p.permissionName)
}

function roleChanged() {
  form.value.permissions = defaultPermissions(form.value.appRoleKey)
}

onMounted(async () => {
  try {
    const response = await fetch('/api/admin/api-keys/options')
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    options.value = await response.json()
    form.value.lifetimeDays = options.value.defaultLifetimeDays
    // D-428: start on the first role that can give a key something.
    form.value.appRoleKey = (options.value.roles.find(r => r.permissionNames?.length) ?? options.value.roles[0])?.appRoleKey ?? null
    form.value.permissions = defaultPermissions(form.value.appRoleKey)
  } catch (err) {
    loadError.value = err.message
  } finally {
    loading.value = false
  }
})

async function create() {
  saveError.value = null
  if (form.value.permissions.length === 0) return   // the permissions list says to choose one (D-428)
  saving.value = true
  try {
    const response = await fetch('/api/admin/api-keys', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ ...form.value, ownerEmail: form.value.ownerEmail || null, rateLimitPerMinute: form.value.rateLimitPerMinute === '' ? null : form.value.rateLimitPerMinute })
    })
    if (!response.ok) {
      const problem = await response.json().catch(() => null)
      saveError.value = problem?.error ?? problem?.detail ?? t('common.saveFailed', { status: response.status })
      return
    }
    created.value = await response.json()
  } finally {
    saving.value = false
  }
}

function backToList() {
  router.push({ name: 'admin-api-keys' })
}
</script>

<template>
  <div>
    <h2>{{ t('admin.apiKeyCreate.title') }}</h2>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="loadError" role="alert">{{ loadError }}</p>

    <ApiKeyReveal v-else-if="created" :api-key="created.apiKey" :expires-at="created.expiresAt" :heading="t('admin.apiKeyCreate.createdHeading')" @done="backToList" />

    <form v-else @submit.prevent="create">
      <p>
        <label class="field-label"><span class="field-label-text">{{ t('admin.apiKeyCreate.nameLabel') }}</span> <input v-model="form.displayName" maxlength="100" required /></label>
        <small>{{ t('admin.apiKeyCreate.nameHint') }}</small>
      </p>
      <p>
        <label class="field-label"><span class="field-label-text">{{ t('admin.apiKeyCreate.roleLabel') }}</span>
          <select v-model="form.appRoleKey" required @change="roleChanged">
            <option v-for="role in options.roles" :key="role.appRoleKey" :value="role.appRoleKey">{{ role.roleName }}</option>
          </select>
        </label>
        <small>{{ t('admin.apiKeyCreate.roleHint') }}</small>
      </p>
      <ApiKeyPermissions v-model="form.permissions" :roles="options.roles" :permissions="options.permissions ?? []" :app-role-key="form.appRoleKey" />
      <p>
        <label class="field-label"><span class="field-label-text">{{ t('admin.apiKeyCreate.lifetimeLabel') }}</span> <input v-model.number="form.lifetimeDays" type="number" min="1" :max="options.maxLifetimeDays" required /></label>
        <small>{{ t('admin.apiKeyCreate.lifetimeHint', { max: options.maxLifetimeDays }) }}</small>
      </p>
      <p>
        <label class="field-label"><span class="field-label-text">{{ t('admin.apiKeyCreate.ownerLabel') }}</span> <input v-model="form.ownerEmail" type="email" maxlength="320" /></label>
        <small>{{ t('admin.apiKeyCreate.ownerHint') }}</small>
      </p>
      <p>
        <label class="field-label"><span class="field-label-text">{{ t('admin.apiKeyCreate.rateLimitLabel') }}</span> <input v-model.number="form.rateLimitPerMinute" type="number" min="1" :max="options.maxRateLimitPerMinute" /></label>
        <small>{{ t('admin.apiKeyCreate.rateLimitHint') }}</small>
      </p>
      <p v-if="saveError" role="alert">{{ saveError }}</p>
      <button type="submit" class="btn-primary" :disabled="saving">{{ t('admin.apiKeyCreate.createButton') }}</button>
      <button type="button" @click="backToList">{{ t('common.cancel') }}</button>
    </form>
  </div>
</template>
