<script setup>
// D-438: the dashboard's filters: Applications, business units and Safes (several of each, MultiPicker) and owner
// text. v-model is the scope ({ application: [keys], businessUnit: [names], safe: [keys], owner }, utils/scopeFilter);
// the page puts it in its address, sends it to the API and passes it on in its links. The choices come from
// GET /api/reports/scope-filter-options (which also names the Safes a link chose); Safes are searched in
// GET /api/safe-list, since there may be thousands.
import { ref, watch, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import MultiPicker from './MultiPicker.vue'
import { emptyScope, isScopeEmpty } from '../utils/scopeFilter'

const { t } = useI18n()
const model = defineModel({ type: Object, required: true })
// The Accounts list (More filters): no owner box and no "Filtered" line, since the list has its own.
const props = defineProps({ accountsOnly: { type: Boolean, default: false } })

const applications = ref([])
const businessUnits = ref([])
const chosenApplications = ref([])
const chosenUnits = ref([])
const chosenSafes = ref([])
const owner = ref(model.value.owner ?? '')
const error = ref(null)

const applicationLabel = a => (a.applicationCode && a.applicationCode !== a.applicationName ? `${a.applicationName} (${a.applicationCode})` : a.applicationName)

function contains(text, value) {
  return String(value ?? '').toLowerCase().includes(text.trim().toLowerCase())
}

async function searchApplications(text) {
  return applications.value.filter(a => contains(text, a.applicationName) || contains(text, a.applicationCode)).slice(0, 50)
}

async function searchUnits(text) {
  return businessUnits.value.filter(u => contains(text, u)).slice(0, 50).map(name => ({ name }))
}

async function searchSafes(text) {
  const params = new URLSearchParams({ search: text.trim(), pageSize: '20', sort: 'safeName:asc' })
  const response = await fetch(`/api/safe-list?${params.toString()}`)
  if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
  return (await response.json()).map(s => ({ safeKey: s.safeKey, safeName: s.safeName }))
}

// The chips for what the scope holds (a link's keys get their names from the options).
function showScope(scope, safeNames = new Map(chosenSafes.value.map(s => [s.safeKey, s.safeName]))) {
  chosenApplications.value = scope.application.map(key => applications.value.find(a => a.applicationKey === key) ?? { applicationKey: key, applicationName: `#${key}` })
  chosenUnits.value = scope.businessUnit.map(name => ({ name }))
  chosenSafes.value = scope.safe.map(key => ({ safeKey: key, safeName: safeNames.get(key) ?? `#${key}` }))
  owner.value = scope.owner ?? ''
}

async function loadOptions() {
  try {
    const params = new URLSearchParams()
    model.value.safe.forEach(key => params.append('safe', String(key)))
    const response = await fetch(`/api/reports/scope-filter-options?${params.toString()}`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    const options = await response.json()
    applications.value = options.applications ?? []
    businessUnits.value = options.businessUnits ?? []
    showScope(model.value, new Map((options.safes ?? []).map(s => [s.safeKey, s.safeName])))
  } catch (err) {
    error.value = t('common.scopeFilters.loadFailed', { error: err.message })
    showScope(model.value)
  }
}

function publish() {
  model.value = {
    application: chosenApplications.value.map(a => a.applicationKey),
    businessUnit: chosenUnits.value.map(u => u.name),
    safe: chosenSafes.value.map(s => s.safeKey),
    owner: owner.value.trim()
  }
}

function clearAll() {
  showScope(emptyScope())
  model.value = emptyScope()
}

// The page's own Back / a new link: show what the address now says.
watch(model, scope => {
  const same = scope.application.join() === chosenApplications.value.map(a => a.applicationKey).join()
    && scope.businessUnit.join('\u0000') === chosenUnits.value.map(u => u.name).join('\u0000')
    && scope.safe.join() === chosenSafes.value.map(s => s.safeKey).join()
    && (scope.owner ?? '') === owner.value.trim()
  if (!same) showScope(scope)
})

onMounted(loadOptions)
</script>

<template>
  <section class="scope-filters" :aria-label="t('common.scopeFilters.heading')">
    <p v-if="error" class="status-bad">{{ error }}</p>
    <div class="scope-filters-row">
      <MultiPicker :model-value="chosenApplications" :label="t('common.scopeFilters.application')" :add-label="t('common.scopeFilters.addApplication')"
                   :search="searchApplications" :item-key="a => a.applicationKey" :item-label="applicationLabel" @update:model-value="v => { chosenApplications = v; publish() }" />
      <MultiPicker :model-value="chosenUnits" :label="t('common.scopeFilters.businessUnit')" :add-label="t('common.scopeFilters.addBusinessUnit')"
                   :search="searchUnits" :item-key="u => u.name.toLowerCase()" :item-label="u => u.name" @update:model-value="v => { chosenUnits = v; publish() }" />
      <MultiPicker :model-value="chosenSafes" :label="t('common.scopeFilters.safe')" :add-label="t('common.scopeFilters.addSafe')" :min-length="2"
                   :search="searchSafes" :item-key="s => s.safeKey" :item-label="s => s.safeName" @update:model-value="v => { chosenSafes = v; publish() }" />
      <label v-if="!props.accountsOnly" class="field-label">
        <span class="field-label-text">{{ t('common.scopeFilters.owner') }}</span>
        <input v-model="owner" type="text" maxlength="300" @change="publish" />
      </label>
    </div>
    <p v-if="!props.accountsOnly && !isScopeEmpty(model)" role="status">
      {{ t('common.scopeFilters.active') }}
      <button type="button" class="btn-link" @click="clearAll">{{ t('common.scopeFilters.clear') }}</button>
    </p>
  </section>
</template>

<style scoped>
.scope-filters-row { display: flex; flex-wrap: wrap; gap: var(--space-3, 1rem); align-items: flex-start; }
</style>
