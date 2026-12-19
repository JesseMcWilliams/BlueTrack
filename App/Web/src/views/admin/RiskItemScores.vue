<script setup>
// D-414: Admin > Risk Score, Scores: every item that sets a base score (Targets, Access Groups, discovery OUs that
// search), highest first, read-only. Each opens where it is edited, for a user who may edit it.
import { ref, watch, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRightsStore } from '../../stores/rights'
import { formatCount } from '../../utils/formatCount'

const { t } = useI18n()
const rights = useRightsStore()

const kind = ref('')
const search = ref('')
const result = ref(null)
const error = ref(null)
const loading = ref(false)
let timer = null

const KINDS = ['Target', 'AccessGroup', 'DiscoveryOu']

async function load() {
  loading.value = true
  error.value = null
  try {
    const params = new URLSearchParams()
    if (kind.value) params.set('kind', kind.value)
    if (search.value.trim()) params.set('search', search.value.trim())
    const query = params.toString()
    const response = await fetch(`/api/admin/risk-score/item-scores${query ? `?${query}` : ''}`)
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    result.value = await response.json()
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
}

onMounted(load)
watch(kind, load)
watch(search, () => {
  clearTimeout(timer)
  timer = setTimeout(load, 300)
})

// Where each kind is edited, and the permission that needs.
function editLink(item) {
  if (item.kind === 'Target' && rights.hasPermission('ManageTargets')) return { name: 'target-edit', params: { targetKey: item.itemKey } }
  if (item.kind === 'AccessGroup' && rights.hasPermission('ManageAccessGroups')) return { name: 'access-group-edit', params: { accessGroupKey: item.itemKey } }
  if (item.kind === 'DiscoveryOu' && rights.hasPermission('ManageDataSources')) return { name: 'admin-data-sources' }
  return null
}

const KIND_LABELS = {
  Target: () => t('admin.riskItemScores.kindTarget'),
  AccessGroup: () => t('admin.riskItemScores.kindAccessGroup'),
  DiscoveryOu: () => t('admin.riskItemScores.kindDiscoveryOu')
}
const kindLabel = k => KIND_LABELS[k]?.() ?? k
</script>

<template>
  <div>
    <p>{{ t('admin.riskItemScores.intro') }}</p>
    <p class="filters">
      <label>{{ t('admin.riskItemScores.kind') }}
        <select v-model="kind" name="kind">
          <option value="">{{ t('admin.riskItemScores.allKinds') }}</option>
          <option v-for="k in KINDS" :key="k" :value="k">{{ kindLabel(k) }}</option>
        </select>
      </label>
      <label>{{ t('admin.riskItemScores.search') }} <input v-model="search" type="search" name="search" /></label>
    </p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-else-if="loading && !result" role="status">{{ t('common.loading') }}</p>
    <template v-else-if="result">
      <p v-if="result.items.length === 0">{{ t('admin.riskItemScores.empty') }}</p>
      <template v-else>
        <p v-if="result.total > result.items.length" class="capped">{{ t('admin.riskItemScores.capped', { shown: formatCount(result.items.length), total: formatCount(result.total) }) }}</p>
        <table>
          <thead>
            <tr><th>{{ t('admin.riskItemScores.colScore') }}</th><th>{{ t('admin.riskItemScores.colKind') }}</th><th>{{ t('admin.riskItemScores.colName') }}</th><th>{{ t('admin.riskItemScores.colDetail') }}</th></tr>
          </thead>
          <tbody>
            <tr v-for="item in result.items" :key="`${item.kind}-${item.itemKey}`">
              <td>{{ item.score }}</td>
              <td>{{ kindLabel(item.kind) }}</td>
              <td>
                <router-link v-if="editLink(item)" :to="editLink(item)">{{ item.name }}</router-link>
                <template v-else>{{ item.name }}</template>
              </td>
              <td>{{ item.detail ?? '' }}</td>
            </tr>
          </tbody>
        </table>
      </template>
    </template>
  </div>
</template>

<style scoped>
.filters {
  display: flex;
  gap: var(--space-3);
  flex-wrap: wrap;
}
</style>
