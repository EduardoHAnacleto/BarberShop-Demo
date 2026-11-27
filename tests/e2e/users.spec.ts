// E2E tests for /admin/users.
//
// The create test used to leave its account behind on every run, so the table
// grew without bound and the "no users are locked" check below drifted with
// whatever the lockout spec had done earlier.
import { test, expect, uniqueSuffix } from './fixtures'

test.beforeEach(async ({ adminPage }) => {
  await adminPage.goto('/admin/users')
  await adminPage.waitForSelector('table')
})

/**
 * Narrows the table to one account before asserting on its row.
 *
 * The grid pages at 20 rows and sorts by role, so a freshly created user does
 * not reliably land on the first page — the row simply was not in the DOM.
 * Filtering is also what an operator would actually do.
 */
async function findUserRow(page: import('@playwright/test').Page, email: string) {
  await page.fill('input[placeholder="Search email…"]', email)
  return page.locator('tbody tr', { hasText: email })
}

test.describe('users page', () => {
  test('creates an admin user and badge "Admin" is visible', async ({ adminPage, api }) => {
    const email = `admin_${uniqueSuffix()}@test.com`
    api.trackUiCreated('/users', email, 'email')

    await adminPage.click('button:has-text("New user")')
    await adminPage.waitForSelector('#user-email')

    await adminPage.fill('#user-email', email)
    await adminPage.fill('#user-password', 'StrongPass123!')
    // Role 3 = Admin per the UserRole enum.
    await adminPage.selectOption('#user-role', '3')

    await adminPage.click('button:has-text("Save")')

    await expect(adminPage.locator('.toast').filter({ hasText: /created/i })).toBeVisible()
    const row = await findUserRow(adminPage, email)
    await expect(row).toBeVisible()
    await expect(row.locator('.badge-gold')).toContainText('Admin')
  })

  test('short password keeps Save disabled', async ({ adminPage }) => {
    await adminPage.click('button:has-text("New user")')
    await adminPage.waitForSelector('#user-email')

    // Nothing is created here — Save never fires — so there is nothing to
    // clean up.
    await adminPage.fill('#user-email', `weak_${uniqueSuffix()}@test.com`)
    await adminPage.fill('#user-password', '1234')
    const saveBtn = adminPage.locator('button:has-text("Save")').last()
    await expect(saveBtn).toBeDisabled()
  })

  test('unlock button appears only for a locked user', async ({ adminPage, api }) => {
    // This used to accept either outcome, so it could not fail. Worse, the
    // selector it branched on — aria-label="Unlock user" — matches nothing;
    // the control is labelled "Remove lockout". The permissive shape hid the
    // broken selector.
    //
    // It also asked whether *any* user in the table was locked, which is a
    // property of the whole database and of whatever ran before. The
    // assertions are now about this test's own account, before and after.
    const victim = await api.lockoutUser()
    await adminPage.reload()

    const before = await findUserRow(adminPage, victim.email)
    await expect(before).toBeVisible()
    await expect(before.getByRole('button', { name: 'Remove lockout' })).toHaveCount(0)

    await api.lockAccount(victim.email)
    await adminPage.reload()

    const after = await findUserRow(adminPage, victim.email)
    await expect(after.getByRole('button', { name: 'Remove lockout' })).toBeVisible()
  })
})
