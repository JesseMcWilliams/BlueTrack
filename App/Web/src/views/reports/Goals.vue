<script setup>
// D-443: Reports > Goals. Every program goal with where it stands from the nightly snapshot: the share now, the pace
// over the last 4 weeks, the date that pace reaches the target, and On track / At risk. Each opens on Trends.
// ManageGoals adds, changes and deletes goals (GoalEdit.vue).
import { ref, computed, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRightsStore } from '../../stores/rights'
import { confirmDelete } from '../../composables/useConfirmDialog'
import EmptyListMessage from '../../components/EmptyListMessage.vue'
import { formatCount } from '../../utils/formatCount'
import { goalDate, goalPercent, goalStatusLabel, goalMeasureText, goalScopeText, goalTargetText, goalPaceText } from '../../utils/goals'

const { t } = useI18n()
const rights = useRightsStore()
const canManage = computed(() => rights.hasPermission('ManageGoals'))

const goals = ref([])
const loading = ref(true)
const error = ref(null)

async function load() {
  loading.value = true
  error.value = null
  try {
    const response = await fetch('/api/goals')
    if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
    goals.value = await response.json()
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
}

onMounted(load)

async function remove(goal) {
  if (!(await confirmDelete(t('reports.goals.confirmDelete', { name: goal.goalName })))) return
  const response = await fetch(`/api/goals/${goal.goalKey}`, { method: 'DELETE' })
  if (!response.ok) {
    error.value = t('common.deleteFailed', { status: response.status })
    return
  }
  await load()
}

const snapshotDate = computed(() => goals.value.find(g => g.progress?.snapshotDate)?.progress.snapshotDate ?? null)
</script>

<template>
  <div>
    <h2>{{ t('reports.goals.title') }}</h2>
    <p>{{ t('reports.goals.intro') }}</p>
    <p v-if="snapshotDate" class="hint">{{ t('reports.goals.asOf', { date: goalDate(snapshotDate) }) }}</p>
    <p v-if="error" role="alert">{{ error }}</p>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>

    <template v-else>
      <p v-if="canManage"><router-link class="btn-primary" :to="{ name: 'goal-create' }">{{ t('reports.goals.newGoal') }}</router-link></p>

      <table v-if="goals.length > 0" class="goals-table">
        <thead>
          <tr>
            <th scope="col">{{ t('reports.goals.goal') }}</th>
            <th scope="col">{{ t('reports.goals.counts') }}</th>
            <th scope="col">{{ t('reports.goals.for') }}</th>
            <th scope="col">{{ t('reports.goals.target') }}</th>
            <th scope="col">{{ t('reports.goals.current') }}</th>
            <th scope="col">{{ t('reports.goals.pace') }}</th>
            <th scope="col">{{ t('reports.goals.projected') }}</th>
            <th scope="col">{{ t('reports.goals.statusHeading') }}</th>
            <th v-if="canManage" scope="col"><span class="visually-hidden">{{ t('reports.goals.actions') }}</span></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="goal in goals" :key="goal.goalKey">
            <td><router-link :to="{ name: 'reports-trends', query: { goal: String(goal.goalKey) } }">{{ goal.goalName }}</router-link></td>
            <td>{{ goalMeasureText(t, goal) }}</td>
            <td>{{ goalScopeText(t, goal) }}</td>
            <td>{{ goalTargetText(t, goal) }}</td>
            <td>
              <template v-if="goal.progress?.currentPercent !== null && goal.progress?.currentPercent !== undefined">
                {{ goalPercent(goal.progress.currentPercent) }}
                <span class="hint">({{ t('reports.goals.ofAccounts', { count: formatCount(goal.progress.goalAccounts), total: formatCount(goal.progress.inScopeAccounts) }) }})</span>
              </template>
            </td>
            <td>{{ goalPaceText(t, goal.progress) }}</td>
            <td>{{ goalDate(goal.progress?.projectedDate) }}</td>
            <td><span class="goal-status" :class="`goal-status-${goal.progress?.status ?? 'NoData'}`">{{ goalStatusLabel(t, goal.progress?.status) }}</span></td>
            <td v-if="canManage">
              <router-link :to="{ name: 'goal-edit', params: { goalKey: goal.goalKey } }" :aria-label="t('reports.goals.editGoal', { name: goal.goalName })">{{ t('common.edit') }}</router-link>
              {{ ' ' }}
              <button type="button" :aria-label="t('reports.goals.deleteGoal', { name: goal.goalName })" @click="remove(goal)">{{ t('common.delete') }}</button>
            </td>
          </tr>
        </tbody>
      </table>
      <EmptyListMessage :show="goals.length === 0" :message="canManage ? t('reports.goals.emptyCanAdd') : t('reports.goals.empty')" />
      <p class="hint">{{ t('reports.goals.howItWorks') }}</p>
    </template>
  </div>
</template>

<style scoped>
.goal-status { font-weight: 600; }
.goal-status-Met, .goal-status-OnTrack { color: var(--color-success-text); }
.goal-status-AtRisk { color: var(--color-error-text); }
</style>
