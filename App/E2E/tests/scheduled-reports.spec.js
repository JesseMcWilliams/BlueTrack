import { test, expect } from '@playwright/test'
import { signInAs } from './auth.js'
import { confirmDelete } from './confirmDialog.js'

// D-444: an Analyst (ScheduleReports) schedules the Risk Score report from beside its export buttons, finds it on
// Scheduled Reports, pauses and resumes it, and deletes it. An administrator first allows the test's email domain
// (restored at the end, as is the subscription, even if a step fails). A Viewer has no Schedule... and no menu entry.
const headers = { 'X-Requested-With': 'XMLHttpRequest' }

async function setDomains(page, domains) {
  const config = await (await page.request.get('/api/admin/configuration')).json()
  const response = await page.request.put('/api/admin/configuration', { headers, data: { ...config, scheduledReportRecipientDomains: domains ?? '' } })
  expect(response.ok()).toBeTruthy()
  return config.scheduledReportRecipientDomains
}

test.describe('Scheduled reports (D-444)', () => {
  test('Analyst schedules a report, pauses and resumes it, and deletes it', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    const domainsBefore = await setDomains(page, 'bluetrack.test')
    const name = `E2E schedule ${Date.now()}`
    try {
      await signInAs(page, 'TestUser.Analyst')
      await page.goto('/reports/risk-score')
      await page.getByRole('button', { name: 'Schedule...' }).click()
      const form = page.getByRole('form', { name: 'Schedule this report' })
      await expect(form.getByRole('textbox', { name: 'Name:' })).toHaveValue('Risk Score')
      await form.getByRole('textbox', { name: 'Name:' }).fill(name)
      await form.getByLabel('Send:').selectOption('Daily')
      await form.getByRole('textbox', { name: 'Recipients:' }).fill('team@bluetrack.test')
      await form.getByRole('button', { name: 'Schedule', exact: true }).click()

      await expect(page.getByRole('status').filter({ hasText: 'Scheduled.' })).toBeVisible()
      await page.getByRole('status').getByRole('link', { name: 'Scheduled Reports' }).click()

      await expect(page).toHaveURL(/\/scheduled-reports$/)
      const row = page.getByRole('row').filter({ hasText: name })
      await expect(row).toContainText('Daily at 07:00')
      await expect(row).toContainText('team@bluetrack.test')
      await expect(row.getByRole('link', { name: 'Risk Score' })).toHaveAttribute('href', /\/reports\/risk-score/)

      await row.getByRole('button', { name: 'Pause' }).click()
      await expect(row).toContainText('Paused')
      await row.getByRole('button', { name: 'Resume' }).click()
      await expect(row.getByRole('button', { name: 'Pause' })).toBeVisible()

      await row.getByRole('button', { name: `Delete ${name}` }).click()
      await confirmDelete(page)
      await expect(page.getByRole('row').filter({ hasText: name })).toHaveCount(0)
    } finally {
      const subscriptions = await (await page.request.get('/api/report-subscriptions')).json()
      for (const s of (Array.isArray(subscriptions) ? subscriptions : []).filter(s => s.subscriptionName === name)) {
        await page.request.delete(`/api/report-subscriptions/${s.subscriptionKey}`, { headers })
      }
      await signInAs(page, 'TestUser.Admin')
      await setDomains(page, domainsBefore)
    }
  })

  test('Viewer has no Schedule... and no Scheduled Reports in the user menu', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/reports/kpi-summary')
    await expect(page.getByRole('button', { name: 'Export CSV' }).first()).toBeVisible()   // with data, the Breakdown has its own
    await expect(page.getByRole('button', { name: 'Schedule...' })).toHaveCount(0)
    await page.locator('button.user-menu__button').click()
    await expect(page.getByRole('link', { name: 'Scheduled Reports' })).toHaveCount(0)
  })
})
