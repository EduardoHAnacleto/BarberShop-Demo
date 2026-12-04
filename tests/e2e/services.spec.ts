// E2E tests for /admin/services.
//
// Each test that edits or deletes works on a service it created itself, found
// by name. Before, they drove `.first()` on the table — whichever row happened
// to sort first — so the delete spec removed a seeded service, the create spec
// left one behind, and what any of them acted on depended on which specs had
// run earlier.
import { test, expect, uniqueSuffix } from './fixtures'

test.beforeEach(async ({ adminPage }) => {
  await adminPage.goto('/admin/services')
  await adminPage.waitForSelector('table')
})

/** Locates the table row for a service by its unique name. */
const rowFor = (page: import('@playwright/test').Page, name: string) =>
  page.locator('tbody tr').filter({ hasText: name })

test.describe('services page', () => {
  test('short name keeps Save disabled', async ({ adminPage }) => {
    await adminPage.click('button:has-text("New service")')
    await adminPage.waitForSelector('#service-name')

    await adminPage.fill('#service-name', 'Hi')
    await adminPage.fill('#service-duration', '30')
    await adminPage.fill('#service-price', '25')

    const saveBtn = adminPage.locator('button:has-text("Save")').last()
    await expect(saveBtn).toBeDisabled()
    await expect(adminPage.locator('text=at least 3 characters')).toBeVisible()
  })

  test('creates a valid service and it appears in the table', async ({ adminPage, api }) => {
    const unique = `Svc ${uniqueSuffix()}`
    // Registered up front so the row is removed even if an assertion fails
    // partway through.
    api.trackUiCreated('/api/services', unique)

    await adminPage.click('button:has-text("New service")')
    await adminPage.waitForSelector('#service-name')

    await adminPage.fill('#service-name', unique)
    await adminPage.fill('#service-description', 'Test description')
    await adminPage.fill('#service-duration', '45')
    await adminPage.fill('#service-price', '35.50')

    await adminPage.click('button:has-text("Save")')

    await expect(adminPage.locator('.toast').filter({ hasText: /created/i })).toBeVisible()
    await expect(rowFor(adminPage, unique)).toBeVisible()
  })

  test('edits a service price', async ({ adminPage, api }) => {
    const svc = await api.service({ price: 25 })
    await adminPage.reload()

    const row = rowFor(adminPage, svc.name)
    await row.getByRole('button', { name: 'Edit service' }).click()
    await adminPage.waitForSelector('#service-price')

    await adminPage.fill('#service-price', '99.99')
    await adminPage.click('button:has-text("Save")')

    await expect(adminPage.locator('.toast').filter({ hasText: /updated/i })).toBeVisible()
    // Scoped to this service's own row: asserting "$99.99" anywhere in the
    // table would also pass on a different service priced that way.
    await expect(row).toContainText('$99.99')
  })

  test('deletes a service via the trash icon', async ({ adminPage, api }) => {
    const svc = await api.service()
    await adminPage.reload()

    const row = rowFor(adminPage, svc.name)
    await expect(row).toBeVisible()
    await row.getByRole('button', { name: 'Remove service' }).click()

    // Match the dialog heading rather than free text — the body repeats the
    // phrase ("Remove Svc 123?") and strict mode rejects two matches.
    await expect(adminPage.getByRole('heading', { name: 'Remove service' })).toBeVisible()
    await adminPage.getByRole('dialog').getByRole('button', { name: 'Remove' }).click()

    await expect(adminPage.locator('.toast').filter({ hasText: /removed/i })).toBeVisible()
    await expect(row).toHaveCount(0)
  })
})
