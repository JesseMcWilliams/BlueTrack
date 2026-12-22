<script setup>
// D-124 Phase 4: Add/Edit moved off Targets.vue's own inline
// form/editing/startCreate/startEdit/cancelEdit state onto this routed
// page, mirroring RiskExceptionEdit.vue's create-vs-edit-by-route-param
// shape (isEditMode from the route param; loading/saving/error refs; save()
// POSTs or PUTs then navigates away). Targets.vue's nested Identifiers
// collection (add/remove rows, replace-all-on-save) moves here unchanged.
//
// No GET-by-id endpoint existed for Targets before this phase -- the old
// inline form worked off the already-loaded list row, never a fresh fetch.
// Since this page can be reached by a direct navigation or a page refresh
// (not just a click from the list page), and Targets is now paginated
// (D-124 Phase 3 -- 2,380 real rows), the list endpoint alone can't be
// trusted to include any one specific row. A new
// GET /api/admin/targets/{targetKey} (TargetsController.GetByKey /
// TargetRepository.GetByKeyAsync) was added alongside this page, mirroring
// RiskExceptionsController.GetByKey's existing shape -- Create/Update/
// Delete are otherwise completely unchanged.
//
// D-229: a linked target shows the target it's linked to; a primary lists
// its linked targets. Unlink (POST /api/admin/targets/{key}/unlink, asked
// first) is offered on both; a pair is never linked again automatically.
//
// D-407: the target's accounts (web.account_target_map: from the account's address, an import or a feed), the first
// ACCOUNTS_SHOWN of them, with a link to all of them on Accounts (?target=), as a Safe's page does (D-308).
import RecordPager from '../components/RecordPager.vue'
import { ref, computed, onMounted } from 'vue'
import RecordLink from '../components/RecordLink.vue'
import RecordHistory from '../components/RecordHistory.vue'
import { useRouter } from 'vue-router'
import { useListStateStore } from '../stores/listState'
import { flash, savedMessage } from '../composables/useFlash'
import { useI18n } from 'vue-i18n'
import Combobox from '../components/Combobox.vue'
import TagInput from '../components/TagInput.vue'
import { confirmDelete } from '../composables/useConfirmDialog'
import { formatShortDate } from '../utils/formatLocale'
import { byLabel } from '../utils/sortOptions'
import { formatCount } from '../utils/formatCount'

const { t } = useI18n()

const props = defineProps({ targetKey: { type: [String, Number], required: false, default: null } })
const router = useRouter()
const listState = useListStateStore()
const isEditMode = computed(() => props.targetKey !== null && props.targetKey !== undefined)

const loading = ref(true)
const saving = ref(false)
const loadError = ref(null)
const saveError = ref(null)

const applications = ref([])
const identifierTypes = ref([])
const targetTypes = ref([])
// The API returns identifier types by MatchPriority (the first is the default for a new row);
// the drop-down lists them alphabetically because the priority isn't shown.
const sortedIdentifierTypes = computed(() => byLabel(identifierTypes.value, type => type.identifierType))

// D-129: Discovery Source defaults to 'Manual' for a brand-new row created
// via this Add form (confirmed directly) -- edit mode overwrites this
// whole object with the real fetched row below, so this default only ever
// takes effect on create.
const editing = ref({ targetTypeKey: null, targetName: '', riskScore: 0, description: '', discoverySource: 'Manual', domainName: '', tags: [], identifiers: [] })
// D-409: the tags in use (shared with Access Groups), suggested while typing one.
const tagsInUse = ref([])

// D-408: what the domain is when none is typed: after the first dot of the first FQDN identifier (as the API reads it).
const derivedDomain = computed(() => {
  const fqdns = editing.value.identifiers
    .filter(i => i.identifierType === 'FQDN' && (i.identifierValue ?? '').includes('.'))
    .map(i => i.identifierValue.trim())
    .sort()
  return fqdns.length ? fqdns[0].slice(fqdns[0].indexOf('.') + 1).toLowerCase() : ''
})
const links = ref({ linkedToTargetKey: null, linkedToTargetName: null, linkedTargets: [] })
const unlinkError = ref(null)
const linkChoice = ref(null)
const linkError = ref(null)

const ACCOUNTS_SHOWN = 50
const accounts = ref([])
const accountCount = ref(0)
const accountsError = ref(null)

function addIdentifierRow() {
  editing.value.identifiers.push({ identifierType: identifierTypes.value[0]?.identifierType ?? '', identifierValue: '' })
}
function removeIdentifierRow(index) {
  editing.value.identifiers.splice(index, 1)
}

onMounted(async () => {
  // D-349: a new target starts at the default on Admin > Risk Score, Defaults.
  if (!isEditMode.value) {
    fetch('/api/risk-score/defaults').then(r => (r.ok ? r.json() : null)).then(data => {
      if (data && !isEditMode.value) editing.value.riskScore = data.defaultTargetRiskScore
    }).catch(() => {
      // Non-fatal -- the score just starts at 0.
    })
  }
  const referenceDataPromise = Promise.all([
    fetch('/api/applications').then(r => (r.ok ? r.json() : [])).then(data => { applications.value = data }).catch(() => {
      // Non-fatal -- the Application dropdown just won't have options if this fails.
    }),
    fetch('/api/admin/targets/identifier-types').then(r => (r.ok ? r.json() : [])).then(data => { identifierTypes.value = data }).catch(() => {
      // Non-fatal -- the Identifier Type dropdown just won't have options if this fails.
    }),
    fetch('/api/admin/targets/target-types').then(r => (r.ok ? r.json() : [])).then(data => { targetTypes.value = data }).catch(() => {
      // Non-fatal -- the Type dropdown just won't have options if this fails.
    }),
    fetch('/api/admin/targets/tags').then(r => (r.ok ? r.json() : [])).then(data => { tagsInUse.value = data.map(tag => tag?.tagName).filter(Boolean) }).catch(() => {
      // Non-fatal -- no suggestions while typing a tag.
    })
  ])

  if (isEditMode.value) {
    try {
      await loadTarget()
    } catch (err) {
      loadError.value = err.message
    }
  }

  await referenceDataPromise
  if (!isEditMode.value) {
    editing.value.targetTypeKey = targetTypes.value[0]?.targetTypeKey ?? null
  }
  loading.value = false
})

async function fetchTarget(key) {
  const response = await fetch(`/api/admin/targets/${key}`)
  if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
  return response.json()
}

async function loadTarget() {
  const target = await fetchTarget(props.targetKey)
  const { linkedToTargetKey, linkedToTargetName, linkedTargets, ...fields } = target
  delete fields.accountCount   // D-407: shown, not saved
  delete fields.domain         // D-408: shown (the placeholder); domainName is what is saved
  fields.domainName = fields.domainName ?? ''
  fields.tags = fields.tags ?? []
  editing.value = { ...fields, identifiers: target.identifiers.map(i => ({ ...i })) }
  links.value = { linkedToTargetKey, linkedToTargetName, linkedTargets: linkedTargets ?? [] }
  await loadAccounts()
}

// D-407: the Accounts list's own query, filtered by this target. Non-fatal: the form still works without it.
async function loadAccounts() {
  accountsError.value = null
  try {
    const params = new URLSearchParams({ target: String(props.targetKey), sort: 'userName:asc', page: '1', pageSize: String(ACCOUNTS_SHOWN) })
    const response = await fetch(`/api/account-progress?${params.toString()}`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    accountCount.value = Number(response.headers.get('X-Filtered-Count') ?? 0)
    accounts.value = await response.json()
  } catch (err) {
    accountsError.value = t('pages.targetEdit.accountsFailed', { error: err.message })
  }
}

// D-245: the typeahead lists primaries only (linked targets are left out of it); this target is dropped from it here.
async function searchTargets(text) {
  const response = await fetch(`/api/admin/targets/search?q=${encodeURIComponent(text)}`)
  if (!response.ok) throw new Error(t('pages.targetEdit.searchFailed', { status: response.status }))
  return (await response.json()).filter(target => String(target.targetKey) !== String(props.targetKey))
}

function targetLabel(target) {
  return `${target.targetName} (${target.targetTypeDisplayName})`
}

async function linkToChosen() {
  linkError.value = null
  const chosen = linkChoice.value
  if (!chosen) return
  const confirmed = await confirmDelete({
    title: t('pages.targetEdit.linkTitle'),
    details: [t('pages.targetEdit.linkDetail', { name: editing.value.targetName, primary: chosen.targetName })],
    warning: t('pages.targetEdit.linkWarning')
  }, t('pages.targetEdit.linkConfirm'))
  if (!confirmed) return
  const response = await fetch(`/api/admin/targets/${props.targetKey}/link`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ primaryTargetKey: chosen.targetKey })
  })
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    linkError.value = problem?.detail ?? t('pages.targetEdit.linkFailed', { status: response.status })
    return
  }
  linkChoice.value = null
  const target = await fetchTarget(props.targetKey)
  links.value = { linkedToTargetKey: target.linkedToTargetKey, linkedToTargetName: target.linkedToTargetName, linkedTargets: target.linkedTargets ?? [] }
}

async function unlink(linkedKey, linkedName, primaryName) {
  unlinkError.value = null
  const confirmed = await confirmDelete({
    title: t('pages.targetEdit.unlinkTitle'),
    details: [t('pages.targetEdit.unlinkDetail', { name: linkedName, primary: primaryName })],
    warning: t('pages.targetEdit.unlinkWarning')
  }, t('pages.targetEdit.unlink'))
  if (!confirmed) return
  const response = await fetch(`/api/admin/targets/${linkedKey}/unlink`, { method: 'POST' })
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    unlinkError.value = problem?.detail ?? t('pages.targetEdit.unlinkFailed', { status: response.status })
    return
  }
  const target = await fetchTarget(props.targetKey)
  links.value = { linkedToTargetKey: target.linkedToTargetKey, linkedToTargetName: target.linkedToTargetName, linkedTargets: target.linkedTargets ?? [] }
}

async function save() {
  saveError.value = null
  saving.value = true
  try {
    const url = isEditMode.value ? `/api/admin/targets/${props.targetKey}` : '/api/admin/targets'
    const response = await fetch(url, {
      method: isEditMode.value ? 'PUT' : 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(editing.value)
    })
    if (!response.ok) {
      const problem = await response.json().catch(() => null)
      saveError.value = problem?.detail ?? t('common.saveFailed', { status: response.status })
      return
    }
    flash(savedMessage(t, editing.value.targetName))
    router.push({ name: 'targets', query: listState.queryFor('targets') })
  } finally {
    saving.value = false
  }
}

function cancel() {
  router.push({ name: 'targets', query: listState.queryFor('targets') })
}
</script>

<template>
  <div>
    <h1>{{ isEditMode ? t('pages.targetEdit.titleEdit') : t('pages.targetEdit.titleNew') }}</h1>
    <RecordPager v-if="isEditMode" list="targets" route-name="target-edit" param="targetKey" :record-key="targetKey" />
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="loadError" role="alert">{{ loadError }}</p>

    <form v-else @submit.prevent="save">
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.targetEdit.name') }}</span> <input v-model="editing.targetName" required /></label></p>
      <p>
        <label class="field-label">
          <span class="field-label-text">{{ t('pages.targetEdit.type') }}</span>
          <select v-model="editing.targetTypeKey">
            <option v-for="type in targetTypes" :key="type.targetTypeKey" :value="type.targetTypeKey">{{ type.displayName }}</option>
          </select>
        </label>
      </p>
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.targetEdit.riskScore') }}</span> <input v-model.number="editing.riskScore" type="number" min="0" max="1000" required /></label></p>
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.targetEdit.description') }}</span> <input v-model="editing.description" /></label></p>
      <!-- D-408: blank reads the domain from the FQDN identifier, shown as the placeholder. -->
      <p>
        <label class="field-label"><span class="field-label-text">{{ t('pages.targetEdit.domain') }}</span>
          <input v-model="editing.domainName" :placeholder="derivedDomain" maxlength="255" aria-describedby="target-domain-hint" /></label>
        <small id="target-domain-hint">{{ t('pages.targetEdit.domainHint') }}</small>
      </p>
      <TagInput v-model="editing.tags" :suggestions="tagsInUse" :label="t('pages.targetEdit.tags')" />
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.targetEdit.discoverySource') }}</span> <input v-model="editing.discoverySource" :placeholder="t('pages.targetEdit.discoverySourcePlaceholder')" /></label></p>

      <h3>{{ t('pages.targetEdit.identifiers') }}</h3>
      <div v-for="(identifier, index) in editing.identifiers" :key="index" class="filter-row">
        <label class="field-label">
          <span class="field-label-text">{{ t('pages.targetEdit.type') }}</span>
          <select v-model="identifier.identifierType">
            <option v-for="type in sortedIdentifierTypes" :key="type.identifierType" :value="type.identifierType">{{ type.identifierType }}</option>
          </select>
        </label>
        <label class="field-label"><span class="field-label-text">{{ t('pages.targetEdit.value') }}</span> <input v-model="identifier.identifierValue" required /></label>
        <button type="button" @click="removeIdentifierRow(index)">{{ t('common.remove') }}</button>
      </div>
      <p><button type="button" @click="addIdentifierRow">{{ t('pages.targetEdit.addIdentifier') }}</button></p>

      <p v-if="saveError" role="alert">{{ saveError }}</p>
      <button type="submit" class="btn-primary" :disabled="saving">{{ t('common.save') }}</button>
      <button type="button" @click="cancel">{{ t('common.cancel') }}</button>
    </form>

    <template v-if="isEditMode && !loading && !loadError">
      <p v-if="unlinkError" role="alert">{{ unlinkError }}</p>
      <section v-if="!links.linkedToTargetKey && !links.linkedTargets.length">
        <h3>{{ t('pages.targetEdit.linkHeading') }}</h3>
        <p>{{ t('pages.targetEdit.linkIntro') }}</p>
        <Combobox
          v-model="linkChoice"
          :label="t('pages.targetEdit.linkLabel')"
          :search="searchTargets"
          :item-key="target => target.targetKey"
          :item-label="targetLabel"
          :placeholder="t('pages.targetEdit.linkPlaceholder')"
        >
          <template #option="{ item: target }">
            <strong>{{ target.targetName }}</strong> <span>({{ target.targetTypeDisplayName }})</span>
            <br v-if="target.identifiers.length" />
            <small>{{ target.identifiers.map(i => `${i.identifierType}: ${i.identifierValue}`).join(', ') }}</small>
          </template>
        </Combobox>
        <p v-if="linkError" role="alert">{{ linkError }}</p>
        <p><button type="button" :disabled="!linkChoice" @click="linkToChosen">{{ t('pages.targetEdit.linkButton') }}</button></p>
      </section>
      <section v-if="links.linkedToTargetKey">
        <h3>{{ t('pages.targetEdit.linkedToHeading') }}</h3>
        <p>
          {{ t('pages.targetEdit.linkedToIntro') }}
          <router-link :to="{ name: 'target-edit', params: { targetKey: links.linkedToTargetKey } }">{{ links.linkedToTargetName }}</router-link>
        </p>
        <p><button type="button" @click="unlink(props.targetKey, editing.targetName, links.linkedToTargetName)">{{ t('pages.targetEdit.unlink') }}</button></p>
      </section>
      <section>
        <h3>{{ t('pages.targetEdit.accountsHeading') }}</h3>
        <p v-if="accountsError" role="alert">{{ accountsError }}</p>
        <template v-else>
          <p>{{ t(links.linkedTargets.length ? 'pages.targetEdit.accountsIntroLinked' : 'pages.targetEdit.accountsIntro') }}</p>
          <p v-if="accounts.length === 0">{{ t('pages.targetEdit.noAccounts') }}</p>
          <template v-else>
            <table>
              <thead>
                <tr>
                  <th>{{ t('pages.targetEdit.colUsername') }}</th><th>{{ t('pages.targetEdit.colAddress') }}</th><th>{{ t('pages.targetEdit.colSafe') }}</th>
                  <th>{{ t('pages.targetEdit.colStage') }}</th><th>{{ t('pages.targetEdit.colStatus') }}</th>
                </tr>
              </thead>
              <tbody>
                <tr v-for="account in accounts" :key="account.accountKey">
                  <td><router-link :to="{ name: 'account-progress-detail', params: { accountKey: account.accountKey } }">{{ account.userName || account.accountName }}</router-link></td>
                  <td>{{ account.address }}</td>
                  <td><RecordLink kind="safe" :record-key="account.safeKey" :label="account.safeName" /></td>
                  <td>{{ account.stageName }}</td>
                  <td>{{ account.statusName }}</td>
                </tr>
              </tbody>
            </table>
            <p>
              <template v-if="accountCount > accounts.length">{{ t('pages.targetEdit.accountsShowingFirst', { shown: formatCount(accounts.length), count: formatCount(accountCount) }) + ' ' }}</template>
              <router-link :to="{ name: 'account-progress-list', query: { target: String(props.targetKey) } }">{{ t('pages.targetEdit.accountsShowAll') }}</router-link>
            </p>
          </template>
        </template>
      </section>
      <section v-if="links.linkedTargets.length">
        <h3>{{ t('pages.targetEdit.linkedTargetsHeading') }}</h3>
        <p>{{ t('pages.targetEdit.linkedTargetsIntro') }}</p>
        <table>
          <thead>
            <tr><th>{{ t('pages.targetEdit.colName') }}</th><th>{{ t('pages.targetEdit.colType') }}</th><th>{{ t('pages.targetEdit.colSource') }}</th><th>{{ t('pages.targetEdit.colLinked') }}</th><th></th></tr>
          </thead>
          <tbody>
            <tr v-for="linked in links.linkedTargets" :key="linked.targetKey">
              <td><router-link :to="{ name: 'target-edit', params: { targetKey: linked.targetKey } }">{{ linked.targetName }}</router-link></td>
              <td>{{ linked.targetTypeDisplayName }}</td>
              <td>{{ linked.discoverySource }}</td>
              <td>{{ formatShortDate(linked.linkedDate) }}</td>
              <td>
                <button type="button" :aria-label="t('pages.targetEdit.unlinkRow', { name: linked.targetName })"
                        @click="unlink(linked.targetKey, linked.targetName, editing.targetName)">{{ t('pages.targetEdit.unlink') }}</button>
              </td>
            </tr>
          </tbody>
        </table>
      </section>
      <RecordHistory kind="target" :record-key="targetKey" />
    </template>
  </div>
</template>
