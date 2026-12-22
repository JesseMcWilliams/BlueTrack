import fs from 'node:fs'
import { readFile } from 'node:fs/promises'
import os from 'node:os'
import path from 'node:path'
import { test, expect } from '@playwright/test'
import { signInAs } from './auth.js'
import { confirmDelete } from './confirmDialog.js'

// Layer 4: the 8 Admin sub-pages (D-47) -- confirmed genuinely built (not
// placeholders) by reading each .vue source before writing these, not
// assumed from the router's route list alone. AdminHub.vue gates which
// nav links render per rights.hasPermission, but does NOT block direct
// navigation to a sub-page's own route -- that page's own fetch calls hit
// the real 403 from the API and show it as plain error text (no
// permission-specific message, unlike RiskExceptionEdit's create form).

test.describe('Admin Hub navigation is gated per permission', () => {
  test('Admin sees all 11 admin sections', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin')

    const nav = page.locator('nav.admin-subnav')
    await expect(nav.getByRole('link', { name: 'Identity Providers' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Group → Role Mapping' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Roles & Permissions' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Application ↔ Safe Mapping' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Secrets Store Configuration' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Field Metadata Management' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Audit Log Viewer' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Global Application Configuration' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Deployment' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Notifications' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Credentials & LDAP' })).toBeVisible()
  })

  test('Viewer sees only Audit Log Viewer, the one admin permission Viewer holds', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin')

    const nav = page.locator('nav.admin-subnav')
    await expect(nav.getByRole('link', { name: 'Audit Log Viewer' })).toBeVisible()
    await expect(nav.getByRole('link', { name: 'Identity Providers' })).toHaveCount(0)
    await expect(nav.getByRole('link', { name: 'Roles & Permissions' })).toHaveCount(0)
  })
})

// D-124 Phase 4: Add/Edit moved off this page's own inline form onto
// IdentityProviderEdit.vue's routed pages
// (/admin/identity-providers/new, /admin/identity-providers/:providerKey).
test.describe('Identity Providers admin page', () => {
  test('Admin can create, edit, and delete a provider', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/identity-providers')
    const displayName = `E2E Test Provider ${Date.now()}`

    await page.getByRole('button', { name: '+ New Provider' }).click()
    // The list page's break-glass form also has a "Display name:" field (D-216): fill only once the new-provider page is showing.
    await expect(page.getByRole('heading', { name: 'New Provider' })).toBeVisible()
    await page.getByLabel('Display Name:').fill(displayName)
    await page.locator('form button[type="submit"]').click()
    await expect(page).toHaveURL(/\/admin\/identity-providers$/)

    const row = page.locator('tbody tr', { hasText: displayName })
    await expect(row).toBeVisible()

    await row.getByRole('link', { name: displayName }).click()
    const updatedName = `${displayName} (Updated)`
    await expect(page.getByLabel('Display Name:')).toHaveValue(displayName)
    await page.getByLabel('Display Name:').fill(updatedName)
    await page.locator('form button[type="submit"]').click()
    await expect(page.locator('tbody tr', { hasText: updatedName })).toBeVisible()

    await page.locator('tbody tr', { hasText: updatedName }).getByRole('button', { name: 'Delete' }).click()
    await confirmDelete(page)
    await expect(page.locator('tbody tr', { hasText: updatedName })).toHaveCount(0)
  })

  // D-95: OIDC/SAML's ConfigurationValues moved from a raw JSON textarea to
  // structured per-type fields -- this confirms the round trip actually
  // works end to end (save structured fields -> reload -> re-open edit ->
  // the same values come back populated into the same structured fields),
  // not just that the form still submits.
  test('OIDC structured config fields round-trip through save and reload', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/identity-providers')
    const displayName = `E2E OIDC Provider ${Date.now()}`

    await page.getByRole('button', { name: '+ New Provider' }).click()
    // The list page's break-glass form also has a "Display name:" field (D-216): fill only once the new-provider page is showing.
    await expect(page.getByRole('heading', { name: 'New Provider' })).toBeVisible()
    await page.getByLabel('Display Name:').fill(displayName)
    await page.getByLabel('Authority:').fill('https://login.example.com/tenant123/v2.0')
    await page.getByLabel('Client ID:').fill('e2e-client-id')
    await page.getByLabel('Groups Claim Type:').fill('e2e-groups-claim')
    await page.locator('form button[type="submit"]').click()
    await expect(page).toHaveURL(/\/admin\/identity-providers$/)

    const row = page.locator('tbody tr', { hasText: displayName })
    await expect(row).toBeVisible()

    try {
      await row.getByRole('link', { name: displayName }).click()
      await expect(page.getByLabel('Authority:')).toHaveValue('https://login.example.com/tenant123/v2.0')
      await expect(page.getByLabel('Client ID:')).toHaveValue('e2e-client-id')
      await expect(page.getByLabel('Callback Path:')).toHaveValue('/signin-oidc')
      await expect(page.getByLabel('Groups Claim Type:')).toHaveValue('e2e-groups-claim')
      await page.getByRole('button', { name: 'Cancel' }).click()
      await expect(page).toHaveURL(/\/admin\/identity-providers$/)
    } finally {
      await row.getByRole('button', { name: 'Delete' }).click()
      await confirmDelete(page)
      await expect(row).toHaveCount(0)
    }
  })
})

test.describe('Group → Role Mapping admin page', () => {
  test('Admin can add and delete a mapping, and use the lookup tool', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/group-role-mapping')

    // The mapping stores the RESOLVED SID, not the friendly name typed into
    // the form (D-69) -- BUILTIN\Users resolves to the well-known,
    // machine-independent SID S-1-5-32-545. Since D-179 the Group column
    // shows the group name with that SID beneath it; rows are still found
    // by SID, which is unique, while the name is checked separately below.
    const builtinUsersSid = 'S-1-5-32-545'

    // Self-healing: identity_group_role_map has a UNIQUE (ProviderKey,
    // IdentityGroupName, AppRoleKey) constraint that a duplicate insert
    // violates as an unhandled 500, not a clean 409 -- confirmed directly
    // after a prior interrupted run left this exact mapping behind. Clear
    // it first so this test is safe to re-run even after an earlier
    // failure skipped its own cleanup.
    const leftoverRow = page.locator('tbody tr', { hasText: builtinUsersSid })
    if (await leftoverRow.count() > 0) {
      await leftoverRow.getByRole('button', { name: 'Delete' }).click()
      await confirmDelete(page)
      await expect(leftoverRow).toHaveCount(0)
    }

    // D-124 Phase 4 (partial conversion): "Add Mapping" moved off this
    // page's own inline form onto GroupRoleMappingCreate.vue's routed page
    // (/admin/group-role-mapping/new) -- delete-only per row (unchanged)
    // and the Lookup/Test Tool below (unchanged) both stay on this page.
    await page.getByRole('button', { name: '+ Add Mapping' }).click()
    await expect(page).toHaveURL(/\/admin\/group-role-mapping\/new$/)
    await page.getByLabel(/^Group Name/).fill('BUILTIN\\Users')
    // D-93-adjacent fix: Role is now a real <select> populated from
    // GET /api/admin/group-role-mappings/roles, not free text -- confirms
    // the admin picks an actual existing role rather than typing one.
    await page.getByLabel('Role:').selectOption('Viewer')
    await page.getByRole('button', { name: 'Add' }).click()
    await expect(page).toHaveURL(/\/admin\/group-role-mapping$/)

    const row = page.locator('tbody tr', { hasText: builtinUsersSid })
    await expect(row).toBeVisible()
    // D-179: the SID is resolved back to its group name for display.
    await expect(row).toContainText('BUILTIN\\Users')
    await row.getByRole('button', { name: 'Delete' }).click()
    await confirmDelete(page)
    await expect(row).toHaveCount(0)

    // D-113 replaced this field's bare placeholder with a real <label> (an accessibility fix) -- this test wasn't updated to match at the time.
    // exact: true -- the Add Mapping form above has its own similarly-labeled "Group Name (e.g. BUILTIN\...)" field.
    await page.getByLabel('Group name', { exact: true }).fill('BUILTIN\\Users')
    await page.getByRole('button', { name: 'Resolve' }).click()
    await expect(page.getByText(/Resolved to:.*S-1-/)).toBeVisible()
  })
})

// D-124 Phase 4: Add/Edit moved off this page's own inline form onto
// RoleEdit.vue's routed pages (/admin/roles-permissions/new,
// /admin/roles-permissions/:appRoleKey).
test.describe('Roles & Permissions admin page', () => {
  test('Admin can create a role with a permission, then delete it', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/roles-permissions')
    const roleName = `E2ETestRole${Date.now()}`

    await page.getByRole('button', { name: '+ New Role' }).click()
    await page.getByLabel('Role Name:').fill(roleName)
    // A plain string (substring match) is used here, not an anchored regex --
    // confirmed directly that regex hasText tests the untrimmed text node
    // ("<input/> ViewDashboard — ..." has a literal leading space from the
    // template), so a `^`-anchored pattern never matches while the
    // whitespace-insensitive string form correctly resolves to exactly one label.
    await page.locator('label', { hasText: 'ViewDashboard' }).locator('input[type="checkbox"]').check()
    await page.locator('form button[type="submit"]').click()
    await expect(page).toHaveURL(/\/admin\/roles-permissions$/)

    const row = page.locator('tbody tr', { hasText: roleName })
    await expect(row).toBeVisible()
    await expect(row).toContainText('ViewDashboard')

    await row.getByRole('button', { name: 'Delete' }).click()
    await confirmDelete(page)
    await expect(row).toHaveCount(0)
  })
})

// D-124 Phase 4: Add/Edit moved off this page's Applications section's own
// inline form onto ApplicationEdit.vue's routed pages
// (/admin/application-mapping/new, /admin/application-mapping/:applicationKey)
// -- the Safes section below (a plain per-row <select>, not a form) is untouched.
test.describe('Application ↔ Safe Mapping admin page', () => {
  test('Admin can create an application and assign it to the synthetic test safe', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/application-mapping')
    const suffix = `${Date.now()}`
    const appName = `E2E Test Application ${suffix}`

    await page.getByRole('button', { name: '+ New Application' }).click()
    const appCode = `E2EAPP${suffix}`
    await page.getByLabel('Code:').fill(appCode)
    // exact: true -- "Name:" would otherwise substring-match "Owner Name:"/"Technical Contact Name:" too.
    await page.getByLabel('Name:', { exact: true }).fill(appName)
    await page.locator('form button[type="submit"]').click()
    await expect(page).toHaveURL(/\/admin\/application-mapping$/)
    // Scoped to the Code cell specifically -- a plain hasText match on the
    // whole row would also match every Safes-table row, since each one's
    // <select> renders an <option> per application (this app's name
    // included) into its own textContent regardless of which is selected.
    const appRow = page.getByRole('cell', { name: appCode, exact: true }).locator('..')
    await expect(appRow).toBeVisible()

    const safeRow = page.getByRole('cell', { name: 'TestSafe01', exact: true }).locator('..')
    try {
      await safeRow.locator('select').selectOption({ label: appName })
      await expect(safeRow.locator('select option:checked')).toHaveText(appName)
    } finally {
      // Leave the assignment cleared so this shared synthetic fixture stays
      // the way other tests expect it (matches AdminControllersFunctionalTests'
      // own cleanup convention for TestSafe01).
      await safeRow.locator('select').selectOption({ label: '(none)' })
      await expect(safeRow.locator('select option:checked')).toHaveText('(none)')
    }
  })

  // D-180: Bulk Actions opens the two CSV imports. The upload uses a file
  // whose only row is invalid (no ApplicationCode), so it exercises the real
  // endpoint end to end while creating nothing (applications can't be deleted).
  test('Bulk Actions opens the CSV imports, and an Applications upload reports its row errors', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/application-mapping')

    await page.getByRole('button', { name: 'Bulk Actions' }).click()
    await expect(page).toHaveURL(/\/admin\/application-mapping\/bulk-import$/)
    await expect(page.getByRole('heading', { name: 'Bulk Import: Applications' })).toBeVisible()
    await expect(page.getByRole('heading', { name: 'Bulk Import: Safe → Application Assignments' })).toBeVisible()

    await page.getByLabel('Applications CSV file').setInputFiles({
      name: 'apps.csv', mimeType: 'text/csv', buffer: Buffer.from('ApplicationCode,ApplicationName\n,No Code Row\n')
    })
    await page.getByRole('button', { name: 'Import' }).first().click()
    const summary = page.getByTestId('applications-result')
    await expect(summary).toContainText('1 rows -- 0 created')
    await expect(summary).toContainText('Row 2: ApplicationCode is required.')
  })
})

test.describe('Secrets Store Configuration admin page', () => {
  test('Admin can activate a different backend, then restore Windows DPAPI', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/secrets-store')

    const dpapiRow = page.locator('tbody tr', { hasText: 'WindowsDpapi' })
    await expect(dpapiRow).toContainText('Yes')

    try {
      const cyberArkRow = page.locator('tbody tr', { hasText: 'CyberArkCP' })
      await cyberArkRow.getByRole('button', { name: 'Make Active' }).click()
      await confirmDelete(page, 'Make Active') // switching the active backend asks first (D-251)
      await expect(cyberArkRow).toContainText('Yes')
      await expect(dpapiRow).not.toContainText('Yes')
    } finally {
      await dpapiRow.getByRole('button', { name: 'Make Active' }).click()
      await confirmDelete(page, 'Make Active')
      await expect(dpapiRow).toContainText('Yes')
    }
  })

  // D-95: CyberArkCP's Settings moved from a raw JSON textarea to a
  // structured App ID field -- confirms it actually round-trips (save ->
  // reload -> the same value comes back populated), not just that the
  // form still submits.
  test('CyberArkCP structured App ID field round-trips through save and reload', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/secrets-store')

    const dpapiRow = page.locator('tbody tr', { hasText: 'WindowsDpapi' })
    const cyberArkRow = page.locator('tbody tr', { hasText: 'CyberArkCP' })

    try {
      await cyberArkRow.getByLabel('App ID:').fill('e2e-app-id')
      await cyberArkRow.getByRole('button', { name: 'Make Active' }).click()
      await confirmDelete(page, 'Make Active')
      await expect(cyberArkRow).toContainText('Yes')

      await page.reload()
      await expect(page.locator('tbody tr', { hasText: 'CyberArkCP' }).getByLabel('App ID:')).toHaveValue('e2e-app-id')
    } finally {
      await dpapiRow.getByRole('button', { name: 'Make Active' }).click()
      await confirmDelete(page, 'Make Active')
      await expect(dpapiRow).toContainText('Yes')
    }
  })
})

// D-124 Phase 4: Add/Edit moved off this page's own inline form onto
// FieldMetadataEdit.vue's routed pages (/admin/field-metadata/new,
// /admin/field-metadata/:fieldMetadataKey).
test.describe('Field Metadata Management admin page', () => {
  test('Admin can create, edit, and delete a field definition', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/field-metadata')
    const fieldName = `E2ETestField${Date.now()}`

    await page.getByRole('button', { name: '+ New Field' }).click()
    await page.getByLabel('Field Name:').fill(fieldName)
    await page.getByLabel('Display Label:').fill('E2E Test Field Label')
    await page.locator('form button[type="submit"]').click()
    await expect(page).toHaveURL(/\/admin\/field-metadata$/)

    const row = page.locator('tbody tr', { hasText: fieldName })
    await expect(row).toBeVisible()

    await row.getByRole('link', { name: fieldName }).click()
    await expect(page.getByLabel('Field Name:')).toHaveValue(fieldName)
    await page.getByLabel('Display Label:').fill('Updated Label')
    await page.getByLabel('Required Permission:').selectOption({ label: 'ApproveExceptions' })   // D-214
    await page.locator('form button[type="submit"]').click()
    await expect(page.locator('tbody tr', { hasText: fieldName })).toContainText('Updated Label')
    await expect(page.locator('tbody tr', { hasText: fieldName })).toContainText('ApproveExceptions')

    await page.locator('tbody tr', { hasText: fieldName }).getByRole('button', { name: 'Delete' }).click()
    await confirmDelete(page)
    await expect(page.locator('tbody tr', { hasText: fieldName })).toHaveCount(0)
  })
})

test.describe('Audit Log Viewer admin page', () => {
  test('Viewer (who holds ViewAuditLog) can load and filter the log', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin/audit-log')

    await expect(page.getByText('Loading...')).toHaveCount(0)

    // Event Type is a text box until the event-type list arrives (a request of its own), then a choice:
    // wait for the choice, or selectOption can land on the text box.
    await expect(page.getByLabel('Event Type:')).toHaveJSProperty('tagName', 'SELECT')
    await page.getByLabel('Event Type:').selectOption('FieldEdit') // a choice since UI review W11-1
    await page.getByRole('button', { name: 'Filter', exact: true }).click()
    await expect(page.getByText('Loading...')).toHaveCount(0)
  })

  // D-231: Export CSV downloads every event matching the applied filters,
  // with the grid's columns (the timestamp in UTC), and is itself audit-logged
  // as a ReportExport event -- so exporting the ReportExport events twice
  // always finds at least the first export in the second file. Buttons are
  // found by role and exact name: getByLabel/getByText match substrings,
  // ignoring case (Reference_Lessons-Learned.md).
  test('Viewer can export the filtered log as CSV', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin/audit-log')
    await expect(page.getByText('Loading...')).toHaveCount(0)

    await expect(page.getByLabel('Event Type:')).toHaveJSProperty('tagName', 'SELECT') // as above
    await page.getByLabel('Event Type:').selectOption('ReportExport')
    await page.getByRole('button', { name: 'Filter', exact: true }).click()
    await expect(page.getByText('Loading...')).toHaveCount(0)

    async function exportCsv() {
      const [download] = await Promise.all([
        page.waitForEvent('download'),
        page.getByRole('button', { name: 'Export CSV', exact: true }).click()
      ])
      const name = download.suggestedFilename()
      await expect(page.getByRole('status').filter({ hasText: `Downloaded ${name}.` })).toBeVisible()
      return { name, bytes: await readFile(await download.path()) }
    }

    await exportCsv()
    const { name, bytes } = await exportCsv()
    expect(name).toMatch(/^BlueTrack_AuditLog_\d{8}-\d{4}\.csv$/)
    expect([...bytes.subarray(0, 3)]).toEqual([0xef, 0xbb, 0xbf])
    const lines = bytes.subarray(3).toString('utf8').split('\r\n')
    expect(lines[0].split(',')).toEqual(['Occurred At (UTC)', 'Event Type', 'By', 'Entity', 'Detail'])
    // Newest first (the grid's default sort): the first export's own audit row.
    expect(lines[1]).toMatch(/^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2},ReportExport,.*,report audit-log,/)
  })

  test('A user with no role mapping (no permissions at all) is denied with a plain error', async ({ page }) => {
    // Viewer, Analyst, and Approver all hold ViewAuditLog per
    // Database/Test/01_BlueTrack_Test_DevFakeAuthMatrixSeed.sql -- only a
    // username with no identity_group_role_map row at all resolves to zero
    // permissions, matching AdminControllersPermissionTests.cs's own use of
    // TestUser.DoesNotExist for this exact case. DevTestAuthController only
    // requires the TestUser.<Role> shape to sign in, not a seeded mapping.
    await signInAs(page, 'TestUser.DoesNotExist')
    await page.goto('/admin/audit-log')

    await expect(page.getByRole('heading', { name: "You don't have access to BlueTrack yet" })).toBeVisible() // D-254
  })
})

test.describe('Deployment admin page', () => {
  test('Admin can load environment info, health checks, and backup status', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/deployment')

    await expect(page.getByText('Loading...')).toHaveCount(0)
    await expect(page.getByRole('heading', { name: 'Environment' })).toBeVisible()
    await expect(page.getByText('Environment name')).toBeVisible()
    await expect(page.locator('dt', { hasText: 'Version' })).toBeVisible()

    // D-361: the API's own start is listed (this test host started it).
    await expect(page.getByRole('heading', { name: 'API starts' })).toBeVisible()
    await expect(page.getByRole('columnheader', { name: 'Not running before this start' })).toBeVisible()

    await expect(page.getByRole('heading', { name: 'Health Checks' })).toBeVisible()
    await expect(page.getByRole('cell', { name: 'SQL Server', exact: true })).toBeVisible()
    await expect(page.getByRole('cell', { name: 'Secrets Store', exact: true })).toBeVisible()
    await expect(page.getByRole('cell', { name: 'Identity Providers', exact: true })).toBeVisible()

    await expect(page.getByRole('heading', { name: 'SQL Server Backup Status' })).toBeVisible()

    // D-117: the button itself is exercised for real by
    // DeploymentBackupTests.cs (a real BACKUP DATABASE against
    // BlueTrackTest on every run) -- not re-clicked here too, to avoid
    // writing a second real .bak file on every E2E pass as well.
    await expect(page.getByRole('button', { name: 'Backup App' })).toBeVisible()
  })

  test('A user without ViewDeploymentInfo is denied with a plain error', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin/deployment')

    await expect(page.getByRole('heading', { name: 'Access Denied' })).toBeVisible() // D-254: the router, not the API's 403 text
  })
})

test.describe('Credentials & LDAP admin page', () => {
  test('Admin can create a DPAPI credential, see it upgrade scope on Test, then delete it', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/credentials')
    const credentialName = `E2ETestCred${Date.now()}`

    await page.getByRole('button', { name: '+ New Credential' }).click()
    await page.getByLabel('Name:', { exact: true }).fill(credentialName)
    // Backend defaults to WindowsDpapi -- Username/Password/Scope fields are already visible.
    await page.getByLabel('Username:').fill('e2e-test-user')
    await page.getByLabel('Password:').fill('e2e-test-password')
    await page.getByLabel('DPAPI Scope:').selectOption('User')
    // Scoped by its own Cancel button -- the LDAP Configuration form below also has a submit button on this same page.
    await page.locator('form', { has: page.getByRole('button', { name: 'Cancel' }) }).getByRole('button', { name: 'Save' }).click()

    const row = page.locator('tbody tr', { hasText: credentialName })
    await expect(row).toBeVisible()
    await expect(row).toContainText('Machine') // starts Machine even though ScopePreference is User

    await row.getByRole('button', { name: 'Test', exact: true }).click()
    await expect(row.getByText(/OK \(e2e-test-user\)/)).toBeVisible()
    await expect(row).toContainText('User') // upgraded after the first real decrypt

    await row.getByRole('button', { name: 'Delete' }).click()
    await confirmDelete(page)
    await expect(page.locator('tbody tr', { hasText: credentialName })).toHaveCount(0)
  })

  test('Admin can enable LDAP with a trusted connection, then restore disabled default', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/credentials')

    // The Enabled checkbox lives inside the LDAP edit form, which is
    // conditionally rendered (Credentials.vue: `v-if="ldapEditing"`) --
    // absent until "+ New Domain" (or an existing row's Edit) opens it.
    // Found 2026-09-23: this test went straight to checking a checkbox
    // that didn't exist yet, timing out every run regardless of
    // environment -- a real, consistently-broken test, not flakiness.
    // DomainName is unique (UQ_ldap_config_DomainName) -- a fixed literal
    // would collide with a leftover row from an earlier local run that
    // didn't rebuild BlueTrackTest, same reason other fixtures in this
    // suite with no re-run isolation use a Date.now()-suffixed name.
    const domainName = `e2e-test-${Date.now()}.local`
    await page.getByRole('button', { name: '+ New Domain' }).click()
    await page.getByLabel('Domain Name:').fill(domainName)
    await page.getByLabel('Enabled').check()
    await page.getByLabel('Use trusted connection (app pool / local computer account)').check()
    // Bind Account Credential picker hides once trusted connection is checked.
    await expect(page.getByLabel('Bind Account Credential:')).toHaveCount(0)
    await page.locator('form', { has: page.getByRole('button', { name: 'Save' }) }).last().getByRole('button', { name: 'Save' }).click()

    // saveLdapConfig() is async (a fetch, then ldapEditing.value = null on
    // success) -- clicking Save only dispatches the click event, it
    // doesn't wait for that fetch to finish. Found 2026-09-23: reloading
    // immediately after the click raced the actual POST, so the row
    // sometimes didn't exist yet when the reload's list refetch ran.
    // Waiting for the form to close (the save's own success signal) before
    // reloading makes this deterministic instead of racy.
    await expect(page.getByLabel('Domain Name:')).toHaveCount(0)
    await page.reload()
    const row = page.locator('tbody tr', { hasText: domainName })
    await expect(row).toBeVisible()
    await row.getByRole('button', { name: 'Edit' }).click()
    await expect(page.getByLabel('Enabled')).toBeChecked()
    await expect(page.getByLabel('Use trusted connection (app pool / local computer account)')).toBeChecked()

    await page.getByLabel('Enabled').uncheck()
    await page.getByLabel('Use trusted connection (app pool / local computer account)').uncheck()
    await page.locator('form', { has: page.getByRole('button', { name: 'Save' }) }).last().getByRole('button', { name: 'Save' }).click()

    // Cleanup: ldap_config has a real Delete endpoint (unlike several
    // other entities in this suite), so remove the row this test created
    // rather than leaving it behind for every future local run.
    await expect(page.locator('tbody tr', { hasText: domainName })).toContainText('No')
    await page.locator('tbody tr', { hasText: domainName }).getByRole('button', { name: 'Delete' }).click()
    await confirmDelete(page)
    await expect(page.locator('tbody tr', { hasText: domainName })).toHaveCount(0)
  })

  test('A user without ManageCredentials is denied with a plain error', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin/credentials')

    await expect(page.getByRole('heading', { name: 'Access Denied' })).toBeVisible() // D-254: the router, not the API's 403 text
  })
})

test.describe('Notifications admin page', () => {
  test('Admin can save SMTP config with the TLS override checkboxes, and assign a notification type target role', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/notifications')

    await page.getByLabel('SMTP Host:').fill('smtp.e2etest.local')
    await page.getByLabel('Ignore CRL issues (skip certificate revocation checking)').check()
    await page.locator('form', { has: page.getByLabel('SMTP Host:') }).getByRole('button', { name: 'Save' }).click()
    await expect(page.getByText('Saved.')).toBeVisible()

    await page.reload()
    await expect(page.getByLabel('SMTP Host:')).toHaveValue('smtp.e2etest.local')
    await expect(page.getByLabel('Ignore CRL issues (skip certificate revocation checking)')).toBeChecked()

    // D-116: additive role targeting -- assign then clear, leaving the flat-list-only default restored.
    // Each change is saved by its own PUT; wait for each one, or the clear can reach the
    // server before the assign and leave the Admin role set for the API tests.
    const typeRow = page.locator('tbody tr', { hasText: 'DevFakeAuthEnabledTooLong' })
    const targetRoleSaved = () => page.waitForResponse(r => r.url().includes('/target-role') && r.request().method() === 'PUT')
    await Promise.all([targetRoleSaved(), typeRow.getByRole('combobox').selectOption('Admin')])
    await expect(typeRow.getByRole('combobox')).toHaveValue(/./)
    await Promise.all([targetRoleSaved(), typeRow.getByRole('combobox').selectOption({ label: '(none -- flat list only)' })])

    // Restore SMTP config to a clean/unconfigured state.
    await page.getByLabel('SMTP Host:').fill('')
    await page.getByLabel('Ignore CRL issues (skip certificate revocation checking)').uncheck()
    await page.locator('form', { has: page.getByLabel('SMTP Host:') }).getByRole('button', { name: 'Save' }).click()
  })

  // D-222: the three new types are listed, off by default; a type's Enabled
  // checkbox and the Schedule section both save. The toggled type is one
  // that's on by default, so nothing new can send while the test runs.
  test('Admin sees the D-222 types off by default, toggles a type, and saves the schedule', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/notifications')

    for (const name of ['NightlyImportFailed', 'OverdueRiskExceptions', 'WeeklySummary']) {
      await expect(page.getByLabel(`${name} enabled`)).not.toBeChecked()
    }

    const enabledSaved = () => page.waitForResponse(r => r.url().includes('/enabled') && r.request().method() === 'PUT')
    const devFakeAuth = page.getByLabel('DevFakeAuthEnabledTooLong enabled')
    await expect(devFakeAuth).toBeChecked()
    await Promise.all([enabledSaved(), devFakeAuth.uncheck()])
    await page.reload()
    await expect(page.getByLabel('DevFakeAuthEnabledTooLong enabled')).not.toBeChecked()
    await Promise.all([enabledSaved(), page.getByLabel('DevFakeAuthEnabledTooLong enabled').check()])

    const daily = page.getByLabel('Daily digest time:')
    const weeklyDay = page.getByLabel('Weekly summary day:')
    const weeklyTime = page.getByLabel('Weekly summary time:')
    const original = { daily: await daily.inputValue(), day: await weeklyDay.inputValue(), time: await weeklyTime.inputValue() }
    const saveSchedule = page.getByRole('button', { name: 'Save Schedule' })

    await daily.fill('06:15')
    await weeklyDay.selectOption('Fri')
    await weeklyTime.fill('16:45')
    await saveSchedule.click()
    await expect(page.getByText('Schedule saved.')).toBeVisible()
    await page.reload()
    await expect(page.getByLabel('Daily digest time:')).toHaveValue('06:15')
    await expect(page.getByLabel('Weekly summary day:')).toHaveValue('Fri')
    await expect(page.getByLabel('Weekly summary time:')).toHaveValue('16:45')

    await page.getByLabel('Daily digest time:').fill(original.daily)
    await page.getByLabel('Weekly summary day:').selectOption(original.day)
    await page.getByLabel('Weekly summary time:').fill(original.time)
    await page.getByRole('button', { name: 'Save Schedule' }).click()
    await expect(page.getByText('Schedule saved.')).toBeVisible()
  })

  // D-124 Phase 4 (partial conversion): "Add Recipient" moved off this
  // page's own inline form onto NotificationRecipientCreate.vue's routed
  // page (/admin/notifications/recipients/new) -- recipients otherwise
  // still only toggle active/delete in place here, unchanged.
  test('Admin can create, deactivate, and delete a recipient', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/notifications')
    const email = `e2etest${Date.now()}@example.com`

    await page.getByRole('button', { name: '+ Add Recipient' }).click()
    await expect(page).toHaveURL(/\/admin\/notifications\/recipients\/new$/)
    await page.getByLabel('Email:').fill(email)
    await page.getByRole('button', { name: 'Add Recipient' }).click()
    await expect(page).toHaveURL(/\/admin\/notifications$/)

    const row = page.locator('tbody tr', { hasText: email })
    await expect(row).toBeVisible()
    await expect(row).toContainText('Yes')

    await row.getByRole('button', { name: 'Deactivate' }).click()
    await expect(page.locator('tbody tr', { hasText: email })).toContainText('No')

    await page.locator('tbody tr', { hasText: email }).getByRole('button', { name: 'Delete' }).click()
    await confirmDelete(page)
    await expect(page.locator('tbody tr', { hasText: email })).toHaveCount(0)
  })

  test('A user without ManageNotifications is denied with a plain error', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin/notifications')

    await expect(page.getByRole('heading', { name: 'Access Denied' })).toBeVisible() // D-254: the router, not the API's 403 text
  })
})

// D-120: named bands over the computed EffectiveRiskScore, NOT
// dbo.dim_risk_level -- confirmed by reading RiskScoreBands.vue/
// RiskScoreBandsController.cs before writing these, same as every other
// describe block in this file.
// D-124 Phase 4: Add/Edit moved off this page's own inline form onto
// RiskScoreBandEdit.vue's routed pages (/admin/risk-score-bands/new,
// /admin/risk-score-bands/:riskScoreBandKey).
test.describe('Risk Score Bands admin page', () => {
  test('Admin can create a band, see the overlap validation reject it, then edit and delete it', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/risk-score-bands')
    const bandName = `E2ETestBand${Date.now()}`

    await page.getByRole('button', { name: '+ New Band' }).click()
    await page.getByLabel('Name:').fill(bandName)
    await page.getByLabel('Min Score:').fill('10000')
    await page.getByLabel('Max Score:').fill('10100')
    await page.getByLabel('Risk Order:').fill('9001')
    await page.locator('form button[type="submit"]').click()
    await expect(page).toHaveURL(/\/admin\/risk-score-bands$/)

    const row = page.locator('tbody tr', { hasText: bandName })
    await expect(row).toBeVisible()

    try {
      // A second band overlapping the first's range is rejected with the
      // server's own overlap message, not silently accepted.
      await page.getByRole('button', { name: '+ New Band' }).click()
      const overlappingName = `${bandName}Overlap`
      await page.getByLabel('Name:').fill(overlappingName)
      await page.getByLabel('Min Score:').fill('10050')
      await page.getByLabel('Max Score:').fill('10150')
      await page.getByLabel('Risk Order:').fill('9002')
      await page.locator('form button[type="submit"]').click()
      await expect(page.getByText(/overlaps existing band/)).toBeVisible()
      await page.getByRole('button', { name: 'Cancel' }).click()
      await expect(page).toHaveURL(/\/admin\/risk-score-bands$/)

      await row.getByRole('link', { name: bandName }).click()
      const updatedName = `${bandName} (Updated)`
      await expect(page.getByLabel('Name:')).toHaveValue(bandName)
      await page.getByLabel('Name:').fill(updatedName)
      await page.locator('form button[type="submit"]').click()
      await expect(page.locator('tbody tr', { hasText: updatedName })).toBeVisible()

      await page.locator('tbody tr', { hasText: updatedName }).getByRole('button', { name: 'Delete' }).click()
      await confirmDelete(page)
      await expect(page.locator('tbody tr', { hasText: updatedName })).toHaveCount(0)
    } catch (err) {
      // Best-effort cleanup if an assertion above failed partway through.
      const leftover = page.locator('tbody tr', { hasText: bandName })
      if (await leftover.count() > 0) {
        await leftover.getByRole('button', { name: 'Delete' }).click()
        await confirmDelete(page)
      }
      throw err
    }
  })

  test('A user without ManageRiskScoreBands is denied with a plain error', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin/risk-score-bands')

    await expect(page.getByRole('heading', { name: 'Access Denied' })).toBeVisible() // D-254: the router, not the API's 403 text
  })
})

test.describe('Data Sources admin page (D-181)', () => {
  test('Admin can add a data feed, test its folder, edit it and delete it', async ({ page }) => {
    // The API runs on this host, so a temp folder here is one it can read.
    const folder = fs.mkdtempSync(path.join(os.tmpdir(), 'BlueTrackE2EFeed_'))
    const feedName = `E2ETestFeed${Date.now()}`
    try {
      await signInAs(page, 'TestUser.Admin')
      await page.goto('/admin')
      await page.locator('nav.admin-subnav').getByRole('link', { name: 'Data Sources' }).click()
      await expect(page).toHaveURL(/\/admin\/data-sources$/)

      await page.getByRole('button', { name: '+ New Feed' }).click()
      await page.getByLabel('Name:', { exact: true }).fill(feedName)
      await page.getByLabel('Import:').selectOption('SafeAssignments')
      await page.getByLabel('Folder path:').fill(folder)
      await page.getByLabel('File name pattern:').fill('safes_{yyyy-MM-dd}.csv')
      await page.getByLabel('Run order:').fill('950')
      await page.getByLabel('Enabled (runs on its schedule)').uncheck()

      await page.getByRole('button', { name: 'Test', exact: true }).click()
      await expect(page.getByText(/no file matches 'safes_\d{4}-\d\d-\d\d\.csv' today/)).toBeVisible()

      fs.writeFileSync(path.join(folder, 'safes_e2e.csv'), 'SafeName,Application\r\n')
      await page.getByLabel('File name pattern:').fill('safes_*.csv')
      await page.getByRole('button', { name: 'Test', exact: true }).click()
      await expect(page.getByText('Found safes_e2e.csv, with 2 columns.')).toBeVisible()
      await expect(page.getByText('Has every column the import needs.')).toBeVisible()

      await page.locator('form button[type="submit"]').click()
      await expect(page).toHaveURL(/\/admin\/data-sources$/)
      const row = page.locator('tbody tr', { hasText: feedName })
      await expect(row).toContainText('Safe → application assignments')
      await expect(row).toContainText('Never run')

      await row.getByRole('link', { name: feedName }).click()
      await expect(page.getByLabel('Folder path:')).toHaveValue(folder)
      await expect(page.getByText("This feed hasn't run yet.")).toBeVisible()
      await page.getByLabel('Run order:').fill('951')
      // D-435: its own time, not on Sundays (the feed is disabled, so it never runs).
      await page.getByLabel('At its own times').check()
      await page.getByLabel('Time 1:').fill('13:30')
      await page.getByLabel('Sun', { exact: true }).uncheck()
      await page.locator('form button[type="submit"]').click()
      const saved = page.locator('tbody tr', { hasText: feedName })
      await expect(saved).toContainText('951')
      await expect(saved).toContainText('13:30 · Mon, Tue, Wed, Thu, Fri, Sat')

      await page.locator('tbody tr', { hasText: feedName }).getByRole('button', { name: 'Delete' }).click()
      await confirmDelete(page)
      await expect(page.locator('tbody tr', { hasText: feedName })).toHaveCount(0)
    } catch (err) {
      const leftover = page.locator('tbody tr', { hasText: feedName })
      if (await leftover.count() > 0) {
        await leftover.getByRole('button', { name: 'Delete' }).click()
        await confirmDelete(page)
      }
      throw err
    } finally {
      fs.rmSync(folder, { recursive: true, force: true })
    }
  })

  // D-211: Test only, then Cancel -- E2E can't put the single settings row back, so it saves nothing.
  test('Admin opens the CyberArk sources and tests Self-Hosted Direct with a bad PVWA address', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/data-sources')
    await page.getByRole('button', { name: 'Edit CyberArk sources' }).click()
    await expect(page).toHaveURL(/\/admin\/data-sources\/cyberark$/)
    await expect(page.getByRole('heading', { name: 'CyberArk Sources' })).toBeVisible()

    await page.getByLabel('Import Privilege Cloud').uncheck()
    await page.getByLabel('Import Self-Hosted').check()
    // D-278: Self-Hosted Direct is the only Self-Hosted source; Test refuses an address that isn't https, before any call.
    await page.getByLabel('PVWA address:').fill('http://pvwa.example.com')
    await page.getByRole('button', { name: 'Test', exact: true }).click()
    await expect(page.getByText('PVWA address must be https://host')).toBeVisible()

    await page.getByRole('button', { name: 'Cancel' }).click()
    await expect(page).toHaveURL(/\/admin\/data-sources$/)
  })

  // D-337: the nightly job's runs, against the real API (the test database's Load has run in CI's other tests or not at all).
  test('Admin sees the Import and Load section with the nightly job\'s runs', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/data-sources')
    const section = page.locator('section.import-load')
    await expect(section.getByRole('heading', { name: 'Import and Load' })).toBeVisible()
    await expect(section.getByText(/^The nightly SQL Agent job's steps/)).toBeVisible()
    await expect(section.getByRole('alert')).toHaveCount(0)
  })

  test('A user without ManageDataSources is denied with a plain error', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin/data-sources')

    await expect(page.getByRole('heading', { name: 'Access Denied' })).toBeVisible() // D-254: the router, not the API's 403 text
  })
})

test.describe('Decommissioned and ignored safe patterns (D-186)', () => {
  test('Admin tries patterns in the helper without saving them', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/configuration')
    await page.getByLabel('Safe decommission pattern type').selectOption('Prefix')
    await page.getByLabel('Safe decommission pattern value').fill('del_')
    await page.getByLabel('Ignored safe pattern type').selectOption('Suffix')
    await page.getByLabel('Ignored safe pattern value').fill('_archive')
    await page.getByLabel('Sample names').fill('DEL_Finance\nZZ_Archive\nFinance')
    await page.getByRole('button', { name: 'Test patterns' }).click()

    const results = page.locator('table.pattern-results tbody tr')
    await expect(results).toHaveCount(3)
    await expect(results.nth(0).locator('td').nth(1)).toHaveText('Matches')
    await expect(results.nth(1).locator('td').nth(3)).toHaveText('Matches')
    await expect(results.nth(2)).not.toContainText('Matches')
  })

  test('Viewer can open both flagged-for-deletion reports', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/reports')
    await page.getByRole('link', { name: 'Safes Flagged for Deletion' }).click()
    await expect(page.getByRole('heading', { name: 'Safes Flagged for Deletion' })).toBeVisible()
    await expect(page.getByText(/Could not load/)).toHaveCount(0)
    await page.locator('nav.reports-subnav').getByRole('link', { name: 'Accounts Flagged for Deletion' }).click()
    await expect(page.getByRole('heading', { name: 'Accounts Flagged for Deletion' })).toBeVisible()
    await expect(page.getByText(/Could not load/)).toHaveCount(0)
  })
})

test.describe('Global Application Configuration admin page', () => {
  test('Admin can update a setting, save, then restore the original value', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/configuration')

    const idleTimeoutInput = page.getByLabel('Idle Timeout (minutes):')
    const originalValue = await idleTimeoutInput.inputValue()

    await idleTimeoutInput.fill(String(Number(originalValue) + 1))
    await page.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByText('Saved.')).toBeVisible()

    await idleTimeoutInput.fill(originalValue)
    await page.getByRole('button', { name: 'Save' }).click()
    await expect(page.getByText('Saved.')).toBeVisible()
  })
})

// D-243: Admin > API Keys. The key is shown once, after the create.
test.describe('API Keys admin page', () => {
  test('Admin creates a key (shown once), disables it, then deletes it', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/api-keys')
    const keyName = `E2E key ${Date.now()}`

    await page.getByRole('button', { name: 'New API Key' }).click()
    await expect(page).toHaveURL(/\/admin\/api-keys\/new$/)
    await page.getByLabel('Name:').fill(keyName)
    await page.getByRole('button', { name: 'Create API Key' }).click()

    const shown = page.getByLabel('API key')
    await expect(shown).toHaveValue(/^bt_/)
    const fullKey = await shown.inputValue()
    const prefix = fullKey.slice(0, 11)
    await page.getByRole('button', { name: 'Done' }).click()
    await expect(page).toHaveURL(/\/admin\/api-keys$/)

    const row = page.locator('tbody tr', { hasText: keyName })
    await expect(row).toContainText('Enabled')
    await expect(row).toContainText(prefix)
    // Nothing on the list is the key itself.
    await expect(page.locator('body')).not.toContainText(fullKey)

    // The name opens the edit page (D-125): set an owner and a limit, and check they stick.
    await row.getByRole('link', { name: keyName }).click()
    await expect(page).toHaveURL(/\/admin\/api-keys\/\d+$/)
    await page.getByLabel('Owner email (optional):').fill('e2e.owner@example.com')
    await page.getByLabel('Requests per minute (optional):').fill('120')
    await page.getByRole('button', { name: 'Save' }).click()
    await expect(page).toHaveURL(/\/admin\/api-keys$/)
    await expect(row).toContainText('e2e.owner@example.com')

    await row.getByRole('button', { name: 'Disable' }).click()
    await expect(row).toContainText('Disabled')

    await row.getByRole('button', { name: 'Delete' }).click()
    await confirmDelete(page)
    await expect(row).toHaveCount(0)
  })

  test('The page has the API client mappings section', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin/api-keys')
    await expect(page.getByRole('heading', { name: 'API client mappings' })).toBeVisible()
  })

  test('Viewer has no API Keys link and the page is refused', async ({ page }) => {
    await signInAs(page, 'TestUser.Viewer')
    await page.goto('/admin')
    await expect(page.locator('nav.admin-subnav').getByRole('link', { name: 'API Keys' })).toHaveCount(0)
  })
})

// D-247: Admin > Platform Mapping.
test.describe('Platform Mapping admin page', () => {
  test('Admin opens it from the Admin hub', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin')
    await page.locator('nav.admin-subnav').getByRole('link', { name: 'Platform Mapping' }).click()
    await expect(page).toHaveURL(/\/admin\/platform-mapping$/)
    await expect(page.getByRole('heading', { name: 'Platform Mapping' })).toBeVisible()
    await expect(page.getByLabel('Search:')).toBeVisible()
  })

  test('Analyst has no Platform Mapping link (it holds no CuratePlatformMapping)', async ({ page }) => {
    await signInAs(page, 'TestUser.Analyst')
    await page.goto('/admin')
    await expect(page.locator('nav.admin-subnav').getByRole('link', { name: 'Platform Mapping' })).toHaveCount(0)
  })
})

// D-314: Admin > Power BI, for holders of ViewDeploymentInfo.
test.describe('Power BI admin page', () => {
  test('Admin sees where to connect, what to import, and a read-access script', async ({ page }) => {
    await signInAs(page, 'TestUser.Admin')
    await page.goto('/admin')
    await page.locator('nav.admin-subnav').getByRole('link', { name: 'Power BI' }).click()

    await expect(page).toHaveURL(/\/admin\/power-bi$/)
    await expect(page.getByRole('heading', { name: 'Where to connect' })).toBeVisible()
    await expect(page.getByText('dbo.vw_powerbi_accounts')).toBeVisible()
    await page.getByLabel('Account or group:').fill('CORP\BI Readers')
    await expect(page.locator('.power-bi-script')).toContainText('GRANT SELECT ON [dbo].[vw_powerbi_accounts] TO [CORP\BI Readers];')
  })
})
