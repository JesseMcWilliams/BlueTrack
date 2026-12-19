import { test, expect } from '@playwright/test'

// Read-only checks of a deployed site (playwright.live.config.js). Each test signs in with Windows first.

test.beforeEach(async ({ page }) => {
  await page.goto('/login/windows')
  await expect(page.locator('nav.top-nav')).toBeVisible({ timeout: 30000 })
})

test('signs in with Windows and About shows the version the API reports', async ({ page }) => {
  // Through the browser, which trusts the site's certificate as a user's browser does (Node may not know its CA).
  const about = await page.evaluate(async () => (await fetch('/BlueTrack/api/about')).json())
  expect(about.version).toBeTruthy()
  await page.locator('button.user-menu__button').click()
  await page.getByRole('button', { name: 'About' }).click()
  await expect(page.getByRole('dialog', { name: 'About BlueTrack' })).toContainText(`Version ${about.version}`)
})

test('Global Application Configuration has the Number and date format, with an example', async ({ page }) => {
  await page.goto('/admin/configuration')
  const input = page.locator('input[list="format-cultures"]')
  await expect(input).toBeVisible()
  await expect(page.locator('small', { hasText: /Example: .+, .+\./ })).toBeVisible()
})

test('Identity Providers has Remember each browser\'s last method', async ({ page }) => {
  await page.goto('/admin/identity-providers')
  await expect(page.getByLabel('Remember each browser\'s last method')).toBeVisible()
})

test('Platform Mapping lists the platforms', async ({ page }) => {
  await page.goto('/admin/platform-mapping')
  await expect(page.getByRole('heading', { name: 'Platform Mapping' })).toBeVisible()
  await expect(page.locator('tbody tr').first()).toBeVisible()
})

test('dates on a report are in the browser\'s format', async ({ page }) => {
  await page.goto('/reports/cpm-health')
  const rows = page.locator('tbody tr')
  await expect(page.getByRole('heading', { name: 'CPM Health' })).toBeVisible()
  if (await rows.count() > 0) {
    await expect(rows.first()).toContainText(/\d{2}\/\d{2}\/\d{4}/)
  }
  await expect(page.getByText(/\d{4}-\d{2}-\d{2}/)).toHaveCount(0)
})

test('the Audit Log shows the seals, and Verify gives a result', async ({ page }) => {
  await page.goto('/admin/audit-log')
  await expect(page.getByRole('heading', { name: 'Seals' })).toBeVisible()
  await expect(page.getByText(/events? sealed\./)).toBeVisible()
  await page.getByRole('button', { name: 'Verify' }).click()
  await expect(page.getByText(/^(Intact: .*sealed events? checked\.|Broken: these problems were found in .* sealed events\.)$/)).toBeVisible({ timeout: 120000 })
})

// 2026-12-18 features (D-408 to D-416). Read-only: nothing is saved.

test('Help opens a guide and finds sections (D-415)', async ({ page }) => {
  await page.locator('nav.top-nav').getByRole('link', { name: 'Help' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Help' })).toBeVisible()
  await expect(page.locator('.help-content h1')).toBeVisible()
  await page.getByRole('searchbox', { name: 'Search the help:' }).fill('risk score')
  await expect(page.locator('.help-results li a').first()).toBeVisible()
})

test('Admin > Risk Score has its five tabs; Algorithm shows the one in use and Scores lists items (D-414)', async ({ page }) => {
  await page.goto('/admin/risk-score')
  await expect(page.getByRole('tab')).toHaveText(['Bands', 'Defaults', 'Algorithm', 'Scores', 'Findings'])
  await page.getByRole('tab', { name: 'Algorithm' }).click()
  const algorithm = page.getByRole('group', { name: 'Algorithm' })
  await expect(algorithm).toBeVisible()
  await expect(algorithm.getByRole('radio', { checked: true })).toHaveCount(1)
  await page.getByRole('tab', { name: 'Scores' }).click()
  await expect(page.locator('tbody tr').first().or(page.getByText('Nothing found.'))).toBeVisible()
})

test('CyberArk Applications shows the risk columns, and an AppID opens its page (D-412, D-413)', async ({ page }) => {
  await page.goto('/reports/cyberark-applications')
  await expect(page.getByRole('heading', { name: 'CyberArk Applications' })).toBeVisible()
  const first = page.locator('tbody tr td:first-child a').first()
  await expect(first.or(page.getByText(/^No CyberArk Applications\./))).toBeVisible()
  if (await first.count() === 0) return
  await expect(page.locator('thead th', { hasText: 'Highest risk score' })).toBeVisible()
  await expect(page.locator('thead th', { hasText: 'Application risk score' })).toBeVisible()
  const appId = (await first.textContent()).trim()
  await first.click()
  await expect(page.getByRole('heading', { level: 2, name: appId })).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Safes it can retrieve from' })).toBeVisible()
})

test('Targets and Access Groups show Domain and Tags, with a Tag filter (D-408, D-409)', async ({ page }) => {
  await page.goto('/targets')
  await expect(page.locator('thead th', { hasText: 'Domain' })).toBeVisible()
  await expect(page.locator('thead th', { hasText: 'Tags' })).toBeVisible()
  await expect(page.getByLabel('Tag:')).toBeVisible()
  await page.goto('/access-groups')
  await expect(page.locator('thead th', { hasText: 'Tags' })).toBeVisible()
  await expect(page.getByLabel('Tag:')).toBeVisible()
})

test('the inventory import templates have the Domain and Tags columns (D-416)', async ({ page }) => {
  const [targets, groups] = await page.evaluate(async () => Promise.all([
    fetch('/BlueTrack/api/admin/risk-scoring/import/target-inventory/template').then(r => r.text()),
    fetch('/BlueTrack/api/admin/risk-scoring/import/access-group-inventory/template').then(r => r.text())
  ]))
  expect(targets).toMatch(/^TargetType,TargetName,RiskScore,Description,DiscoverySource,Domain,Tags,/)
  expect(groups.trim()).toBe('GroupName,GroupIdentifier,GroupScope,BaseRiskScore,Description,Tags')
})
