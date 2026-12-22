// D-435: a data feed's own schedule (run times and days), shared by
// DataFeedEdit.vue and DataSources.vue. The API stores times as "HH:mm,HH:mm"
// (null = the default DataFeedRunTime) and days as "Mon,Wed" (null = every day).
import { t } from '../../i18n'

/** The days in the order the page shows them, as the API names them. */
export const FEED_DAYS = ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun']

/** The most run times one feed can have (FeedSchedule.MaxFeedTimes in the API). */
export const MAX_FEED_TIMES = 24

// One literal key per day: the i18n coverage test can't see keys built at run time.
export function dayLabel(day) {
  switch (day) {
    case 'Mon': return t('admin.feedSchedule.mon')
    case 'Tue': return t('admin.feedSchedule.tue')
    case 'Wed': return t('admin.feedSchedule.wed')
    case 'Thu': return t('admin.feedSchedule.thu')
    case 'Fri': return t('admin.feedSchedule.fri')
    case 'Sat': return t('admin.feedSchedule.sat')
    case 'Sun': return t('admin.feedSchedule.sun')
    default: return day
  }
}

/** "Mon,Wed" -> ['Mon', 'Wed']; null or blank -> every day. */
export function parseDays(value) {
  if (!value) return [...FEED_DAYS]
  const names = value.split(',').map(d => d.trim().toLowerCase())
  return FEED_DAYS.filter(d => names.includes(d.toLowerCase()))
}

/** "04:00,13:00" -> ['04:00', '13:00']; null or blank -> []. */
export function parseTimes(value) {
  return value ? value.split(',').map(s => s.trim()).filter(Boolean) : []
}

/** The list's Schedule column: "04:00, 13:00 · Mon, Wed", or "Default time" for a feed without its own times. */
export function scheduleSummary(feed) {
  const times = parseTimes(feed.scheduleTimes)
  const timeText = times.length ? times.join(', ') : t('admin.feedSchedule.defaultTime')
  const days = parseDays(feed.scheduleDays)
  return days.length === FEED_DAYS.length ? timeText : `${timeText} · ${days.map(dayLabel).join(', ')}`
}

/**
 * The run times that fall inside business hours on one of the feed's days
 * (the times are "HH:mm", so they compare as text). The feed still runs at
 * them (D-435); the edit page only warns.
 */
export function timesInBusinessHours(times, days, { businessHoursStart, businessHoursEnd, businessDays } = {}) {
  if (!businessHoursStart || !businessHoursEnd || businessHoursEnd <= businessHoursStart) return []
  const workDays = parseDays(businessDays)
  if (!days.some(d => workDays.includes(d))) return []
  return [...new Set(times)].filter(time => time >= businessHoursStart && time < businessHoursEnd).sort()
}
