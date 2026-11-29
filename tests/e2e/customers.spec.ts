// E2E tests for /admin/customers.
//
// Edits and deletes act on a customer this spec created, located by name.
// Driving `.first()` meant the delete test removed a seeded customer — real
// data other specs then expected to find — and the edit test renamed whoever
// happened to sort first, so running the suite twice did not do the same
// thing twice.
import { test, expect, uniqueSuffix, API_URL } from './fixtures'

test.beforeEach(async ({ adminPage }) => {
  await adminPage.goto('/admin/customers')
  await adminPage.waitForSelector('table')
})

const rowFor = (page: import('@playwright/test').Page, name: string) =>
  page.locator('tbody tr').filter({ hasText: name })

/**
 * Searches for `name`, so the row is on screen. The list shows 20 at a time;
 * once the suite had left more than 20 customers behind, a new or edited one
 * that sorted past the twentieth was simply not rendered, and the test looked
 * for it in vain.
 */
async function showOnly(page: import('@playwright/test').Page, name: string): Promise<void> {
  await page.fill('input[type="search"]', name)
}

test.describe('customers page', () => {
  test('creates a customer and it appears in the table', async ({ adminPage, api }) => {
    const unique = `Cust ${uniqueSuffix()}`
    api.trackUiCreated('/api/customers', unique)

    await adminPage.click('button:has-text("New customer")')
    await adminPage.waitForSelector('#customer-name')

    await adminPage.fill('#customer-name', unique)
    await adminPage.fill('#customer-email', `c_${uniqueSuffix()}@test.com`)
    await adminPage.fill('#customer-phone', '555-1234')

    await adminPage.click('button:has-text("Save")')

    await expect(adminPage.locator('.toast').filter({ hasText: /created/i })).toBeVisible()
    await showOnly(adminPage, unique)
    await expect(rowFor(adminPage, unique)).toBeVisible()
  })

  test('edits a customer name and change appears in the table', async ({ adminPage, api }) => {
    const customer = await api.customer()
    await adminPage.reload()

    const newName = `Edited ${uniqueSuffix()}`
    api.trackUiCreated('/api/customers', newName)

    await showOnly(adminPage, customer.name)
    await rowFor(adminPage, customer.name).getByRole('button', { name: 'Edit customer' }).click()
    await adminPage.waitForSelector('#customer-name')

    await adminPage.fill('#customer-name', newName)
    await adminPage.click('button:has-text("Save")')

    await expect(adminPage.locator('.toast').filter({ hasText: /updated/i })).toBeVisible()
    await showOnly(adminPage, newName)
    await expect(rowFor(adminPage, newName)).toBeVisible()
    await showOnly(adminPage, customer.name)
    await expect(rowFor(adminPage, customer.name)).toHaveCount(0)
  })

  test('clearing the date of birth clears it', async ({ adminPage, api, request }) => {
    // The API reads an omitted date of birth as "leave it as it is", so the
    // form has to send null to clear one. It used to omit the field when
    // empty, which now would silently keep the old date.
    const customer = await api.customer({ dateOfBirth: '1990-05-01' })
    await adminPage.reload()

    await showOnly(adminPage, customer.name)
    await rowFor(adminPage, customer.name).getByRole('button', { name: 'Edit customer' }).click()
    await expect(adminPage.locator('#customer-dob')).toHaveValue('1990-05-01')
    await adminPage.fill('#customer-dob', '')
    await adminPage.click('button:has-text("Save")')
    await expect(adminPage.locator('.toast').filter({ hasText: /updated/i })).toBeVisible()

    const saved = await (await request.get(`${API_URL}/api/customers/${customer.id}`, {
      headers: api.authHeaders(),
    })).json() as { dateOfBirth: string | null }
    expect(saved.dateOfBirth).toBeNull()
  })

  test('a customer saved without a date of birth shows none, not year 1', async ({ adminPage, api }) => {
    // Customer defaulted to DateTime.MinValue, so every customer made without
    // a date of birth (each booking through /book) was listed as born on
    // Jan 01, 0001 and sorted as the oldest.
    const customer = await api.customer()
    await adminPage.reload()

    await showOnly(adminPage, customer.name)
    const row = rowFor(adminPage, customer.name)
    await expect(row).toBeVisible()
    await expect(row).toContainText('—')
    await expect(row).not.toContainText('0001')
  })

  test('deletes a customer via the trash icon', async ({ adminPage, api }) => {
    const customer = await api.customer()
    await adminPage.reload()

    await showOnly(adminPage, customer.name)
    const row = rowFor(adminPage, customer.name)
    await expect(row).toBeVisible()
    await row.getByRole('button', { name: 'Remove customer' }).click()

    // Match the dialog title by role: a bare text= also matches the body
    // ("Remove Cust 1795…?"), and strict mode rejects two matches.
    await expect(adminPage.getByRole('heading', { name: 'Remove customer' })).toBeVisible()
    await adminPage.getByRole('dialog').getByRole('button', { name: 'Remove' }).click()

    await expect(adminPage.locator('.toast').filter({ hasText: /removed/i })).toBeVisible()
    await expect(row).toHaveCount(0)
  })
})
