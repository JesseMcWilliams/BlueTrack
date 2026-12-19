import { test, expect } from '@playwright/test'
import { signInAs } from './auth.js'

// D-99/D-100: Dashboard.vue and Login.vue were both literal placeholders
// until now -- Dashboard reuses existing Reports/Risk Exceptions endpoints
// as "at a glance" summary cards; Login lists the enabled identity
// providers from the real, public GET /api/auth/providers.

test.describe('Dashboard', () => {
  test('Viewer sees the stage funnel, overdue-at-risk, and overdue-review cards, but not the ApproveExceptions-gated card', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/dashboard')

    await expect(page.getByText('Loading...')).toHaveCount(0)
    await expect(page.getByRole('heading', { name: 'Accounts by Stage' })).toBeVisible()
    await expect(page.getByRole('heading', { name: 'Overdue / At-Risk Accounts' })).toBeVisible()
    await expect(page.getByRole('heading', { name: 'Risk Exceptions Needing Attention' })).toBeVisible()
    await expect(page.getByText(/exception\(s\) past their review date/)).toBeVisible()
    await expect(page.getByText(/active exception\(s\) awaiting approval/)).toHaveCount(0)
  })

  test('Approver (who holds ApproveExceptions) also sees the active-exceptions card', async ({ page }) => {
    await signInAs(page, 'TestUser.Approver')
    await page.goto('/dashboard')

    await expect(page.getByText('Loading...')).toHaveCount(0)
    await expect(page.getByText(/active exception\(s\) awaiting approval/)).toBeVisible()
    await page.getByRole('link', { name: 'View worklist' }).last().click()
    await expect(page).toHaveURL(/\/exceptions\/approvals$/)
  })
})

// D-307: everyone with a role starts on Home.
test.describe('Home', () => {
  test('Viewer is greeted, sees the KPI funnel, and opens the Dashboard from its card', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/')

    await expect(page.getByRole('heading', { level: 1 })).toContainText('Welcome')
    await expect(page.getByRole('heading', { name: 'Key Progress Indicators' })).toBeVisible()
    await expect(page.locator('.home-funnel tbody tr')).toHaveCount(6)   // D-326: everything discovered, then the five
    await page.locator('.home-area').getByRole('link', { name: 'Dashboard' }).click()
    await expect(page).toHaveURL(/\/dashboard$/)
    await expect(page.getByRole('heading', { name: 'Accounts by Stage' })).toBeVisible()
  })
})

test.describe('Login', () => {
  test('lists the enabled identity providers from the real API, not a stub message', async ({ page }) => {
    // Deliberately not signed in first -- Login.vue's own content depends
    // only on the public GET /api/auth/providers, not on auth state.
    await page.goto('/login')

    await expect(page.getByText('Loading...')).toHaveCount(0)
    await expect(page.getByText('Provider redirect logic not yet implemented')).toHaveCount(0)
    await expect(page.getByText(/Windows Integrated.*signs in automatically/)).toBeVisible()
    await expect(page.getByText(/Dev Fake Auth.*signs in automatically/)).toBeVisible()
  })
})

// D-206: the top nav's user menu -- the user's name, Profile & Preferences, Sign out.
test.describe('User menu', () => {
  test('shows who is signed in, opens Profile & Preferences, and Sign out ends the session', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/')
    const menuButton = page.locator('button.user-menu__button')
    await expect(menuButton).toContainText('TestUser.Viewer')
    await expect(page.getByRole('link', { name: 'My Profile' })).toHaveCount(0)

    await menuButton.click()
    await page.getByRole('link', { name: 'Profile & Preferences' }).click()
    await expect(page).toHaveURL(/\/profile$/)
    await expect(page.getByRole('heading', { name: 'Profile & Preferences' })).toBeVisible()

    await menuButton.click()
    await page.getByRole('button', { name: 'Sign out' }).click()
    await expect(page).toHaveURL(/\/login\?signedOut=1$/)
    await expect(page.getByText("You're signed out.")).toBeVisible()
    await expect(page.locator('button.user-menu__button')).toHaveCount(0)
    expect((await page.request.get('/api/auth/session')).ok()).toBe(true)
    expect((await (await page.request.get('/api/auth/session')).json()).authenticated).toBe(false)
  })
})

// D-213: About in the user menu, and the top navigation's order.
test.describe('Top navigation (D-213)', () => {
  test('About shows the version; Reports, Admin and then Help are the last nav items', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/')

    // toHaveText retries: the permission-gated links appear once /api/me has answered.
    await expect(page.locator('nav.top-nav > a')).toHaveText(['Home', 'Dashboard', 'Access Groups', 'Accounts', 'Safes', 'Exceptions', 'Targets', 'Reports', 'Admin', 'Help'])

    await page.locator('button.user-menu__button').click()
    await page.getByRole('button', { name: 'About' }).click()
    const dialog = page.getByRole('dialog', { name: 'About BlueTrack' })
    await expect(dialog).toContainText(/Version \d+\.\d+\.\d+/)
    await dialog.getByRole('button', { name: 'Close' }).click()
    await expect(dialog).toHaveCount(0)
  })

  // D-415: Help searches the user guides and opens a result at its section.
  test('Help finds a section and opens the guide there', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/')
    await page.locator('nav.top-nav').getByRole('link', { name: 'Help' }).click()
    await expect(page.getByRole('heading', { level: 1, name: 'Help' })).toBeVisible()
    await expect(page.locator('.help-content h1')).toBeVisible()

    await page.getByRole('searchbox', { name: 'Search the help:' }).fill('segregation duties')
    const first = page.locator('.help-results li a').first()
    await expect(first).toBeVisible()
    await expect(page.locator('.help-results mark').first()).toBeVisible()
    await first.click()
    await expect(page).toHaveURL(/\/help\/\w+#[\w-]+$/)
    await expect(page.locator('.help-content')).toBeVisible()
  })
})
