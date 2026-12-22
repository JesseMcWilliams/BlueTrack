// D-443: program goals' wording, shared by the Goals report, its edit page, Trends and the Dashboard's Goals card.
import { formatPercent, formatShortDate, numberFormat } from './formatLocale'

export const GOAL_STATUSES = ['Met', 'OnTrack', 'AtRisk', 'NotEnoughHistory', 'NoData']

// A date the API sends as yyyy-MM-dd, as a local date (not UTC midnight).
export function goalDate(value) {
  if (!value) return ''
  const [y, m, d] = String(value).slice(0, 10).split('-').map(Number)
  return formatShortDate(new Date(y, m - 1, d))
}

// 12.5 (percentage points) -> "12.5%"
export function goalPercent(value) {
  return value === null || value === undefined ? '' : formatPercent(Number(value) / 100)
}

export function goalStatusLabel(t, status) {
  switch (status) {
    case 'Met': return t('reports.goals.status.met')
    case 'OnTrack': return t('reports.goals.status.onTrack')
    case 'AtRisk': return t('reports.goals.status.atRisk')
    case 'NotEnoughHistory': return t('reports.goals.status.notEnoughHistory')
    default: return t('reports.goals.status.noData')
  }
}

// What the goal counts: "% Compliant", "At or past Managed", "Status In Progress".
export function goalMeasureText(t, goal) {
  if (goal.measure === 'Stage') return t('reports.goals.measureStage', { stage: goal.stageName ?? '' })
  if (goal.measure === 'Status') return t('reports.goals.measureStatus', { status: goal.statusName ?? '' })
  return t('reports.goals.measureCompliant')
}

// Which accounts: everything, one Application or one business unit.
export function goalScopeText(t, goal) {
  if (goal.applicationKey) return t('reports.goals.scopeApplication', { name: goal.applicationName ?? goal.applicationKey })
  if (goal.businessUnit) return t('reports.goals.scopeBusinessUnit', { name: goal.businessUnit })
  return t('reports.goals.scopeAll')
}

// "90% by 31 Mar 2027"
export function goalTargetText(t, goal) {
  return t('reports.goals.targetBy', { percent: goalPercent(goal.targetPercent), date: goalDate(goal.targetDate) })
}

// "+1.5 pts a week"
export function goalPaceText(t, progress) {
  if (progress?.pacePerWeek === null || progress?.pacePerWeek === undefined) return ''
  return t('reports.goals.pacePerWeek', { points: numberFormat({ maximumFractionDigits: 1, signDisplay: 'exceptZero' }).format(progress.pacePerWeek) })
}
