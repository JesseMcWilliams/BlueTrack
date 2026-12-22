<script setup>
// D-440: saved views of a list (Accounts, Safes, Risk Exceptions, Targets, Access Groups). A view is the list's
// address query (its filters and sort): choosing one replaces the address, and the page applies it as it does Back or
// a link. Save as a new view (shared with everyone with ShareViews), save the current filters into the chosen view,
// delete it (its owner, or an admin for a shared one), and make it the view the list opens with (the router applies it,
// router/index.js).
import { ref, computed, watch, onMounted, inject } from 'vue'
import { routeLocationKey, routerKey } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useSavedViewsStore } from '../stores/savedViews'
import { useRightsStore } from '../stores/rights'
import { confirmDelete } from '../composables/useConfirmDialog'
import { viewQueryFromRoute, routeQueryFromView, sameViewQuery } from '../utils/savedViews'

const props = defineProps({
  // The list's key: accounts, safes, risk-exceptions, targets or access-groups.
  list: { type: String, required: true },
  // D-441: the columns the list shows now (keys in order); saved with a view, and a view's columns are applied by
  // the apply-columns event.
  columns: { type: Array, default: null }
})
const emit = defineEmits(['apply-columns'])

const { t } = useI18n()
const route = inject(routeLocationKey, null)
const router = inject(routerKey, null)
const store = useSavedViewsStore()
const rights = useRightsStore()

const views = computed(() => store.viewsFor(props.list))
const myViews = computed(() => views.value.filter(v => v.isMine))
const sharedViews = computed(() => views.value.filter(v => !v.isMine))
const defaultKey = computed(() => store.defaultKeyFor(props.list))
const canShare = computed(() => rights.hasPermission('ShareViews'))

const currentQuery = computed(() => viewQueryFromRoute(route?.query))
// The view the address shows, if any (mine first).
const matching = computed(() => views.value.find(v => sameViewQuery(v.query, currentQuery.value)) ?? null)
const selectedKey = ref('')
const selected = computed(() => views.value.find(v => String(v.savedViewKey) === selectedKey.value) ?? null)
const sameColumns = view => !view.columns || !props.columns || view.columns.join() === props.columns.join()
const changed = computed(() => selected.value !== null && (!sameViewQuery(selected.value.query, currentQuery.value) || !sameColumns(selected.value)))

const saving = ref(false)
const newName = ref('')
const newShared = ref(false)
const message = ref(null)
const error = ref(null)

watch(matching, view => {
  // Keep the chosen view while its filters are being changed; show the view the address matches otherwise.
  if (view) selectedKey.value = String(view.savedViewKey)
  else if (!selected.value) selectedKey.value = ''
})

onMounted(async () => {
  try {
    await store.load(props.list)
    if (matching.value) selectedKey.value = String(matching.value.savedViewKey)
  } catch (err) {
    error.value = t('common.savedViews.loadFailed', { error: err.message })
  }
})

const optionLabel = view => {
  const name = view.isMine ? view.name : t('common.savedViews.sharedBy', { name: view.name, owner: view.ownerName ?? '?' })
  return view.savedViewKey === defaultKey.value ? t('common.savedViews.defaultMark', { name }) : name
}

function choose() {
  message.value = null
  error.value = null
  if (!selected.value || !router) return
  if (selected.value.columns) emit('apply-columns', selected.value.columns)
  router.replace({ query: routeQueryFromView(selected.value.query) })
}

async function run(action, done) {
  error.value = null
  message.value = null
  try {
    await action()
    message.value = done
  } catch (err) {
    error.value = err.message
  }
}

async function saveNew() {
  const name = newName.value.trim()
  if (!name) return
  await run(async () => {
    const view = await store.save(props.list, { name, query: currentQuery.value, columns: props.columns, isShared: canShare.value && newShared.value })
    selectedKey.value = String(view.savedViewKey)
    saving.value = false
    newName.value = ''
    newShared.value = false
  }, t('common.savedViews.saved', { name }))
}

const saveChanges = () => run(() => store.update(selected.value, { query: currentQuery.value, columns: props.columns ?? selected.value.columns }), t('common.savedViews.updated', { name: selected.value.name }))

const toggleShared = () => run(() => store.update(selected.value, { isShared: !selected.value.isShared }),
  selected.value.isShared ? t('common.savedViews.unshared', { name: selected.value.name }) : t('common.savedViews.shared', { name: selected.value.name }))

async function remove() {
  const view = selected.value
  if (!(await confirmDelete(t('common.savedViews.confirmDelete', { name: view.name })))) return
  await run(async () => {
    await store.remove(view)
    selectedKey.value = ''
  }, t('common.savedViews.deleted', { name: view.name }))
}

const toggleDefault = () => {
  const view = selected.value
  const isDefault = view.savedViewKey === defaultKey.value
  return run(() => store.setDefault(props.list, isDefault ? null : view.savedViewKey),
    isDefault ? t('common.savedViews.defaultCleared') : t('common.savedViews.defaultSet', { name: view.name }))
}
</script>

<template>
  <section class="saved-views" :aria-label="t('common.savedViews.heading')">
    <label class="field-label">
      <span class="field-label-text">{{ t('common.savedViews.label') }}</span>
      <select v-model="selectedKey" @change="choose">
        <option value="">{{ t('common.savedViews.none') }}</option>
        <optgroup v-if="myViews.length" :label="t('common.savedViews.mine')">
          <option v-for="view in myViews" :key="view.savedViewKey" :value="String(view.savedViewKey)">{{ optionLabel(view) }}</option>
        </optgroup>
        <optgroup v-if="sharedViews.length" :label="t('common.savedViews.sharedGroup')">
          <option v-for="view in sharedViews" :key="view.savedViewKey" :value="String(view.savedViewKey)">{{ optionLabel(view) }}</option>
        </optgroup>
      </select>
    </label>
    <button type="button" @click="saving = !saving">{{ t('common.savedViews.saveNew') }}</button>
    <template v-if="selected">
      <button v-if="selected.canEdit" type="button" :disabled="!changed" @click="saveChanges">{{ t('common.savedViews.saveChanges') }}</button>
      <button v-if="selected.canEdit && (selected.isShared || canShare)" type="button" @click="toggleShared">
        {{ selected.isShared ? t('common.savedViews.unshare') : t('common.savedViews.share') }}
      </button>
      <button type="button" @click="toggleDefault">
        {{ selected.savedViewKey === defaultKey ? t('common.savedViews.clearDefault') : t('common.savedViews.makeDefault') }}
      </button>
      <button v-if="selected.canEdit" type="button" @click="remove">{{ t('common.delete') }}</button>
    </template>
    <form v-if="saving" class="saved-views-form" @submit.prevent="saveNew">
      <label class="field-label">
        <span class="field-label-text">{{ t('common.savedViews.name') }}</span>
        <input v-model="newName" type="text" maxlength="100" required />
      </label>
      <label v-if="canShare"><input v-model="newShared" type="checkbox" /> {{ t('common.savedViews.shareWithEveryone') }}</label>
      <button type="submit" :disabled="!newName.trim()">{{ t('common.save') }}</button>
      <button type="button" @click="saving = false">{{ t('common.cancel') }}</button>
    </form>
    <p v-if="message" role="status">{{ message }}</p>
    <p v-if="error" role="alert" class="status-bad">{{ error }}</p>
  </section>
</template>

<style scoped>
.saved-views { display: flex; flex-wrap: wrap; gap: var(--space-2, 0.5rem); align-items: flex-end; margin-bottom: var(--space-2, 0.5rem); }
.saved-views-form { display: flex; flex-wrap: wrap; gap: var(--space-2, 0.5rem); align-items: flex-end; flex-basis: 100%; }
</style>
