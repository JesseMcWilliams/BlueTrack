<script setup>
// The approval worklist (ApproveExceptions, D-07). D-421: the shared worklist on GET /api/risk-exceptions with a fixed
// status, with the list's scope filter, sort, paging and export. D-426: status AwaitingMe, the Pending exceptions the
// signed-in user didn't request and hasn't approved.
import { useI18n } from 'vue-i18n'
import ExceptionWorklist from '../components/ExceptionWorklist.vue'

const { t } = useI18n()
</script>

<template>
  <ExceptionWorklist
    status="AwaitingMe"
    :title="t('pages.riskExceptionsApprovalWorklist.title')"
    :intro="t('pages.riskExceptionsApprovalWorklist.intro')"
    :none="t('pages.riskExceptionsApprovalWorklist.none')"
    :no-permission="t('pages.riskExceptionsApprovalWorklist.noPermission')"
    show-requested-by
    required-permission="ApproveExceptions"
  />
</template>
