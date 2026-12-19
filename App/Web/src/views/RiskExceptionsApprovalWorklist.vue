<script setup>
// The approval worklist: every Active exception, for approvers to review, extend or revoke (ApproveExceptions, D-07).
// D-421: the shared worklist on GET /api/risk-exceptions?status=Active, with the list's scope filter, sort, paging
// and export.
import { useI18n } from 'vue-i18n'
import ExceptionWorklist from '../components/ExceptionWorklist.vue'

const { t } = useI18n()
</script>

<template>
  <ExceptionWorklist
    status="Active"
    :title="t('pages.riskExceptionsApprovalWorklist.title')"
    :intro="t('pages.riskExceptionsApprovalWorklist.intro')"
    :none="t('pages.riskExceptionsApprovalWorklist.none')"
    :no-permission="t('pages.riskExceptionsApprovalWorklist.noPermission')"
    show-approved-by
    required-permission="ApproveExceptions"
  />
</template>
