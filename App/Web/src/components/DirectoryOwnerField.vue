<script setup>
// D-436: an owner field -- the owner as text, and a typeahead that finds a
// person in the directory (the AD domains with Use for integration on).
// Picking a person stores them (POST /api/directory/people/select), puts
// their name in the text (and their email in `email`, where the field has
// one) and sets `personKey`, which the page saves. Typing new text drops
// the link; the server then tries to match the text to the directory in
// the background. The line below says where the owner stands: in the
// directory, disabled or gone there (no owner emails then), or text only.
import { ref, computed, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import Combobox from './Combobox.vue'

const { t } = useI18n()

const props = defineProps({
  // The field's label as shown, colon included ("Owner Name:").
  label: { type: String, required: true },
  // With an email (Applications): the email input's label; picking a person fills it, editing it drops the link.
  emailLabel: { type: String, default: null },
  inputId: { type: String, default: null },
  disabled: { type: Boolean, default: false },
  // Where the saved owner stands: Active, Disabled, NotFound, NotInDirectory, or null (no owner).
  state: { type: String, default: null },
  upn: { type: String, default: null },
  maxlength: { type: Number, default: 300 }
})
const name = defineModel('name', { type: String, default: '' })
const personKey = defineModel('personKey', { type: Number, default: null })
const email = defineModel('email', { type: String, default: undefined })

const currentState = ref(props.state)
const currentUpn = ref(props.upn)
const picked = ref(null)
const pickError = ref(null)
const failedDomains = ref([])
// Shown, not only announced: the Combobox puts a search error in a hidden live region.
const searchError = ref(null)

watch(() => [props.state, props.upn], ([state, upn]) => {
  currentState.value = state
  currentUpn.value = upn
})

// The label without its colon or required mark, for "Find ... in the directory".
const fieldName = computed(() => props.label.replace(/[\s:*]+$/, ''))

// Typing (not a pick) makes the owner text only: the link goes.
function onTypeEmail(value) {
  email.value = value
  dropLink(name.value || value)
}

function onType(value) {
  name.value = value
  dropLink(value || email.value)
}

function dropLink(text) {  personKey.value = null
  currentUpn.value = null
  currentState.value = text?.trim() ? 'NotInDirectory' : null
}

async function searchPeople(text) {
  searchError.value = null
  const response = await fetch(`/api/directory/people?search=${encodeURIComponent(text)}`)
  const body = await response.json().catch(() => null)
  if (!response.ok) {
    searchError.value = body?.error ?? t('common.requestFailed', { status: response.status })
    throw new Error(searchError.value)
  }
  if (body.noDomains) {
    searchError.value = t('common.directoryOwner.noDomains')
    throw new Error(searchError.value)
  }
  failedDomains.value = body.failedDomains ?? []
  return body.people
}

async function onPick(person) {
  if (!person) return
  pickError.value = null
  const response = await fetch('/api/directory/people/select', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ domainName: person.domainName, samAccountName: person.samAccountName })
  })
  const body = await response.json().catch(() => null)
  if (!response.ok) {
    pickError.value = body?.error ?? t('common.requestFailed', { status: response.status })
    return
  }
  name.value = body.name
  if (email.value !== undefined) email.value = body.email ?? ''
  personKey.value = body.directoryPersonKey
  currentState.value = body.directoryState
  currentUpn.value = body.userPrincipalName
  picked.value = null
}

const stateText = computed(() => {
  switch (currentState.value) {
    case 'Active': return t('common.directoryOwner.stateActive', { upn: currentUpn.value ?? '' })
    case 'Disabled': return t('common.directoryOwner.stateDisabled')
    case 'NotFound': return t('common.directoryOwner.stateNotFound')
    case 'NotInDirectory': return t('common.directoryOwner.stateNotInDirectory')
    default: return ''
  }
})
const stateWarns = computed(() => currentState.value === 'Disabled' || currentState.value === 'NotFound')
</script>

<template>
  <div class="directory-owner-field">
    <label class="field-label">
      <span class="field-label-text">{{ label }}</span>
      <input :id="inputId" :value="name" type="text" :maxlength="maxlength" :disabled="disabled" @input="onType($event.target.value)" />
    </label>
    <label v-if="emailLabel" class="field-label">
      <span class="field-label-text">{{ emailLabel }}</span>
      <input :value="email" type="email" maxlength="320" :disabled="disabled" @input="onTypeEmail($event.target.value)" />
    </label>
    <div v-if="!disabled" class="directory-owner-find">
      <Combobox
        v-model="picked"
        :label="t('common.directoryOwner.findLabel', { field: fieldName })"
        :search="searchPeople"
        :item-key="person => `${person.domainName}\\${person.samAccountName}`"
        :item-label="person => person.displayName ?? person.samAccountName"
        :placeholder="t('common.directoryOwner.findPlaceholder')"
        @select="onPick"
      >
        <template #option="{ item: person }">
          <strong>{{ person.displayName ?? person.samAccountName }}</strong>
          <span>{{ ' ' + (person.userPrincipalName ?? `${person.domainName}\\${person.samAccountName}`) }}</span>
          <template v-if="person.email"><br /><small>{{ person.email }}</small></template>
          <template v-if="!person.isEnabled"><br /><small>{{ t('common.directoryOwner.optionDisabled') }}</small></template>
        </template>
      </Combobox>
    </div>
    <small v-if="failedDomains.length" role="status">{{ t('common.directoryOwner.failedDomains', { domains: failedDomains.join(', ') }) }}</small>
    <small v-if="searchError" class="status-bad">{{ searchError }}</small>
    <p v-if="pickError" role="alert">{{ pickError }}</p>
    <small v-if="stateText" :class="{ 'status-bad': stateWarns }" class="directory-owner-state">
      <span v-if="stateWarns" aria-hidden="true">⚠ </span>{{ stateText }}
    </small>
  </div>
</template>
