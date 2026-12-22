<script setup>
// D-438 (step 14b): Compare with 7 days earlier (the default), 30 days earlier, or no comparison: the Dashboard's KPI
// card and KPI Summary. v-model is the choice ('7', '30', 'off'; utils/kpiCompare).
import { useI18n } from 'vue-i18n'

const { t } = useI18n()
const model = defineModel({ type: String, required: true })
</script>

<template>
  <label class="field-label kpi-compare">
    <span class="field-label-text">{{ t('common.kpiCompare.label') }}</span>
    <select v-model="model">
      <option value="7">{{ t('common.kpiCompare.days7') }}</option>
      <option value="30">{{ t('common.kpiCompare.days30') }}</option>
      <option value="off">{{ t('common.kpiCompare.off') }}</option>
    </select>
  </label>
</template>
