<script setup>
// D-317: AD Account Discovery as a data source on Admin > Data Sources: which LDAP domains it reads (set on
// Credentials & LDAP), when it runs, Run now, and its recent runs. While a run is going, it checks back every few
// seconds.
// D-385: the OUs it searches for users (Include) or leaves out of those searches (Exclude), per domain, each with a
// base risk score and an optional class; the OU is checked against the directory on save, or with Check.
// D-386: an Include OU finds users, computers (each becomes a Target) or both; the runs show the computers found.
// D-387: or groups (each security group becomes an Access Group); the runs show the groups found and those missing.
import { ref, computed, onMounted, onBeforeUnmount, nextTick } from 'vue'
import { useI18n } from 'vue-i18n'
import { formatRunTime } from './dataFeedFormat'
import { formatCount } from '../../utils/formatCount'
import { problemMessage } from '../../utils/problemText'
import { confirmDelete } from '../../composables/useConfirmDialog'

const { t } = useI18n()

const POLL_MS = 3000
const status = ref(null)
const runTime = ref('')
const error = ref(null)
const notice = ref(null)
const saving = ref(false)
let pollTimer = null

async function load() {
  try {
    const response = await fetch('/api/admin/ad-discovery')
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    status.value = await response.json()
    if (!runTime.value) runTime.value = status.value.runTime
  } catch (err) {
    error.value = err.message
  }
  clearTimeout(pollTimer)
  if (status.value?.isRunning) pollTimer = setTimeout(load, POLL_MS)
}

// D-324: the domains discovery reads (enabled, and used as a data source); each can be turned on or off here.
const readCount = computed(() => status.value?.domains.filter(d => d.isEnabled && d.useAsDataSource).length ?? 0)

async function setDataSource(domain, useAsDataSource) {
  error.value = null
  notice.value = null
  const response = await fetch(`/api/admin/ad-discovery/domains/${domain.ldapConfigKey}`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ useAsDataSource })
  })
  if (!response.ok) {
    error.value = await problemMessage(response, t('common.requestFailed', { status: response.status }))
    return
  }
  await load()
}

async function saveRunTime() {
  saving.value = true
  error.value = null
  notice.value = null
  try {
    const response = await fetch('/api/admin/ad-discovery/settings', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ runTime: runTime.value })
    })
    if (!response.ok) throw new Error(await problemMessage(response, t('common.requestFailed', { status: response.status })))
    notice.value = t('admin.adDiscovery.saved')
    await load()
  } catch (err) {
    error.value = err.message
  } finally {
    saving.value = false
  }
}

async function runNow() {
  error.value = null
  notice.value = null
  const response = await fetch('/api/admin/ad-discovery/run', { method: 'POST' })
  if (!response.ok) {
    error.value = await problemMessage(response, t('common.requestFailed', { status: response.status }))
    return
  }
  notice.value = t('admin.adDiscovery.runStarted')
  await load()
}

// D-385: discovery scopes.
const CLASSES = ['Primary', 'Secondary', 'Admin', 'Service']
const CLASS_KEYS = {
  Primary: 'admin.adDiscovery.classPrimary',
  Secondary: 'admin.adDiscovery.classSecondary',
  Admin: 'admin.adDiscovery.classAdmin',
  Service: 'admin.adDiscovery.classService'
}
const scopes = computed(() => status.value?.scopes ?? [])
const editingScopeKey = ref(null)
const scopeForm = ref(emptyScope())
const scopeError = ref(null)
const scopeNotice = ref(null)
const checkResult = ref(null)
const scopeBusy = ref(false)

function emptyScope() {
  return { ldapConfigKey: '', distinguishedName: '', isExclude: false, includeSubtree: true, isEnabled: true, baseRiskScore: 0, assignClass: '', findUsers: true, findComputers: false, findGroups: false }
}

function findsLabel(scope) {
  if (scope.isExclude) return '—'
  return [
    scope.findUsers && t('admin.adDiscovery.findsUsers'),
    scope.findComputers && t('admin.adDiscovery.findsComputers'),
    scope.findGroups && t('admin.adDiscovery.findsGroups')
  ].filter(Boolean).join(', ')
}

function classLabel(value) {
  return value ? t(CLASS_KEYS[value]) : t('common.none')
}

function resetScopeForm() {
  editingScopeKey.value = null
  scopeForm.value = emptyScope()
  if (status.value?.domains.length === 1) scopeForm.value.ldapConfigKey = status.value.domains[0].ldapConfigKey
  checkResult.value = null
}

async function editScope(scope) {
  editingScopeKey.value = scope.adDiscoveryScopeKey
  scopeForm.value = {
    ldapConfigKey: scope.ldapConfigKey,
    distinguishedName: scope.distinguishedName,
    isExclude: scope.isExclude,
    includeSubtree: scope.includeSubtree,
    isEnabled: scope.isEnabled,
    baseRiskScore: scope.baseRiskScore,
    assignClass: scope.assignClass ?? '',
    findUsers: scope.findUsers,
    findComputers: scope.findComputers,
    findGroups: scope.findGroups
  }
  scopeError.value = null
  scopeNotice.value = null
  checkResult.value = null
  await nextTick()
  document.querySelector('.scope-form input[name="distinguishedName"]')?.focus()
}

function scopeBody() {
  return {
    ldapConfigKey: Number(scopeForm.value.ldapConfigKey),
    distinguishedName: scopeForm.value.distinguishedName,
    isExclude: scopeForm.value.isExclude,
    includeSubtree: scopeForm.value.includeSubtree,
    isEnabled: scopeForm.value.isEnabled,
    baseRiskScore: scopeForm.value.isExclude ? 0 : Number(scopeForm.value.baseRiskScore) || 0,
    // The class applies to users only.
    assignClass: scopeForm.value.isExclude || !scopeForm.value.findUsers ? null : (scopeForm.value.assignClass || null),
    findUsers: scopeForm.value.findUsers,
    findComputers: scopeForm.value.findComputers,
    findGroups: scopeForm.value.findGroups
  }
}

async function checkScope() {
  scopeError.value = null
  checkResult.value = null
  const response = await fetch('/api/admin/ad-discovery/scopes/check', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ ldapConfigKey: Number(scopeForm.value.ldapConfigKey), distinguishedName: scopeForm.value.distinguishedName })
  })
  if (!response.ok) {
    scopeError.value = await problemMessage(response, t('common.requestFailed', { status: response.status }))
    return
  }
  const body = await response.json()
  checkResult.value = body.ok ? t('admin.adDiscovery.checkOk') : t('admin.adDiscovery.checkFailed', { error: body.error })
}

async function saveScope() {
  scopeBusy.value = true
  scopeError.value = null
  scopeNotice.value = null
  try {
    const editing = editingScopeKey.value
    const response = await fetch(editing ? `/api/admin/ad-discovery/scopes/${editing}` : '/api/admin/ad-discovery/scopes', {
      method: editing ? 'PUT' : 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(scopeBody())
    })
    if (!response.ok) throw new Error(await problemMessage(response, t('common.requestFailed', { status: response.status })))
    resetScopeForm()
    scopeNotice.value = t('admin.adDiscovery.scopeSaved')
    await load()
  } catch (err) {
    scopeError.value = err.message
  } finally {
    scopeBusy.value = false
  }
}

async function deleteScope(scope) {
  if (!(await confirmDelete(t('admin.adDiscovery.deleteConfirm', { ou: scope.distinguishedName, domain: scope.domainName })))) return
  scopeError.value = null
  scopeNotice.value = null
  const response = await fetch(`/api/admin/ad-discovery/scopes/${scope.adDiscoveryScopeKey}`, { method: 'DELETE' })
  if (!response.ok) {
    scopeError.value = await problemMessage(response, t('common.requestFailed', { status: response.status }))
    return
  }
  if (editingScopeKey.value === scope.adDiscoveryScopeKey) resetScopeForm()
  await load()
}

onMounted(async () => {
  await load()
  resetScopeForm()
})
onBeforeUnmount(() => clearTimeout(pollTimer))
</script>

<template>
  <section class="ad-discovery">
    <h3>{{ t('admin.adDiscovery.heading') }}</h3>
    <p>{{ t('admin.adDiscovery.intro') }}</p>
    <template v-if="status">
      <p>{{ t('admin.adDiscovery.domains', { count: formatCount(readCount) }, readCount) }}</p>
      <ul v-if="status.domains.length" class="ad-domains">
        <li v-for="domain in status.domains" :key="domain.ldapConfigKey">
          <label><input type="checkbox" :checked="domain.useAsDataSource" @change="setDataSource(domain, $event.target.checked)" />
            {{ domain.domainName }}</label>
          <small v-if="!domain.isEnabled">{{ ' ' + t('admin.adDiscovery.domainDisabled') }}</small>
          <small v-else-if="!domain.useForIntegration">{{ ' ' + t('admin.adDiscovery.discoveryOnly') }}</small>
        </li>
      </ul>
      <p>
        <router-link :to="{ name: 'admin-credentials', query: { newDomain: 'discovery' } }">{{ t('admin.adDiscovery.addDomain') }}</router-link>
        |
        <router-link :to="{ name: 'admin-credentials' }">{{ t('admin.adDiscovery.domainsLink') }}</router-link>
      </p>
      <form class="filter-row" @submit.prevent="saveRunTime">
        <label class="field-label"><span class="field-label-text">{{ t('admin.adDiscovery.runTime') }}</span>
          <input v-model="runTime" type="time" required /></label>
        <button type="submit" :disabled="saving">{{ t('common.save') }}</button>
        <button type="button" :disabled="status.isRunning" @click="runNow">{{ t('admin.adDiscovery.runNow') }}</button>
      </form>
      <p v-if="status.isRunning" role="status">{{ t('admin.adDiscovery.running') }}</p>

      <h4>{{ t('admin.adDiscovery.scopesHeading') }}</h4>
      <p>{{ t('admin.adDiscovery.scopesIntro') }}</p>
      <p v-if="scopes.length === 0">{{ t('admin.adDiscovery.noScopes') }}</p>
      <table v-else class="scopes">
        <thead>
          <tr>
            <th>{{ t('admin.adDiscovery.colDomain') }}</th><th>{{ t('admin.adDiscovery.colOu') }}</th><th>{{ t('admin.adDiscovery.colKind') }}</th><th>{{ t('admin.adDiscovery.colFinds') }}</th>
            <th>{{ t('admin.adDiscovery.colDepth') }}</th><th>{{ t('admin.adDiscovery.colBaseRisk') }}</th><th>{{ t('admin.adDiscovery.colClass') }}</th>
            <th>{{ t('admin.adDiscovery.colEnabled') }}</th><th></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="scope in scopes" :key="scope.adDiscoveryScopeKey">
            <td>{{ scope.domainName }}</td>
            <td>{{ scope.distinguishedName }}</td>
            <td>{{ scope.isExclude ? t('admin.adDiscovery.kindExclude') : t('admin.adDiscovery.kindInclude') }}</td>
            <td>{{ findsLabel(scope) }}</td>
            <td>{{ scope.includeSubtree ? t('admin.adDiscovery.depthSubtree') : t('admin.adDiscovery.depthOneLevel') }}</td>
            <td>{{ scope.isExclude ? '—' : formatCount(scope.baseRiskScore) }}</td>
            <td>{{ scope.isExclude || !scope.findUsers ? '—' : classLabel(scope.assignClass) }}</td>
            <td>{{ scope.isEnabled ? t('common.yes') : t('common.no') }}</td>
            <td>
              <button type="button" :aria-label="t('admin.adDiscovery.editLabel', { ou: scope.distinguishedName })" @click="editScope(scope)">{{ t('common.edit') }}</button>
              <button type="button" :aria-label="t('admin.adDiscovery.deleteLabel', { ou: scope.distinguishedName })" @click="deleteScope(scope)">{{ t('common.delete') }}</button>
            </td>
          </tr>
        </tbody>
      </table>

      <form v-if="status.domains.length" class="scope-form" @submit.prevent="saveScope">
        <h5>{{ editingScopeKey ? t('admin.adDiscovery.editScope', { ou: scopes.find(s => s.adDiscoveryScopeKey === editingScopeKey)?.distinguishedName ?? '' }) : t('admin.adDiscovery.addScope') }}</h5>
        <label class="field-label"><span class="field-label-text">{{ t('admin.adDiscovery.scopeDomain') }}</span>
          <select v-model="scopeForm.ldapConfigKey" name="ldapConfigKey" required :disabled="editingScopeKey !== null">
            <option v-for="domain in status.domains" :key="domain.ldapConfigKey" :value="domain.ldapConfigKey">{{ domain.domainName }}</option>
          </select></label>
        <label class="field-label"><span class="field-label-text">{{ t('admin.adDiscovery.scopeDn') }}</span>
          <input v-model="scopeForm.distinguishedName" name="distinguishedName" required maxlength="1000" size="50" :placeholder="t('admin.adDiscovery.scopeDnPlaceholder')" /></label>
        <label class="field-label"><span class="field-label-text">{{ t('admin.adDiscovery.scopeKind') }}</span>
          <select v-model="scopeForm.isExclude" name="isExclude">
            <option :value="false">{{ t('admin.adDiscovery.kindInclude') }}</option>
            <option :value="true">{{ t('admin.adDiscovery.kindExclude') }}</option>
          </select></label>
        <label><input v-model="scopeForm.includeSubtree" name="includeSubtree" type="checkbox" /> {{ t('admin.adDiscovery.includeSubtree') }}</label>
        <template v-if="!scopeForm.isExclude">
          <fieldset class="scope-finds">
            <legend>{{ t('admin.adDiscovery.scopeFinds') }}</legend>
            <label><input v-model="scopeForm.findUsers" name="findUsers" type="checkbox" /> {{ t('admin.adDiscovery.findUsers') }}</label>
            <label><input v-model="scopeForm.findComputers" name="findComputers" type="checkbox" /> {{ t('admin.adDiscovery.findComputers') }}</label>
            <label><input v-model="scopeForm.findGroups" name="findGroups" type="checkbox" /> {{ t('admin.adDiscovery.findGroups') }}</label>
          </fieldset>
          <label class="field-label"><span class="field-label-text">{{ t('admin.adDiscovery.scopeBaseRisk') }}</span>
            <input v-model.number="scopeForm.baseRiskScore" name="baseRiskScore" type="number" min="0" max="1000" required /></label>
          <label v-if="scopeForm.findUsers" class="field-label"><span class="field-label-text">{{ t('admin.adDiscovery.scopeClass') }}</span>
            <select v-model="scopeForm.assignClass" name="assignClass">
              <option value="">{{ t('admin.adDiscovery.classNone') }}</option>
              <option v-for="c in CLASSES" :key="c" :value="c">{{ t(CLASS_KEYS[c]) }}</option>
            </select></label>
        </template>
        <label><input v-model="scopeForm.isEnabled" name="isEnabled" type="checkbox" /> {{ t('admin.adDiscovery.scopeEnabled') }}</label>
        <p class="hint">{{ t('admin.adDiscovery.scopeHint') }}</p>
        <button type="submit" class="btn-primary" :disabled="scopeBusy">{{ t('common.save') }}</button>
        <button type="button" :disabled="!scopeForm.ldapConfigKey || !scopeForm.distinguishedName" @click="checkScope">{{ t('admin.adDiscovery.check') }}</button>
        <button v-if="editingScopeKey" type="button" @click="resetScopeForm">{{ t('common.cancel') }}</button>
        <p v-if="checkResult" role="status" class="check-result">{{ checkResult }}</p>
      </form>
      <p v-if="scopeNotice" role="status">{{ scopeNotice }}</p>
      <p v-if="scopeError" role="alert">{{ scopeError }}</p>
    </template>
    <p v-if="notice" role="status">{{ notice }}</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <template v-if="status">
      <p v-if="status.recentRuns.length === 0">{{ t('admin.adDiscovery.noRuns') }}</p>
      <table v-else>
        <thead>
          <tr><th>{{ t('admin.adDiscovery.started') }}</th><th>{{ t('admin.adDiscovery.by') }}</th><th>{{ t('admin.adDiscovery.result') }}</th><th>{{ t('admin.adDiscovery.found') }}</th><th>{{ t('admin.adDiscovery.message') }}</th></tr>
        </thead>
        <tbody>
          <tr v-for="run in status.recentRuns" :key="run.adDiscoveryRunKey">
            <td>{{ formatRunTime(run.startedAt) }}</td>
            <td>{{ run.triggeredBy }}</td>
            <td><strong :class="`outcome-${run.status}`">{{ run.status }}</strong></td>
            <td><template v-if="run.domainCount">{{ t('admin.adDiscovery.foundValue', { accounts: formatCount(run.accountsFound), read: formatCount(run.domainsRead), domains: formatCount(run.domainCount) }) }}<template v-if="run.targetsFound">{{ t('admin.adDiscovery.foundTargetsValue', { computers: formatCount(run.targetsFound), created: formatCount(run.targetsCreated ?? 0) }) }}</template><template v-if="run.groupsFound || run.groupsMissing">{{ t('admin.adDiscovery.foundGroupsValue', { groups: formatCount(run.groupsFound ?? 0), created: formatCount(run.groupsCreated ?? 0), missing: formatCount(run.groupsMissing ?? 0) }) }}</template></template></td>
            <td>{{ run.message }}</td>
          </tr>
        </tbody>
      </table>
    </template>
  </section>
</template>

<style scoped>
.outcome-Failed { color: var(--color-error-text); }
.ad-domains { list-style: none; padding-left: 0; }
.scope-form label { margin-right: 0.5rem; }
.scope-form h5 { margin-bottom: 0.25rem; }
.scope-finds { display: inline-block; border: none; padding: 0; margin: 0 0.5rem 0 0; }
.scope-finds legend { float: left; margin-right: 0.5rem; padding: 0; }
</style>
