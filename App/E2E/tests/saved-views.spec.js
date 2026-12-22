import { test, expect } from '@playwright/test'
import { signInAs } from './auth.js'
import { confirmDelete } from './confirmDialog.js'

// D-440: a Viewer saves the Safes list's filters as a view, makes it the default, and the list opens with it from the
// top nav; then deletes it. The view is deleted at the end even if a step fails.
test.describe('Saved views (D-440)', () => {
  test('Viewer saves a view of Safes, opens the list with it, and deletes it', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    const name = `E2E view ${Date.now()}`
    try {
      await page.goto('/safes?search=TestSafe01')
      await page.getByRole('button', { name: 'Save as new view...' }).click()
      await page.getByRole('textbox', { name: 'Name:' }).fill(name)
      // A Viewer has no ShareViews, so no Share box.
      await expect(page.getByRole('checkbox', { name: 'Share with everyone' })).toHaveCount(0)
      await page.getByRole('button', { name: 'Save', exact: true }).click()
      await expect(page.getByText(`Saved view "${name}".`)).toBeVisible()

      await page.getByRole('button', { name: 'Open the list with this view' }).click()
      await expect(page.getByText(`The list now opens with "${name}".`)).toBeVisible()

      await page.goto('/dashboard')
      await page.getByRole('navigation').getByRole('link', { name: 'Safes', exact: true }).click()
      await expect(page).toHaveURL(/\/safes\?search=TestSafe01$/)
      await expect(page.getByRole('combobox', { name: 'View:' })).toHaveValue(/\d+/)

      await page.getByRole('button', { name: 'Delete', exact: true }).click()
      await confirmDelete(page)
      await expect(page.getByText(`Deleted view "${name}".`)).toBeVisible()
    } finally {
      const list = await (await page.request.get('/api/saved-views?list=safes')).json()
      for (const view of list.views.filter(v => v.name === name)) {
        await page.request.delete(`/api/saved-views/${view.savedViewKey}`, { headers: { 'X-Requested-With': 'XMLHttpRequest' } })
      }
    }
  })
})
