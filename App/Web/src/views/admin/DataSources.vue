<script setup>
// D-181 (Data Sources phase 2, Design_Data-Sources.md): data feeds -- CSV
// files in a folder that the API imports nightly, through the same imports
// as the Bulk Actions uploads. Run now / Run all start a run in the
// background (the API answers 202, or 409 if a run is already going); this
// page then polls /status until it finishes. Inside business hours (Global
// Application Configuration) Run now asks first, since an import changes
// data people are working with.
// D-248: when Self-Hosted comes from PVWA directly (Self-Hosted Direct), this page
// also shows the pull log and has Pull now. A pull rejected for changing the Safe or
// account count too much can be accepted from here; the page polls while one runs.
import { ref, computed, onMounted, onBeforeUnmount } from 'vue'
import { useRouter } from 'vue-router'
import { confirmDelete } from '../../composables/useConfirmDialog'
import { feedTypeLabel, formatRunTime } from './dataFeedFormat'
import { scheduleSummary } from './feedSchedule'
import PullDetailsDialog from './PullDetailsDialog.vue'
import AdDiscoverySection from './AdDiscoverySection.vue'
import DnaSection from './DnaSection.vue'
import ImportLoadSection from './ImportLoadSection.vue'
import { pullStepLabel, stepCount, durationText, toDate } from './runProgress'
import { useI18n } from 'vue-i18n'
import { formatCount } from '../../utils/formatCount'

const { t } = useI18n()

const router = useRouter()

const feeds = ref([])
const cyberArk = ref(null)
const status = ref(null)
const error = ref(null)
const message = ref(null)
const loading = ref(true)
let pollTimer = null
const directPulls = ref(null)
const selectedPull = ref(null)
let directTimer = null

async function loadFeeds() {
  const response = await fetch('/api/admin/data-feeds')
  if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
  feeds.value = await response.json()
}

async function loadStatus() {
  const response = await fetch('/api/admin/data-feeds/status')
  if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
  status.value = await response.json()
}

// D-211: the CyberArk sources' settings, summarized; edited on their own page.
async function loadCyberArk() {
  const response = await fetch('/api/admin/cyberark-sources')
  if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
  cyberArk.value = await response.json()
}

// D-250: the newest pull, when it is one that stops tonight's import.
const latestPullProblem = computed(() => {
  const latest = directPulls.value?.pulls?.[0]
  return latest && (latest.status === 'Failed' || latest.status === 'Rejected') ? latest : null
})

// D-278: Self-Hosted Direct is the only Self-Hosted source.
function isDirect() {
  return !!(cyberArk.value?.isConfigured && cyberArk.value.settings?.importSelfHosted)
}

async function loadDirectPulls() {
  const response = await fetch('/api/admin/cyberark-sources/direct/pulls')
  if (!response.ok) throw new Error(t('common.requestFailed', { status: response.status }))
  directPulls.value = await response.json()
}

// D-337: the step the running pull is in (the API sends the newest pull's steps while it is Started).
const runningStep = computed(() => {
  const steps = directPulls.value?.steps ?? []
  if (!directPulls.value?.running || steps.length === 0) return null
  const step = steps[steps.length - 1]
  const took = durationText(step.startedAt, null, directPulls.value.serverTime)
  const count = stepCount(step)
  return count
    ? t('admin.runProgress.pullRunningStepCount', { step: pullStepLabel(step.stepName), count, took })
    : t('admin.runProgress.pullRunningStep', { step: pullStepLabel(step.stepName), took })
})

// D-362: when the pull scheduler (in the API, waking every minute) last checked, and the next pull. A scheduler that
// hasn't checked for staleAfterMinutes won't start tonight's pull; a running pull holds it, so that isn't a warning.
const scheduler = computed(() => {
  const state = directPulls.value?.scheduler
  if (!state) return null
  const now = toDate(directPulls.value.serverTime)
  const since = toDate(state.checkedAt) ?? toDate(state.apiStartedAt)
  const stale = !directPulls.value.running && !!now && !!since && (now - since) / 60000 >= state.staleAfterMinutes
  return {
    nextPullAt: state.nextPullAt ? formatRunTime(state.nextPullAt) : null,
    apiStartedAt: state.apiStartedAt ? formatRunTime(state.apiStartedAt) : null,
    checkedAgo: state.checkedAt ? durationText(state.checkedAt, null, directPulls.value.serverTime) : null,
    stale,
    staleFor: stale ? durationText(since.toISOString(), null, directPulls.value.serverTime) : null
  }
})

// D-302: a Pull now that succeeded starts the Import and Load; the page keeps refreshing until that ends too.
function directBusy() {
  return directPulls.value.running || directPulls.value.pulls[0]?.loadStatus === 'Running'
}

function startDirectPolling() {
  if (directTimer) return
  directTimer = setInterval(async () => {
    try {
      await loadDirectPulls()
      if (!directBusy()) stopDirectPolling()
    } catch (err) {
      stopDirectPolling()
      error.value = err.message
    }
  }, 3000)
}

function stopDirectPolling() {
  if (directTimer) clearInterval(directTimer)
  directTimer = null
}

async function pullNow(acceptChange) {
  error.value = null
  message.value = null
  await loadStatus()
  const question = acceptChange ? t('admin.dataSources.confirmAcceptPull') : t('admin.dataSources.confirmPull')
  if ((acceptChange || status.value.withinBusinessHours) && !(await confirmDelete(question, acceptChange ? t('admin.dataSources.acceptAndPull') : t('admin.dataSources.pullNow')))) {
    return
  }
  const response = await fetch('/api/admin/cyberark-sources/direct/pull', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ acceptChange })
  })
  if (response.status === 409) {
    error.value = t('admin.dataSources.pullAlreadyRunning')
  } else if (!response.ok) {
    const problem = await response.json().catch(() => null)
    error.value = problem?.detail ?? t('admin.dataSources.pullFailedToStart', { status: response.status })
    return
  } else {
    message.value = t('admin.dataSources.pullStartedMessage')
  }
  await loadDirectPulls()
  startDirectPolling()
}

// D-275: stops the running pull, nightly or Pull now; it is logged as failed, saying it was cancelled.
async function cancelPull() {
  error.value = null
  message.value = null
  if (!(await confirmDelete(t('admin.dataSources.confirmCancelPull'), t('admin.dataSources.cancelPull')))) return
  const response = await fetch('/api/admin/cyberark-sources/direct/cancel', { method: 'POST' })
  if (response.status === 409) {
    message.value = t('admin.dataSources.cancelNothingRunning')
  } else if (!response.ok) {
    error.value = t('common.requestFailed', { status: response.status })
    return
  } else {
    message.value = t('admin.dataSources.cancelRequested')
  }
  await loadDirectPulls()
  if (directPulls.value.running) startDirectPolling()
}

async function load() {
  loading.value = true
  try {
    await Promise.all([loadFeeds(), loadStatus(), loadCyberArk()])
    if (isDirect()) {
      await loadDirectPulls()
      if (directBusy()) startDirectPolling()
    }
    if (status.value.isRunning) startPolling()
  } catch (err) {
    error.value = err.message
  } finally {
    loading.value = false
  }
}

onMounted(load)
onBeforeUnmount(() => { stopPolling(); stopDirectPolling() })

function startPolling() {
  if (pollTimer) return
  pollTimer = setInterval(async () => {
    try {
      await loadStatus()
      if (!status.value.isRunning) {
        stopPolling()
        await loadFeeds()
        message.value = t('admin.dataSources.runFinished')
      }
    } catch (err) {
      stopPolling()
      error.value = err.message
    }
  }, 3000)
}

function stopPolling() {
  if (pollTimer) clearInterval(pollTimer)
  pollTimer = null
}

async function run(feed) {
  error.value = null
  message.value = null
  await loadStatus()
  const question = feed
    ? t('admin.dataSources.confirmRunFeed', { name: feed.displayName })
    : t('admin.dataSources.confirmRunAll')
  if (status.value.withinBusinessHours &&
      !(await confirmDelete(question, t('admin.dataSources.runNow')))) {
    return
  }
  const response = await fetch('/api/admin/data-feeds/run', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ dataFeedKeys: feed ? [feed.dataFeedKey] : null })
  })
  if (response.status === 409) {
    const problem = await response.json().catch(() => null)
    error.value = t('admin.dataSources.alreadyRunning', { detail: problem?.detail ?? '' }).trim()
  } else if (!response.ok) {
    error.value = t('admin.dataSources.runFailedToStart', { status: response.status })
    return
  } else {
    message.value = feed ? t('admin.dataSources.startedFeed', { name: feed.displayName }) : t('admin.dataSources.startedAll')
  }
  await loadStatus()
  startPolling()
}

async function remove(feed) {
  if (!(await confirmDelete(t('admin.dataSources.confirmDelete', { name: feed.displayName })))) return
  const response = await fetch(`/api/admin/data-feeds/${feed.dataFeedKey}`, { method: 'DELETE' })
  if (!response.ok) {
    error.value = t('common.deleteFailed', { status: response.status })
    return
  }
  await loadFeeds()
}
</script>

<template>
  <div>
    <h2>{{ t('admin.dataSources.title') }}</h2>
    <p v-if="loading" role="status">{{ t('common.loading') }}</p>

    <template v-else>
      <h3>{{ t('admin.dataSources.cyberArkHeading') }}</h3>
      <p>{{ t('admin.dataSources.cyberArkIntro') }}</p>
      <template v-if="cyberArk">
        <p v-if="!cyberArk.isConfigured" role="alert">{{ t('admin.dataSources.notConfigured') }}</p>
        <ul v-else class="cyberark-summary">
          <li>
            <i18n-t v-if="cyberArk.settings.importPrivilegeCloud" keypath="admin.dataSources.privilegeCloudOn" scope="global">
              <template #folder><code>{{ cyberArk.settings.exportFolderPath }}</code></template>
            </i18n-t>
            <template v-else>{{ t('admin.dataSources.privilegeCloudOff') }}</template>
          </li>
          <li>
            <i18n-t v-if="isDirect()" keypath="admin.dataSources.selfHostedDirectOn" scope="global">
              <template #address><code>{{ cyberArk.settings.pvwaBaseUrl }}</code></template>
              <template #time>{{ cyberArk.settings.directPullTime }}</template>
            </i18n-t>
            <template v-else>{{ t('admin.dataSources.selfHostedOff') }}</template>
          </li>
        </ul>
      </template>
      <div v-if="isDirect() && directPulls" class="direct-pulls">
        <h4>{{ t('admin.dataSources.directHeading') }}</h4>
        <p v-if="scheduler" class="hint">
          <template v-if="scheduler.nextPullAt">{{ t('admin.dataSources.nextPull', { time: scheduler.nextPullAt }) }} </template>
          <template v-if="scheduler.apiStartedAt">{{ t('admin.dataSources.apiRunningSince', { time: scheduler.apiStartedAt }) }} </template>
          {{ scheduler.checkedAgo ? t('admin.dataSources.schedulerChecked', { ago: scheduler.checkedAgo }) : t('admin.dataSources.schedulerNotYet') }}
        </p>
        <p v-if="scheduler?.stale" role="alert" class="pull-banner">{{ t('admin.dataSources.schedulerStale', { ago: scheduler.staleFor }) }}</p>
        <p v-if="latestPullProblem" role="alert" class="pull-banner">{{ latestPullProblem.status === 'Rejected' ? t('admin.dataSources.bannerRejected') : t('admin.dataSources.bannerFailed') }}</p>
        <p v-if="directPulls.running" role="status">{{ runningStep ?? t('admin.dataSources.pullRunning') }}</p>
        <p v-if="directPulls.pulls.length === 0">{{ t('admin.dataSources.noPulls') }}</p>
        <table v-else>
          <thead>
            <tr><th>{{ t('admin.dataSources.pullStarted') }}</th><th>{{ t('admin.dataSources.pullBy') }}</th><th>{{ t('admin.dataSources.pullResult') }}</th><th>{{ t('admin.dataSources.pullCounts') }}</th><th></th></tr>
          </thead>
          <tbody>
            <tr v-for="p in directPulls.pulls.slice(0, 5)" :key="p.pullKey">
              <td>{{ formatRunTime(p.startedAt) }}</td>
              <td>{{ p.triggeredBy }}<template v-if="p.acceptedChange">{{ ' ' + t('admin.dataSources.pullAccepted') }}</template></td>
              <td>
                <strong :class="`outcome-${p.status}`">{{ p.status }}</strong>
                <br /><small v-if="p.message">{{ p.message }}</small>
                <template v-if="p.loadStatus">
                  <br /><small :class="`load-${p.loadStatus}`">
                    <template v-if="p.loadStatus === 'Running'">{{ t('admin.dataSources.loadRunning') }}</template>
                    <template v-else-if="p.loadStatus === 'Succeeded'">{{ t('admin.dataSources.loadSucceeded') }}</template>
                    <template v-else-if="p.loadStatus === 'Failed'">{{ t('admin.dataSources.loadFailed', { message: p.loadMessage ?? '' }) }}</template>
                    <template v-else-if="p.loadStatus === 'NotStarted'">{{ t('admin.dataSources.loadNotStarted', { message: p.loadMessage ?? '' }) }}</template>
                    <template v-else>{{ t('admin.dataSources.loadUnknown') }}</template>
                  </small>
                </template>
              </td>
              <td>
                <template v-if="p.status === 'Rejected' && p.safeCount !== null && p.baselineSafeCount !== null">{{ t('admin.dataSources.pullCountsChange', { safesBefore: formatCount(p.baselineSafeCount), safes: formatCount(p.safeCount), accountsBefore: formatCount(p.baselineAccountCount), accounts: formatCount(p.accountCount) }) }}</template>
                <template v-else-if="p.safeCount !== null">{{ t('admin.dataSources.pullCountsValue', { safes: formatCount(p.safeCount), accounts: formatCount(p.accountCount), users: formatCount(p.userCount ?? 0), groups: formatCount(p.groupCount ?? 0) }) }}</template>
              </td>
              <td><button type="button" @click="selectedPull = p">{{ t('admin.dataSources.pullDetails') }}</button></td>
            </tr>
          </tbody>
        </table>
        <p>
          <button type="button" :disabled="directPulls.running" @click="pullNow(false)">{{ t('admin.dataSources.pullNow') }}</button>
          <button v-if="directPulls.pulls[0]?.status === 'Rejected'" type="button" :disabled="directPulls.running" @click="pullNow(true)">{{ t('admin.dataSources.acceptAndPull') }}</button>
          <button v-if="directPulls.running" type="button" @click="cancelPull">{{ t('admin.dataSources.cancelPull') }}</button>
        </p>
      </div>
      <p><button type="button" @click="router.push({ name: 'admin-cyberark-sources-edit' })">{{ t('admin.dataSources.editCyberArk') }}</button></p>

      <PullDetailsDialog v-if="selectedPull" :pull="selectedPull" @close="selectedPull = null" />

      <!-- D-337: the nightly job's Import, Load and Snapshot, and what a running one is doing. -->
      <ImportLoadSection />

      <!-- D-317: AD Account Discovery is a data source too. -->
      <AdDiscoverySection />
      <!-- D-325: DNA (Discovery & Audit) workbooks. -->
      <DnaSection />

      <h3>{{ t('admin.dataSources.dataFeedsHeading') }}</h3>
      <p>
        {{ t('admin.dataSources.dataFeedsIntro') }}
      </p>
      <p v-if="status" class="feed-status" role="status">
        <template v-if="status.isRunning">{{ status.runningFeed ? t('admin.dataSources.runningFeed', { feed: status.runningFeed }) : t('admin.dataSources.running') }}</template>
        <template v-else>{{ t('admin.dataSources.nextRun', { time: formatRunTime(status.nextScheduledRun, true) }) }}</template>
        <template v-if="status.withinBusinessHours">{{ ' ' + t('admin.dataSources.businessHours') }}</template>
      </p>
      <p v-if="message" role="status">{{ message }}</p>
      <p v-if="error" role="alert">{{ error }}</p>

      <p>
        <button type="button" class="btn-primary" @click="router.push({ name: 'admin-data-feed-create' })">{{ t('admin.dataSources.newFeed') }}</button>
        <button type="button" :disabled="status?.isRunning || feeds.every(f => !f.isEnabled)" @click="run(null)">{{ t('admin.dataSources.runAll') }}</button>
      </p>

      <p v-if="feeds.length === 0">{{ t('admin.dataSources.noFeeds') }}</p>
      <table v-else>
        <thead>
          <tr><th>{{ t('admin.dataSources.order') }}</th><th>{{ t('common.name') }}</th><th>{{ t('admin.dataSources.import') }}</th><th>{{ t('admin.dataSources.file') }}</th><th>{{ t('common.enabled') }}</th><th>{{ t('admin.dataSources.schedule') }}</th><th>{{ t('admin.dataSources.lastRun') }}</th><th></th></tr>
        </thead>
        <tbody>
          <tr v-for="feed in feeds" :key="feed.dataFeedKey">
            <td>{{ feed.displayOrder }}</td>
            <td><router-link :to="{ name: 'admin-data-feed-edit', params: { dataFeedKey: feed.dataFeedKey } }">{{ feed.displayName }}</router-link></td>
            <td>{{ feedTypeLabel(feed.feedType) }}<template v-if="feed.importMappingProfileName">{{ ' ' + t('admin.dataSources.profileName', { name: feed.importMappingProfileName }) }}</template></td>
            <td><code>{{ feed.folderPath }}\{{ feed.fileNamePattern }}</code></td>
            <td>{{ feed.isEnabled ? t('admin.dataSources.yes') : t('admin.dataSources.no') }}</td>
            <!-- D-435 -->
            <td>
              {{ scheduleSummary(feed) }}
              <template v-if="feed.nextRun"><br /><small>{{ t('admin.dataSources.nextFeedRun', { time: formatRunTime(feed.nextRun, true) }) }}</small></template>
            </td>
            <td>
              <template v-if="feed.lastRun">
                <strong :class="`outcome-${feed.lastRun.outcome}`">{{ feed.lastRun.outcome }}</strong>
                {{ formatRunTime(feed.lastRun.startedAt) }}
                <br /><small>{{ feed.lastRun.summary ?? feed.lastRun.errorMessage }}</small>
              </template>
              <template v-else>{{ t('admin.dataSources.neverRun') }}</template>
            </td>
            <td>
              <button type="button" :disabled="status?.isRunning" @click="run(feed)">{{ t('admin.dataSources.runNow') }}</button>
              <button type="button" @click="remove(feed)">{{ t('common.delete') }}</button>
            </td>
          </tr>
        </tbody>
      </table>
    </template>
  </div>
</template>

<style scoped>
.outcome-Failed, .outcome-Rejected, .load-Failed, .load-NotStarted, .pull-banner { color: var(--color-error-text); }
</style>
