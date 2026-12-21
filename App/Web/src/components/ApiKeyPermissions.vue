<script setup>
// D-428: the permissions an API key has, chosen from what its role can give a key (the role's permissions minus
// the ones a key never gets). The New API Key page starts with the role's view permissions only (read-only).
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

const { t } = useI18n()
const props = defineProps({
  // [{ appRoleKey, roleName, permissionNames }]
  roles: { type: Array, required: true },
  // [{ permissionName, description, defaultForNewKey }]
  permissions: { type: Array, required: true },
  appRoleKey: { type: Number, default: null },
  modelValue: { type: Array, required: true }
})
const emit = defineEmits(['update:modelValue'])

const available = computed(() => {
  const role = props.roles.find(r => r.appRoleKey === props.appRoleKey)
  const names = new Set(role?.permissionNames ?? [])
  return props.permissions.filter(p => names.has(p.permissionName))
})

function toggle(name, checked) {
  const next = new Set(props.modelValue)
  if (checked) next.add(name)
  else next.delete(name)
  emit('update:modelValue', available.value.map(p => p.permissionName).filter(n => next.has(n)))
}

function readOnly() {
  emit('update:modelValue', available.value.filter(p => p.defaultForNewKey).map(p => p.permissionName))
}

function all() {
  emit('update:modelValue', available.value.map(p => p.permissionName))
}
</script>

<template>
  <fieldset class="api-key-permissions" data-testid="api-key-permissions">
    <legend>{{ t('admin.apiKeyPermissions.legend') }}</legend>
    <p><small>{{ t('admin.apiKeyPermissions.hint') }}</small></p>
    <p v-if="available.length === 0" role="status">{{ t('admin.apiKeyPermissions.none') }}</p>
    <template v-else>
      <p>
        <button type="button" @click="readOnly">{{ t('admin.apiKeyPermissions.readOnly') }}</button>
        <button type="button" @click="all">{{ t('admin.apiKeyPermissions.all') }}</button>
      </p>
      <ul class="api-key-permission-list">
        <li v-for="permission in available" :key="permission.permissionName">
          <label>
            <input type="checkbox" :value="permission.permissionName" :checked="modelValue.includes(permission.permissionName)"
              @change="toggle(permission.permissionName, $event.target.checked)" />
            <code>{{ permission.permissionName }}</code>
            <template v-if="permission.description"> — {{ permission.description }}</template>
          </label>
        </li>
      </ul>
      <p v-if="modelValue.length === 0" role="alert">{{ t('admin.apiKeyPermissions.chooseOne') }}</p>
    </template>
  </fieldset>
</template>

<style scoped>
.api-key-permission-list {
  list-style: none;
  padding-left: 0;
}
</style>
