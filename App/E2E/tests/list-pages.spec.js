import { test, expect } from '@playwright/test'
import { signInAs } from './auth.js'
import { pickAccount } from './accountPicker.js'

// Layer 4: the three list/worklist pages with zero prior E2E coverage --
// AccountProgressList.vue, RiskExceptionsList.vue,
// RiskExceptionsOverdueWorklist.vue -- all confirmed genuinely built
// (D-42 stacked filters + multi-column sort, real fetch calls, real
// click-through to detail) by reading each .vue source before writing these.

test.describe('Account Progress List', () => {
  test('Viewer can load the list, filter by stage, sort a column, and click through to a detail', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/accounts')

    await expect(page.getByRole('heading', { name: 'Account Progress' })).toBeVisible()
    // .count() reads the DOM once and doesn't auto-wait like toHaveCount()
    // does -- confirmed directly after this line read 0 despite the table
    // (with all 4 synthetic accounts) rendering correctly moments later, a
    // race against the initial fetch rather than a real empty-list bug.
    // Waiting for "Loading..." to clear first, as the rest of this test
    // already does before its own filtered-row checks, avoids the race.
    await expect(page.getByText('Loading...')).toHaveCount(0)
    await expect(page.getByText(/^Could not load accounts:/)).toHaveCount(0)
    const rowCountBeforeFilter = await page.locator('tbody tr').count()
    expect(rowCountBeforeFilter).toBeGreaterThan(0)

    // Filtering is a stacked, server-side AND filter (D-42) -- assert the
    // property that holds regardless of exact row counts (every visible
    // row matches the filter), not a fixed count, since other tests in
    // this suite mutate synthetic accounts' stage/status.
    await page.getByLabel('Stage:').selectOption('Onboarded to Vault')
    await expect(page.getByText('Loading...')).toHaveCount(0)
    const filteredRows = page.locator('tbody tr')
    const filteredCount = await filteredRows.count()
    expect(filteredCount).toBeGreaterThan(0)
    // Found 2026-09-23: column index 1 is Address, not Stage -- this
    // locator has been stale against AccountProgressList.vue's real column
    // order (Username, Address, Stage, Status, ...) since at least
    // whenever Address was added before Stage, always failing (Address is
    // legitimately blank for synthetic accounts), not flaky.
    for (let i = 0; i < filteredCount; i++) {
      // D-308 added Safe after Address, so Stage is index 3.
      await expect(filteredRows.nth(i).locator('td').nth(3)).toHaveText('Onboarded to Vault')
    }
    await page.getByLabel('Stage:').selectOption('')

    // Sort: a plain click makes the column the sole ascending sort key
    // (D-92: the ARIA APG Sortable Table pattern -- a real <button> inside
    // the <th>, aria-sort on the <th> itself).
    // Found 2026-09-23: this column's label is "Username" (AccountProgressList.vue's
    // own sortable-column config), not "Account" -- always failing, not flaky.
    await page.getByRole('button', { name: /^Username/ }).click()
    await expect(page.getByRole('columnheader', { name: /Username/ })).toHaveAttribute('aria-sort', 'ascending')

    const targetRow = page.locator('tbody tr', { hasText: 'TestAccount03' })
    await expect(targetRow).toBeVisible()
    // D-92: the account name is now a real <a> (not the whole <tr>), so
    // native keyboard/AT navigation works -- click it specifically.
    await targetRow.getByRole('link', { name: 'TestAccount03' }).click()   // D-308: the row's Safe is a link too
    await expect(page).toHaveURL(/\/accounts\/\d+$/)
    await expect(page.getByRole('heading', { name: /Account Progress — TestAccount03/ })).toBeVisible()
  })
})

test.describe('Risk Exceptions List', () => {
  test('Approver sees the New Exception link', async ({ page }) => {
    await signInAs(page, 'TestUser.Approver')
    await page.goto('/exceptions')
    await expect(page.getByRole('button', { name: '+ New Exception' })).toBeVisible()
  })

  test('Viewer does not see the New Exception link', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/exceptions')
    await expect(page.getByRole('button', { name: '+ New Exception' })).toHaveCount(0)
  })

  test('Viewer can load the list, filter by status, sort a column, and click through to an exception', async ({ page }) => {
    // Self-contained Active exception fixture -- this used to rely on
    // account-progress-and-risk-exceptions.spec.js (a different file)
    // having already created one as a side effect of its own tests, a
    // fragile cross-file dependency that broke whenever execution order
    // (or that file's own tests) didn't cooperate. Found 2026-09-23: not
    // flaky in the usual sense, genuinely absent whenever the dependency
    // didn't hold. Creates its own row instead, same pattern already used
    // by that other file's "Overdue Exception Reviews worklist" test.
    await signInAs(page, 'TestUser.Approver')
    await page.goto('/exceptions/new')
    await pickAccount(page, 'TestAccount03')
    await page.getByLabel('Justification:').fill(`E2E list-pages fixture ${Date.now()}`)
    const reviewDate = new Date(Date.now() + 30 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10)
    await page.getByLabel('Review Date:').fill(reviewDate)
    await page.getByRole('button', { name: 'Create Exception' }).click()
    await expect(page.getByText('Status')).toBeVisible()

    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/exceptions')

    await expect(page.getByRole('heading', { name: 'Risk Exceptions' })).toBeVisible()
    await expect(page.getByText(/^Could not load exceptions:/)).toHaveCount(0)

    await page.getByLabel('Status:').selectOption('Active')
    await expect(page.getByText('Loading...')).toHaveCount(0)
    const activeRows = page.locator('tbody tr')
    const activeCount = await activeRows.count()
    expect(activeCount).toBeGreaterThan(0)
    for (let i = 0; i < activeCount; i++) {
      // The Justification column (D-183 added Source after it, often blank; D-426 added Approvals before it).
      await expect(activeRows.nth(i).locator('td').nth(7)).not.toHaveText('')
    }

    await page.getByRole('button', { name: /^Exception ID/ }).click()
    await expect(page.getByRole('columnheader', { name: /Exception ID/ })).toHaveAttribute('aria-sort', 'ascending')

    const firstRow = page.locator('tbody tr').first()
    await firstRow.getByRole('link').first().click()
    await expect(page).toHaveURL(/\/exceptions\/\d+$/)
  })
})

test.describe('Overdue Exception Reviews worklist', () => {
  test('Approver can load the worklist and see an exception past its review date', async ({ page }) => {
    await signInAs(page, 'TestUser.Approver')

    // Create a genuinely overdue exception (past review date) -- neither
    // RiskExceptionEdit.vue's date input nor RiskExceptionsController.Create
    // reject a past date (confirmed by reading both), matching the same
    // pattern the xUnit RiskExceptionRepositoryTests use for this exact scenario.
    await page.goto('/exceptions/new')
    await pickAccount(page, 'TestAccount03')
    // Unique per run -- RiskExceptionsController has no Delete endpoint
    // (an established pattern across this suite), so a fixed literal
    // string here collided with a leftover row from an earlier run
    // (confirmed directly: a strict-mode violation on 2 matching rows).
    const justification = `E2E overdue-review worklist fixture ${Date.now()}`
    await page.getByLabel('Justification:').fill(justification)
    const pastReviewDate = new Date(Date.now() - 5 * 24 * 60 * 60 * 1000).toISOString().slice(0, 10)
    await page.getByLabel('Review Date:').fill(pastReviewDate)
    await page.getByRole('button', { name: 'Create Exception' }).click()
    await expect(page.getByText('Status')).toBeVisible()

    await page.goto('/exceptions/overdue')
    await expect(page.getByRole('heading', { name: 'Overdue Exception Reviews' })).toBeVisible()
    await expect(page.getByText(/^Could not load exceptions:/)).toHaveCount(0)
    await expect(page.locator('tbody tr', { hasText: justification })).toBeVisible()

    const overdueRow = page.locator('tbody tr', { hasText: justification })
    await overdueRow.getByRole('link').first().click()
    await expect(page).toHaveURL(/\/exceptions\/\d+$/)
  })
})

// D-423: the Safes list, from the top nav to a Safe's page and back by the breadcrumb.
test.describe('Safes list', () => {
  test('Viewer opens Safes from the top nav, sorts by accounts, and opens a Safe', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/')
    await page.getByRole('navigation').getByRole('link', { name: 'Safes', exact: true }).click()

    await expect(page.getByRole('heading', { name: 'Safes', exact: true })).toBeVisible()
    await expect(page.getByText('Loading...')).toHaveCount(0)
    await expect(page.getByText(/^Could not load Safes:/)).toHaveCount(0)
    expect(await page.locator('tbody tr').count()).toBeGreaterThan(0)

    await page.getByRole('button', { name: /^Accounts/ }).click()
    await expect(page).toHaveURL(/sort=accountCount%3Aasc|sort=accountCount:asc/)
    await expect(page.getByText('Loading...')).toHaveCount(0)

    const first = page.locator('tbody tr').first().getByRole('link').first()
    const safeName = (await first.textContent()).trim()
    await first.click()
    await expect(page).toHaveURL(/\/safes\/\d+$/)
    await expect(page.getByText(safeName).first()).toBeVisible()

    // D-425: Next opens the list's next Safe; the breadcrumb goes back to the list as it was.
    // The first row of the sorted list has a next one whenever the list shows more than one Safe.
    const next = page.getByRole('link', { name: 'Next ›' })
    if (await next.count()) {
      const before = page.url()
      await next.click()
      await expect(page).not.toHaveURL(before)
      await expect(page.getByRole('link', { name: '‹ Previous' })).toBeVisible()
    }
    await page.locator('.breadcrumbs').getByRole('link', { name: 'Safes' }).click()
    await expect(page).toHaveURL(/\/safes\?.*sort=accountCount/)
  })
})
