<script setup>
// D-124 Phase 4: Add/Edit moved off AccessGroups.vue's own inline
// form/editing/startCreate/startEdit/cancelEdit state onto this routed
// page, mirroring TargetEdit.vue's/RiskExceptionEdit.vue's create-vs-edit-
// by-route-param shape.
//
// No GET-by-id endpoint existed for Access Groups before this phase -- the
// old inline form worked off the already-loaded list row, never a fresh
// fetch. Since this page can be reached by a direct navigation or a page
// refresh (not just a click from the list page), and Access Groups is now
// paginated (D-124 Phase 3), a new GET /api/admin/access-groups/{accessGroupKey}
// (AccessGroupsController.GetByKey / AccessGroupRepository.GetByKeyAsync)
// was added alongside this page, mirroring TargetsController.GetByKey's
// identical reasoning -- Create/Update/Delete are otherwise unchanged.
import RecordPager from '../components/RecordPager.vue'
import { ref, computed, watch, onMounted } from 'vue'
import { useRouter } from 'vue-router'
import { useListStateStore } from '../stores/listState'
import { flash, savedMessage } from '../composables/useFlash'
import Combobox from '../components/Combobox.vue'
import TagInput from '../components/TagInput.vue'
import { useI18n } from 'vue-i18n'
import { formatDate } from '../utils/formatDate'
import { formatCount } from '../utils/formatCount'
import RecordLink from '../components/RecordLink.vue'
import RecordHistory from '../components/RecordHistory.vue'

const { t } = useI18n()

const props = defineProps({ accessGroupKey: { type: [String, Number], required: false, default: null } })
const router = useRouter()
const listState = useListStateStore()
const isEditMode = computed(() => props.accessGroupKey !== null && props.accessGroupKey !== undefined)

const loading = ref(true)
const saving = ref(false)
const loadError = ref(null)
const saveError = ref(null)

// UI review W4-2: "Found On Target" was a dropdown filled from GET /api/admin/targets, which answers with the first
// page (50) of about 2,380 targets, so most could never be chosen. It is a search (the same typeahead Target Edit
// uses for linking) over name or identifier, and shows the group's current target by the name the API sends.
const foundOnTarget = ref(null)
const sorTypes = ref([])

// D-129: Discovery Source defaults to 'Manual' for a brand-new row created
// via this Add form (confirmed directly) -- edit mode overwrites this
// whole object with the real fetched row below, so this default only ever
// takes effect on create.
const editing = ref({ groupName: '', groupIdentifier: '', groupScope: 'Domain', foundOnTargetKey: null, sorTypeKey: null, sorAddress: '', baseRiskScore: 0, description: '', discoverySource: 'Manual', tags: [] })
// D-425: what the group reaches and who is in it (its targets, tracked accounts and discovered AD accounts).
const relations = ref(null)
const relationsError = ref(null)

async function loadRelations() {
  try {
    const response = await fetch(`/api/admin/access-groups/${props.accessGroupKey}/relations`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    relations.value = await response.json()
  } catch (err) {
    relationsError.value = err.message
  }
}

// D-409: the tags in use (shared with Targets), suggested while typing one.
const tagsInUse = ref([])

onMounted(async () => {
  // D-349: a new access group starts at the default on Admin > Risk Score, Defaults.
  if (!isEditMode.value) {
    fetch('/api/risk-score/defaults').then(r => (r.ok ? r.json() : null)).then(data => {
      if (data && !isEditMode.value) editing.value.baseRiskScore = data.defaultAccessGroupRiskScore
    }).catch(() => {
      // Non-fatal -- the score just starts at 0.
    })
  }
  const referenceDataPromise = Promise.all([
    fetch('/api/admin/access-groups/sor-types').then(r => (r.ok ? r.json() : [])).then(data => { sorTypes.value = data }).catch(() => {
      // Non-fatal -- the SOR Type dropdown just won't have options if this fails.
    }),
    fetch('/api/admin/access-groups/tags').then(r => (r.ok ? r.json() : [])).then(data => { tagsInUse.value = data.map(tag => tag?.tagName).filter(Boolean) }).catch(() => {
      // Non-fatal -- no suggestions while typing a tag.
    })
  ])

  if (isEditMode.value) {
    loadRelations()
    try {
      const response = await fetch(`/api/admin/access-groups/${props.accessGroupKey}`)
      if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
      editing.value = await response.json()
      editing.value.tags = editing.value.tags ?? []
      if (editing.value.foundOnTargetKey) {
        foundOnTarget.value = { targetKey: editing.value.foundOnTargetKey, targetName: editing.value.foundOnTargetName ?? `#${editing.value.foundOnTargetKey}`, targetTypeDisplayName: null, identifiers: [] }
      }
    } catch (err) {
      loadError.value = err.message
    }
  }

  await referenceDataPromise
  loading.value = false
})

async function searchTargets(text) {
  const response = await fetch(`/api/admin/targets/search?q=${encodeURIComponent(text)}`)
  if (!response.ok) throw new Error(t('pages.accessGroupEdit.targetSearchFailed', { status: response.status }))
  return response.json()
}

function targetLabel(target) {
  return target.targetTypeDisplayName ? `${target.targetName} (${target.targetTypeDisplayName})` : target.targetName
}

// Choosing a target sets the key; typing again in the box clears the choice, which leaves no target.
watch(foundOnTarget, target => {
  if (editing.value) editing.value.foundOnTargetKey = target ? target.targetKey : null
})

async function save() {
  saveError.value = null
  saving.value = true
  try {
    const url = isEditMode.value ? `/api/admin/access-groups/${props.accessGroupKey}` : '/api/admin/access-groups'
    const response = await fetch(url, {
      method: isEditMode.value ? 'PUT' : 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(editing.value)
    })
    if (!response.ok) {
      // D-122: a duplicate (name, identifier, found-on target) comes back as
      // a 409 with a message -- show it rather than a bare status code.
      const problem = await response.json().catch(() => null)
      saveError.value = problem?.message ?? t('common.saveFailed', { status: response.status })
      return
    }
    flash(savedMessage(t, editing.value.groupName))
    router.push({ name: 'access-groups', query: listState.queryFor('access-groups') })
  } finally {
    saving.value = false
  }
}

function cancel() {
  router.push({ name: 'access-groups', query: listState.queryFor('access-groups') })
}
</script>

<template>
  <div>
    <h1>{{ isEditMode ? t('pages.accessGroupEdit.titleEdit') : t('pages.accessGroupEdit.titleNew') }}</h1>
    <RecordPager v-if="isEditMode" list="access-groups" route-name="access-group-edit" param="accessGroupKey" :record-key="accessGroupKey" />
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="loadError" role="alert">{{ loadError }}</p>

    <template v-else>
      <!-- D-387: found by AD discovery, and whether its OU still finds it. -->
      <p v-if="editing.adMissingSince" class="ad-missing" role="note">{{ t('pages.accessGroupEdit.adMissing', { date: formatDate(editing.adMissingSince), ou: editing.adScopeDistinguishedName ?? '—' }) }}</p>
      <p v-else-if="editing.adScopeDistinguishedName" class="hint">{{ t('pages.accessGroupEdit.adFound', { ou: editing.adScopeDistinguishedName }) }}</p>
    </template>
    <form v-if="!loading && !loadError" @submit.prevent="save">
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.accessGroupEdit.name') }}</span> <input v-model="editing.groupName" required /></label></p>
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.accessGroupEdit.identifier') }}</span> <input v-model="editing.groupIdentifier" required /></label></p>
      <p>
        <label class="field-label">
          <span class="field-label-text">{{ t('pages.accessGroupEdit.scope') }}</span>
          <select v-model="editing.groupScope">
            <option value="Domain">{{ t('pages.accessGroupEdit.domain') }}</option>
            <option value="Local">{{ t('pages.accessGroupEdit.local') }}</option>
          </select>
        </label>
      </p>
      <p v-if="editing.groupScope === 'Local'">
        <span class="field-label">
          <span class="field-label-text">{{ t('pages.accessGroupEdit.foundOnTarget') }}</span>
          <Combobox
            v-model="foundOnTarget"
            :label="t('pages.accessGroupEdit.foundOnTargetLabel')"
            :search="searchTargets"
            :item-key="target => target.targetKey"
            :item-label="targetLabel"
            :placeholder="t('pages.accessGroupEdit.foundOnTargetPlaceholder')"
          >
            <template #option="{ item: target }">
              <strong>{{ target.targetName }}</strong> <span>({{ target.targetTypeDisplayName }})</span>
              <br v-if="target.identifiers?.length" />
              <small>{{ (target.identifiers ?? []).map(i => `${i.identifierType}: ${i.identifierValue}`).join(', ') }}</small>
            </template>
          </Combobox>
          <small>{{ t('pages.accessGroupEdit.foundOnTargetHint') }}</small>
        </span>
      </p>
      <p>
        <label class="field-label">
          <span class="field-label-text">{{ t('pages.accessGroupEdit.sorType') }}</span>
          <select v-model="editing.sorTypeKey">
            <option :value="null">{{ t('common.none') }}</option>
            <option v-for="type in sorTypes" :key="type.sorTypeKey" :value="type.sorTypeKey">{{ type.sorTypeName }}</option>
          </select>
        </label>
      </p>
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.accessGroupEdit.sorAddress') }}</span> <input v-model="editing.sorAddress" :placeholder="t('pages.accessGroupEdit.sorAddressPlaceholder')" /></label></p>
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.accessGroupEdit.baseRiskScore') }}</span> <input v-model.number="editing.baseRiskScore" type="number" min="0" max="1000" required /></label></p>
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.accessGroupEdit.description') }}</span> <input v-model="editing.description" /></label></p>
      <TagInput v-model="editing.tags" :suggestions="tagsInUse" :label="t('pages.accessGroupEdit.tags')" />
      <p><label class="field-label"><span class="field-label-text">{{ t('pages.accessGroupEdit.discoverySource') }}</span> <input v-model="editing.discoverySource" :placeholder="t('pages.accessGroupEdit.discoverySourcePlaceholder')" /></label></p>
      <p v-if="saveError" role="alert">{{ saveError }}</p>
      <button type="submit" class="btn-primary" :disabled="saving">{{ t('common.save') }}</button>
      <button type="button" @click="cancel">{{ t('common.cancel') }}</button>
    </form>

    <template v-if="isEditMode">
      <p v-if="relationsError" role="alert">{{ t('pages.accessGroupEdit.relationsFailed', { error: relationsError }) }}</p>
      <template v-else-if="relations">
        <section>
          <h3>{{ t('pages.accessGroupEdit.targetsHeading', { count: formatCount(relations.targetTotal) }) }}</h3>
          <p v-if="relations.targetTotal === 0">{{ t('pages.accessGroupEdit.noTargets') }}</p>
          <ul v-else>
            <li v-for="target in relations.targets" :key="target.targetKey">
              <RecordLink kind="target" :record-key="target.targetKey" :label="target.targetName" /><template v-if="target.targetTypeName"> ({{ target.targetTypeName }})</template>
            </li>
          </ul>
          <p v-if="relations.targetTotal > relations.targets.length">{{ t('pages.accessGroupEdit.showingFirst', { shown: formatCount(relations.targets.length), count: formatCount(relations.targetTotal) }) }}</p>
        </section>
        <section>
          <h3>{{ t('pages.accessGroupEdit.accountsHeading', { count: formatCount(relations.accountTotal) }) }}</h3>
          <p v-if="relations.accountTotal === 0">{{ t('pages.accessGroupEdit.noAccounts') }}</p>
          <table v-else>
            <thead>
              <tr><th>{{ t('pages.accessGroupEdit.colAccount') }}</th><th>{{ t('pages.accessGroupEdit.colAddress') }}</th><th>{{ t('pages.accessGroupEdit.colSafe') }}</th></tr>
            </thead>
            <tbody>
              <tr v-for="account in relations.accounts" :key="account.accountKey">
                <td><RecordLink kind="account" :record-key="account.accountKey" :label="account.userName || account.accountName" /></td>
                <td>{{ account.address }}</td>
                <td><RecordLink kind="safe" :record-key="account.safeKey" :label="account.safeName ?? ''" /></td>
              </tr>
            </tbody>
          </table>
          <p v-if="relations.accountTotal > relations.accounts.length">{{ t('pages.accessGroupEdit.showingFirst', { shown: formatCount(relations.accounts.length), count: formatCount(relations.accountTotal) }) }}</p>
        </section>
        <section>
          <h3>{{ t('pages.accessGroupEdit.discoveredHeading', { count: formatCount(relations.discoveredAccountTotal) }) }}</h3>
          <p>{{ t('pages.accessGroupEdit.discoveredIntro') }}</p>
          <p v-if="relations.discoveredAccountTotal === 0">{{ t('pages.accessGroupEdit.noDiscovered') }}</p>
          <ul v-else>
            <li v-for="account in relations.discoveredAccounts" :key="account.discoveredAccountKey">
              <RecordLink v-if="account.resolvedAccountKey" kind="account" :record-key="account.resolvedAccountKey" :label="`${account.domainName}\\${account.samAccountName}`" />
              <template v-else>{{ `${account.domainName}\\${account.samAccountName}` }}</template>
              <template v-if="account.displayName"> ({{ account.displayName }})</template>
            </li>
          </ul>
          <p v-if="relations.discoveredAccountTotal > relations.discoveredAccounts.length">{{ t('pages.accessGroupEdit.showingFirst', { shown: formatCount(relations.discoveredAccounts.length), count: formatCount(relations.discoveredAccountTotal) }) }}</p>
        </section>
      </template>
      <RecordHistory kind="access-group" :record-key="accessGroupKey" />
    </template>
  </div>
</template>
