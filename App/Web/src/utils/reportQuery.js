// D-220/D-444: a report page's filters and sort as its export's query. Empty, null and false values are left out;
// a list (the dashboard's filters, D-438) repeats its key. format is never part of it: the caller adds it.
export function exportQuery(params) {
  const query = new URLSearchParams()
  for (const [key, value] of Object.entries(params ?? {})) {
    if (key === 'format') continue
    if (Array.isArray(value)) value.forEach(item => query.append(key, String(item)))
    else if (value !== null && value !== undefined && value !== '' && value !== false) query.set(key, String(value))
  }
  return query
}

// D-444: how a scheduled report's schedule reads: "Daily at 07:00", "Mondays at 07:00", "Monthly on day 15 at 07:00".
export function describeSchedule(t, locale, s) {
  if (s.frequency === 'Weekly') return t('shell.scheduleReport.describeWeekly', { day: weekdayName(locale, s.runDayOfWeek), time: s.runTime })
  if (s.frequency === 'Monthly') {
    return s.runDayOfMonth === 0
      ? t('shell.scheduleReport.describeMonthlyLast', { time: s.runTime })
      : t('shell.scheduleReport.describeMonthly', { day: s.runDayOfMonth, time: s.runTime })
  }
  return t('shell.scheduleReport.describeDaily', { time: s.runTime })
}

// 0 = Sunday, as the API counts. 2026-01-04 was a Sunday.
export function weekdayName(locale, day) {
  return new Intl.DateTimeFormat(locale, { weekday: 'long' }).format(new Date(2026, 0, 4 + Number(day)))
}
