import { describe, it, expect } from 'vitest'
import { FEED_DAYS, parseDays, parseTimes, scheduleSummary, timesInBusinessHours } from './feedSchedule'

// D-435: the helpers behind a feed's schedule on Data Sources and the feed page.
describe('feedSchedule', () => {
  it('parses days in week order, and none as every day', () => {
    expect(parseDays('fri,Mon')).toEqual(['Mon', 'Fri'])
    expect(parseDays(null)).toEqual(FEED_DAYS)
    expect(parseTimes('04:00, 13:30')).toEqual(['04:00', '13:30'])
    expect(parseTimes(null)).toEqual([])
  })

  it('summarises a schedule for the list', () => {
    expect(scheduleSummary({ scheduleTimes: null, scheduleDays: null })).toBe('Default time')
    expect(scheduleSummary({ scheduleTimes: '04:00,13:30', scheduleDays: null })).toBe('04:00, 13:30')
    expect(scheduleSummary({ scheduleTimes: '04:00', scheduleDays: 'Mon,Wed' })).toBe('04:00 · Mon, Wed')
  })

  it('finds the times inside business hours, only when a run day is a business day', () => {
    const hours = { businessHoursStart: '07:00', businessHoursEnd: '18:00', businessDays: 'Mon,Tue,Wed,Thu,Fri' }
    expect(timesInBusinessHours(['04:00', '13:30', '07:00', '18:00'], ['Mon'], hours)).toEqual(['07:00', '13:30'])
    expect(timesInBusinessHours(['13:30'], ['Sat', 'Sun'], hours)).toEqual([])
    expect(timesInBusinessHours(['13:30'], ['Mon'], {})).toEqual([])
  })
})
