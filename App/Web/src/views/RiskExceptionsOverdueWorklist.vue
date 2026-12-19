<script setup>
// Active exceptions past their review date (D-19). Distinct from the Reports area's Overdue/At-Risk Worklist, which is
// about account progress, not exceptions. D-421: the shared worklist on GET /api/risk-exceptions?status=Overdue,
// oldest review date first, with the list's scope filter, sort, paging and export.
import { useI18n } from 'vue-i18n'
import ExceptionWorklist from '../components/ExceptionWorklist.vue'

const { t } = useI18n()

const oldestFirst = [{ field: 'reviewDate', descending: false }]
</script>

<template>
  <ExceptionWorklist
    status="Overdue"
    :title="t('pages.riskExceptionsOverdueWorklist.title')"
    :intro="t('pages.riskExceptionsOverdueWorklist.intro')"
    :none="t('pages.riskExceptionsOverdueWorklist.none')"
    :initial-sort="oldestFirst"
  />
</template>
