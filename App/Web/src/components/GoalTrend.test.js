import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'

vi.mock('vue-chartjs', async () => {
  const { defineComponent, h } = await import('vue')
  return { Line: defineComponent({ name: 'Line', props: { data: Object, options: Object }, setup: () => () => h('div', { class: 'chart-stub' }) }) }
})

import GoalTrend from './GoalTrend.vue'

// D-443: one goal on Trends: its share per snapshot, the target line to its date, and the projection.
const goal = {
  goalKey: 3, goalName: 'Payroll compliant', measure: 'Compliant', applicationKey: 7, applicationName: 'Payroll', businessUnit: null,
  targetPercent: 90, targetDate: '2027-03-01',
  progress: { snapshotDate: '2026-12-20', inScopeAccounts: 40, goalAccounts: 20, currentPercent: 50, baselineDate: '2026-11-22', baselinePercent: 40, pacePerWeek: 2.5, projectedDate: '2027-04-01', status: 'AtRisk' }
}
const series = {
  goal,
  granularity: 'day',
  points: [
    { periodStart: '2026-11-22', snapshotDate: '2026-11-22', inScopeAccounts: 40, goalAccounts: 16, percent: 40 },
    { periodStart: '2026-12-20', snapshotDate: '2026-12-20', inScopeAccounts: 40, goalAccounts: 20, percent: 50 }
  ]
}

function mockApi(body = series, status = 200) {
  globalThis.fetch = vi.fn(() => Promise.resolve({ ok: status === 200, status, json: () => Promise.resolve(body) }))
}

async function mountTrend(props = {}) {
  const wrapper = mount(GoalTrend, { props: { goalKey: '3', from: '2026-11-01', to: '2026-12-21', granularity: 'day', ...props } })
  await flushPromises()
  return wrapper
}

const day = value => Math.round(Date.UTC(...value.split('-').map((n, i) => Number(n) - (i === 1 ? 1 : 0))) / 86400000)

describe('GoalTrend.vue', () => {
  afterEach(() => vi.restoreAllMocks())

  it('loads the goal series for the range, says where it stands, and charts share, target and projection', async () => {
    mockApi()
    const wrapper = await mountTrend()
    expect(globalThis.fetch).toHaveBeenCalledWith('/api/goals/3/series?from=2026-11-01&to=2026-12-21&granularity=day')
    expect(wrapper.get('h3').text()).toBe('Goal: Payroll compliant')
    const text = wrapper.text()
    expect(text).toContain('% Compliant, Application Payroll: 90% by')
    expect(text).toContain('now 50%')
    expect(text).toContain('+2.5 pts a week')
    expect(text).toContain('projected')
    expect(wrapper.get('.goal-status').text()).toBe('At risk')

    const [actual, target, projection] = wrapper.getComponent({ name: 'Line' }).props('data').datasets
    expect(actual.data).toEqual([{ x: day('2026-11-22'), y: 40 }, { x: day('2026-12-20'), y: 50 }])
    expect(target.data).toEqual([{ x: day('2026-11-22'), y: 90 }, { x: day('2027-03-01'), y: 90 }])
    // Projected after the target date: drawn to the chart's edge (the target date), at the pace.
    expect(projection.data[0]).toEqual({ x: day('2026-12-20'), y: 50 })
    expect(projection.data[1].x).toBe(day('2027-03-01'))
    expect(projection.data[1].y).toBeCloseTo(50 + (2.5 / 7) * (day('2027-03-01') - day('2026-12-20')), 5)

    const rows = wrapper.findAll('#trends-goal-table tbody tr')
    expect(rows).toHaveLength(2)
    expect(rows[1].text()).toContain('20')
    expect(rows[1].text()).toContain('50%')
  })

  it('draws no projection for a goal already met, and says when the goal is gone', async () => {
    mockApi({ ...series, goal: { ...goal, progress: { ...goal.progress, currentPercent: 95, status: 'Met', projectedDate: null } } })
    const met = await mountTrend()
    expect(met.getComponent({ name: 'Line' }).props('data').datasets).toHaveLength(2)
    expect(met.get('.goal-status').text()).toBe('Met')

    mockApi({}, 404)
    const gone = await mountTrend()
    expect(gone.get('[role="alert"]').text()).toContain("doesn't exist")
  })
})
