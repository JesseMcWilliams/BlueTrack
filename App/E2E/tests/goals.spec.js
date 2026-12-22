import { test, expect } from '@playwright/test'
import { signInAs } from './auth.js'
import { confirmDelete } from './confirmDialog.js'

// D-443: an Analyst (ManageGoals) adds a % Compliant goal, sees it on Goals, on the Dashboard's Goals card and on
// Trends, then deletes it. The goal is deleted at the end even if a step fails. A Viewer sees goals but can't add one.
test.describe('Program goals (D-443)', () => {
  test('Analyst adds a goal, follows it to the Dashboard and Trends, and deletes it', async ({ page }) => {
    await signInAs(page, 'TestUser.Analyst')
    const name = `E2E goal ${Date.now()}`
    try {
      await page.goto('/reports/goals')
      await page.getByRole('link', { name: 'New goal' }).click()
      await page.getByRole('textbox', { name: 'Name:' }).fill(name)
      await page.getByLabel('Target %:').fill('95')
      await page.getByLabel('By:').fill('2030-12-31')
      await page.getByRole('button', { name: 'Save', exact: true }).click()

      await expect(page).toHaveURL(/\/reports\/goals$/)
      const row = page.getByRole('row').filter({ hasText: name })
      await expect(row).toContainText('% Compliant')
      await expect(row).toContainText('All accounts')

      await page.goto('/dashboard')
      const card = page.locator('.dash-goals')
      await expect(card.getByRole('link', { name })).toBeVisible()
      await card.getByRole('link', { name }).click()

      await expect(page).toHaveURL(/\/reports\/trends\?goal=\d+$/)
      await expect(page.getByRole('heading', { name: `Goal: ${name}` })).toBeVisible()
      await expect(page.getByRole('combobox', { name: 'Goal:' })).not.toHaveValue('')

      await page.goto('/reports/goals')
      await page.getByRole('button', { name: `Delete ${name}` }).click()
      await confirmDelete(page)
      await expect(page.getByRole('row').filter({ hasText: name })).toHaveCount(0)
    } finally {
      const goals = await (await page.request.get('/api/goals')).json()
      for (const goal of goals.filter(g => g.goalName === name)) {
        await page.request.delete(`/api/goals/${goal.goalKey}`, { headers: { 'X-Requested-With': 'XMLHttpRequest' } })
      }
    }
  })

  test('Viewer sees the Goals report without New goal', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/reports/goals')
    await expect(page.getByRole('heading', { name: 'Goals', exact: true })).toBeVisible()
    await expect(page.getByRole('link', { name: 'New goal' })).toHaveCount(0)
  })
})
