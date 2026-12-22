// D-438 (step 14b): the KPI comparison with an earlier nightly snapshot (GET /api/reports/kpi-summary?compare=N).
// The choice is in the page address as `compare`: 7 days (the default, left out of the address), 30, or off.
import { numberFormat, formatShortDate } from './formatLocale'

export const COMPARE_KEY = 'compare'
export const COMPARE_CHOICES = ['7', '30', 'off']
export const COMPARE_DEFAULT = '7'

export const compareDays = choice => (choice === 'off' ? 0 : Number(choice) || 0)

// The API path with the comparison asked for (nothing added for off).
export const withCompare = (path, choice) =>
  compareDays(choice) > 0 ? `${path}${path.includes('?') ? '&' : '?'}compare=${compareDays(choice)}` : path

// The change in a ratio, in percentage points (50 for 0.25 -> 0.75); null when either side has no denominator.
export function pointsChange(numerator, denominator, earlierNumerator, earlierDenominator) {
  if (!denominator || !earlierDenominator) return null
  return (numerator / denominator - earlierNumerator / earlierDenominator) * 100
}

export const formatSignedCount = value => numberFormat({ signDisplay: 'exceptZero' }).format(value)
export const formatPoints = value => numberFormat({ signDisplay: 'exceptZero', maximumFractionDigits: 1 }).format(value)

// The snapshot's yyyy-MM-dd as that calendar day (not midnight UTC, which is the day before west of Greenwich).
export function formatSnapshotDate(value) {
  const [year, month, day] = String(value ?? '').split('-').map(Number)
  return year && month && day ? formatShortDate(new Date(year, month - 1, day)) : String(value ?? '')
}
