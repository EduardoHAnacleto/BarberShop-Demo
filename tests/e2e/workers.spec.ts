// E2E tests for /admin/workers.
//
// The create test used a fixed name ("John Doe Barber"), so every run added
// another copy and the table filled with duplicates from past runs. The edit
// test renamed whichever worker sorted first — sometimes a seeded one other
// specs rely on. Both now work on a worker this spec owns.
import { test, expect, uniqueSuffix, API_URL } from './fixtures'

test.beforeEach(async ({ adminPage }) => {
  await adminPage.goto('/admin/workers')
  await adminPage.waitForSelector('table')
})

const rowFor = (page: import('@playwright/test').Page, name: string) =>
  page.locator('tbody tr').filter({ hasText: name })

// Narrows the table to one worker. The table shows 20 rows at a time, sorted
// by name, and workers the suite cannot delete afterwards (linked to a user
// or to bookings) pile up across runs: once there were 21, a worker this spec
// had just created could sort onto the hidden second page, and the edit and
// delete tests timed out looking for it.
async function showOnly(page: import('@playwright/test').Page, name: string): Promise<void> {
  await page.fill('input[type="search"]', name)
}

test.describe('workers page', () => {
  test('creates a worker and it appears in the table', async ({ adminPage, api }) => {
    // Ten characters minimum, per the form's own validation.
    const name = `Barber ${uniqueSuffix()}`
    api.trackUiCreated('/api/workers', name)

    await adminPage.click('button:has-text("New worker")')
    await adminPage.waitForSelector('#worker-name')

    await adminPage.fill('#worker-name', name)
    await adminPage.fill('#worker-email', `worker_${uniqueSuffix()}@test.com`)
    await adminPage.fill('#worker-phone', '555-0199')
    await adminPage.fill('#worker-position', 'Senior Barber')
    await adminPage.fill('#worker-wage', '30')

    // Select at least one service if available.
    const serviceCheckboxes = adminPage.locator('input[type="checkbox"]')
    if (await serviceCheckboxes.count() > 0) await serviceCheckboxes.first().check()

    await adminPage.click('button:has-text("Save")')

    await expect(adminPage.locator('.toast').filter({ hasText: /created/i })).toBeVisible()
    await showOnly(adminPage, name)
    await expect(rowFor(adminPage, name)).toBeVisible()
  })

  test('short name keeps Save button disabled', async ({ adminPage }) => {
    await adminPage.click('button:has-text("New worker")')
    await adminPage.waitForSelector('#worker-name')

    // Name with fewer than 10 characters.
    await adminPage.fill('#worker-name', 'Short')
    await adminPage.fill('#worker-email', 'short@test.com')
    await adminPage.fill('#worker-wage', '20')

    const saveBtn = adminPage.locator('button:has-text("Save")').last()
    await expect(saveBtn).toBeDisabled()

    // Validation hint should be visible.
    await expect(adminPage.locator('text=at least 10 characters')).toBeVisible()
  })

  test('edits a worker position and change appears in the table', async ({ adminPage, api }) => {
    const worker = await api.worker({ position: 'Junior Barber' })
    await adminPage.reload()
    await showOnly(adminPage, worker.name)

    const row = rowFor(adminPage, worker.name)
    await row.getByRole('button', { name: 'Edit worker' }).click()
    await adminPage.waitForSelector('#worker-position')

    await adminPage.fill('#worker-position', 'Head Stylist')
    await adminPage.click('button:has-text("Save")')

    await expect(adminPage.locator('.toast').filter({ hasText: /updated/i })).toBeVisible()
    // Scoped to this worker's row: another Head Stylist elsewhere in the
    // table would otherwise satisfy a table-wide assertion.
    await expect(row).toContainText('Head Stylist')
  })

  test('clearing the date of birth clears it, and the services stay', async ({ adminPage, api, request }) => {
    // The API reads an omitted date of birth as "leave it as it is", so the
    // form has to send null to clear one; it used to leave an empty field
    // out of the body.
    const worker = await api.worker({ dateOfBirth: '1990-05-01', servicesId: [1] })
    await adminPage.reload()
    await showOnly(adminPage, worker.name)

    await rowFor(adminPage, worker.name).getByRole('button', { name: 'Edit worker' }).click()
    await expect(adminPage.locator('#worker-dob')).toHaveValue('1990-05-01')
    await adminPage.fill('#worker-dob', '')
    await adminPage.click('button:has-text("Save")')
    await expect(adminPage.locator('.toast').filter({ hasText: /updated/i })).toBeVisible()

    const saved = await (await request.get(`${API_URL}/api/workers/${worker.id}`, {
      headers: api.authHeaders(),
    })).json() as { dateOfBirth: string | null; providedServices: Array<{ id: number }> }
    expect(saved.dateOfBirth).toBeNull()
    expect(saved.providedServices.map((s) => s.id)).toEqual([1])
  })

  test('a PUT that leaves the services out keeps them', async ({ api, request }) => {
    // Through the real API and its JSON binding: servicesId used to default
    // to an empty list, so a PUT without it took every service away and the
    // barber vanished from the booking page.
    const worker = await api.worker({ servicesId: [1] })
    const headers = api.authHeaders()

    const put = await request.put(`${API_URL}/api/workers/${worker.id}`, {
      headers,
      data: { name: worker.name, email: `w${uniqueSuffix()}@example.com`, wagePerHour: 31, position: 'Barber' },
    })
    expect(put.status(), await put.text()).toBe(204)

    const saved = await (await request.get(`${API_URL}/api/workers/${worker.id}`, { headers })).json() as {
      wagePerHour: number
      providedServices: Array<{ id: number }>
    }
    expect(saved.wagePerHour).toBe(31)
    expect(saved.providedServices.map((s) => s.id)).toEqual([1])
  })

  test('deletes a worker via the trash icon', async ({ adminPage, api }) => {
    // Seeded workers carry appointment and review history and cannot be
    // deleted (the API correctly rejects it — see the test below), so this
    // needs a worker with no linked records to exercise the success path.
    const worker = await api.worker()
    await adminPage.reload()
    await showOnly(adminPage, worker.name)

    const row = rowFor(adminPage, worker.name)
    await expect(row).toBeVisible()
    await row.getByRole('button', { name: 'Remove worker' }).click()

    // Match the dialog heading rather than free text — the body repeats the
    // phrase ("Remove Alice from the team?").
    await expect(adminPage.getByRole('heading', { name: 'Remove worker' })).toBeVisible()
    await adminPage.getByRole('dialog').getByRole('button', { name: 'Remove' }).click()

    await expect(adminPage.locator('.toast').filter({ hasText: /removed/i })).toBeVisible()
    await expect(row).toHaveCount(0)
  })

  test('deleting a worker with existing history shows a friendly error, not a crash', async ({ adminPage }) => {
    // Regression test for the unhandled-500-on-FK-violation bug. This one
    // genuinely needs a seeded worker, since the point is the linked history —
    // James Carter is named rather than taken positionally so the test does
    // not silently start exercising whatever sorts first.
    await showOnly(adminPage, 'James Carter')
    const row = rowFor(adminPage, 'James Carter')
    await expect(row).toBeVisible()

    await row.getByRole('button', { name: 'Remove worker' }).click()
    await expect(adminPage.getByRole('heading', { name: 'Remove worker' })).toBeVisible()
    await adminPage.getByRole('dialog').getByRole('button', { name: 'Remove' }).click()

    await expect(
      adminPage.locator('.toast').filter({ hasText: /existing appointments|linked records/i }),
    ).toBeVisible()
    // The row must survive the rejected delete.
    await expect(row).toBeVisible()
  })
})
