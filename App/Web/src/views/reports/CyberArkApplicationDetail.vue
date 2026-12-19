<script setup>
// D-412: one CyberArk Application's page, opened from its AppID on Reports > CyberArk Applications.
// GET /api/reports/cyberark-applications/{key} (ViewDashboard): its details, how it authenticates, and the Safes it can
// retrieve from (as a Safe member with Retrieve accounts, or through a Vault group), highest risk score first.
// D-413: its risk score, the highest it can reach lowered for its authentication methods (Admin > Risk Score > Defaults).
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { formatDate } from '../../utils/formatDate'
import { formatCount } from '../../utils/formatCount'
import { allowedHours, authMethod } from './cyberArkApplicationFormat'
import ReportExportButtons from '../../components/ReportExportButtons.vue'

const props = defineProps({ appKey: { type: [String, Number], required: true } })
const { t } = useI18n()

const detail = ref(null)
const loading = ref(true)
const error = ref(null)
const notFound = ref(false)

async function load() {
  loading.value = true
  error.value = null
  notFound.value = false
  try {
    const response = await fetch(`/api/reports/cyberark-applications/${encodeURIComponent(props.appKey)}`)
    if (response.status === 404) {
      notFound.value = true
      return
    }
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    detail.value = await response.json()
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
}

function status(app) {
  if (app.isDeletedInSource) return t('reports.cyberArkApplications.deleted')
  return app.disabled ? t('reports.cyberArkApplications.disabled') : t('reports.cyberArkApplications.enabled')
}

watch(() => props.appKey, load, { immediate: true })
</script>

<template>
  <div>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="notFound" role="alert">{{ t('reports.cyberArkApplicationDetail.notFound') }}</p>
    <p v-else-if="error" role="alert">{{ t('reports.cyberArkApplicationDetail.loadFailed', { error }) }}</p>
    <template v-else-if="detail">
      <h2>{{ detail.application.appId }}</h2>
      <dl class="app-facts">
        <template v-if="detail.application.description"><dt>{{ t('reports.cyberArkApplications.colDescription') }}</dt><dd>{{ detail.application.description }}</dd></template>
        <template v-if="detail.application.location"><dt>{{ t('reports.cyberArkApplicationDetail.location') }}</dt><dd>{{ detail.application.location }}</dd></template>
        <dt>{{ t('reports.cyberArkApplications.colStatus') }}</dt>
        <dd class="app-status">
          {{ status(detail.application) }}
          <template v-if="detail.application.expirationDate"> ({{ t('reports.cyberArkApplications.expires', { date: formatDate(detail.application.expirationDate) }) }})</template>
        </dd>
        <template v-if="allowedHours(detail.application, t)"><dt>{{ t('reports.cyberArkApplications.colHours') }}</dt><dd>{{ allowedHours(detail.application, t) }}</dd></template>
        <template v-if="detail.application.businessOwnerName || detail.application.businessOwnerEmail || detail.application.businessOwnerPhone">
          <dt>{{ t('reports.cyberArkApplications.colOwner') }}</dt>
          <dd>{{ [detail.application.businessOwnerName, detail.application.businessOwnerEmail, detail.application.businessOwnerPhone].filter(Boolean).join(', ') }}</dd>
        </template>
        <dt>{{ t('reports.cyberArkApplications.colMethods') }}</dt>
        <dd>
          <span v-if="detail.application.authentications.length === 0" class="no-methods">{{ t('reports.cyberArkApplicationDetail.noMethodsWarning') }}</span>
          <ul v-else class="methods">
            <li v-for="(a, i) in detail.application.authentications" :key="i">{{ authMethod(a) }}<template v-if="a.comment"> ({{ a.comment }})</template></li>
          </ul>
        </dd>
        <dt>{{ t('reports.cyberArkApplications.colHighestRisk') }}</dt>
        <dd class="app-risk">{{ detail.application.highestRiskScore ?? t('reports.cyberArkApplicationDetail.notScored') }}</dd>
        <template v-if="detail.application.applicationRiskScore != null">
          <dt>{{ t('reports.cyberArkApplications.colAppRisk') }}</dt>
          <dd class="app-score">
            {{ t('reports.cyberArkApplicationDetail.appRiskValue', { score: detail.application.applicationRiskScore, percent: detail.application.riskFactorPercent, highest: detail.application.highestRiskScore }) }}
          </dd>
        </template>
      </dl>

      <section>
        <h3>{{ t('reports.cyberArkApplicationDetail.safesTitle') }}</h3>
        <p>{{ t('reports.cyberArkApplicationDetail.safesSummary', { accounts: formatCount(detail.application.accountCount), safes: formatCount(detail.application.safeCount) }) }}</p>
        <p v-if="detail.safes.length === 0">{{ t('reports.cyberArkApplicationDetail.noSafes') }}</p>
        <template v-else>
          <ReportExportButtons :path="`/api/reports/cyberark-applications/${encodeURIComponent(appKey)}/safes/export`" />
          <table>
            <thead>
              <tr>
                <th>{{ t('reports.cyberArkApplicationDetail.colSafe') }}</th>
                <th>{{ t('reports.cyberArkApplicationDetail.colAccounts') }}</th>
                <th>{{ t('reports.cyberArkApplicationDetail.colHighestRisk') }}</th>
                <th>{{ t('reports.cyberArkApplicationDetail.colHow') }}</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="safe in detail.safes" :key="safe.safeKey">
                <td><router-link :to="{ name: 'safe-detail', params: { safeKey: safe.safeKey } }">{{ safe.safeName }}</router-link></td>
                <td>
                  <router-link :to="{ name: 'account-progress-list', query: { safe: String(safe.safeKey) } }">{{ formatCount(safe.accountCount) }}</router-link>
                </td>
                <td>{{ safe.highestRiskScore ?? '' }}</td>
                <td>{{ safe.accessPaths }}</td>
              </tr>
            </tbody>
          </table>
        </template>
      </section>
    </template>
  </div>
</template>

<style scoped>
.app-facts {
  display: grid;
  grid-template-columns: max-content 1fr;
  gap: var(--space-1) var(--space-3);
}
.app-facts dt { font-weight: bold; }
.app-facts dd { margin: 0; }
.methods {
  margin: 0;
  padding-left: 1.1rem;
}
</style>
