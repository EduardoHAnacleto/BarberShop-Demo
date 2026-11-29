// E2E tests for /admin/appointments.
// Precondition: API running at http://localhost:8080, admin logged in.
import { test, expect } from './fixtures'

// ── Helpers ───────────────────────────────────────────────────────────────────

/**
 * Picks the first option from a UiSearchSelect.
 *
 * Customer, worker and service used to be native <select>s and these tests
 * drove them with selectOption. The a11y work replaced them with a searchable
 * combobox — an <input role="combobox"> plus a <ul role="listbox"> — so
 * selectOption now fails outright with "Element is not a <select> element".
 * Clicking the input opens the list; the options take mousedown.
 */
async function pickFirstOption(page: import('@playwright/test').Page, inputId: string) {
  await page.locator(`#${inputId}`).click()
  const listbox = page.locator(`#${inputId}`).locator('xpath=../ul[@role="listbox"]')
  await listbox.getByRole('option').first().click()
}

/**
 * Books appointments of the test's own, under a customer nobody else uses,
 * on a far-off day, and narrows the table to them.
 *
 * These tests used to act on the first rows of the whole table: often
 * bookings the other worker's tests were creating and deleting at that
 * moment, or ones already cancelled. When such a row vanished between
 * ticking and confirming, the hub's refresh left the selection empty and the
 * batch went out with nothing in it; editing or cancelling "the first row"
 * changed whatever happened to be there. The day is in a stretch no other
 * spec books into (booking-rules uses 1000-4000 days, dashboard-charts
 * 4100-4900), so a 60-minute delay cannot run into anyone else's booking.
 */
async function showOwnBookings(
  page: import('@playwright/test').Page,
  api: import('./fixtures').Fixtures,
  times: string[],
) {
  const customer = await api.customer()
  const d = new Date()
  d.setDate(d.getDate() + 5000 + Math.floor(Math.random() * 800))
  while (d.getDay() !== 1) d.setDate(d.getDate() + 1)
  const pad = (n: number) => String(n).padStart(2, '0')
  const day = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
  for (const time of times) {
    await api.appointment(`${day}T${time}:00`, { customerId: customer.id })
  }

  await page.reload()
  await page.fill('input[type="search"]', customer.name)
  await expect(page.locator('tbody tr')).toHaveCount(times.length)
}

/** Books two of the test's own appointments and ticks both rows. */
async function ownTwoRows(page: import('@playwright/test').Page, api: import('./fixtures').Fixtures) {
  await showOwnBookings(page, api, ['09:00', '09:30'])
  const checkboxes = page.locator('tbody input[type="checkbox"]')
  await checkboxes.nth(0).check()
  await checkboxes.nth(1).check()
}

// ── Auth fixture ──────────────────────────────────────────────────────────────

// Logs in as admin before each test so the admin surface is accessible.
test.beforeEach(async ({ adminPage: page }) => {
  await page.goto('/admin/appointments')
  await page.waitForSelector('table')
})

// ── Tests ─────────────────────────────────────────────────────────────────────

test.describe('appointments page', () => {
  test('creates an appointment and it appears in the table', async ({ page }) => {
    await page.click('button:has-text("New appointment")')
    await page.waitForSelector('[id="appt-customer"]')

    // Select first available customer, worker, and service.
    await pickFirstOption(page, 'appt-customer')
    await pickFirstOption(page, 'appt-worker')
    await pickFirstOption(page, 'appt-service')

    // A far-off Monday afternoon in this file's own stretch of days, not
    // "tomorrow at this time": that slot was often taken already, by an
    // earlier run or another spec, and the refusal looked like a failure to
    // save. showOwnBookings books mornings in the same stretch.
    const d = new Date()
    d.setDate(d.getDate() + 5000 + Math.floor(Math.random() * 800))
    while (d.getDay() !== 1) d.setDate(d.getDate() + 1)
    const pad = (n: number) => String(n).padStart(2, '0')
    await page.fill('#appt-date', `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T14:00`)

    await page.click('button:has-text("Save")')

    // Modal should close and the success toast appear, not just any toast.
    await expect(page.locator('.toast').filter({ hasText: 'Appointment created' })).toBeVisible({ timeout: 10_000 })
    await expect(page.locator('table')).toContainText('Scheduled')
  })

  test('edits an appointment status to On Going', async ({ page, api }) => {
    await showOwnBookings(page, api, ['10:00'])
    await page.locator('button[aria-label="Edit appointment"]').first().click()
    await page.waitForSelector('#appt-status')

    await page.selectOption('#appt-status', '1')
    await page.click('button:has-text("Save")')

    await expect(page.locator('.toast').first()).toBeVisible()
    await expect(page.locator('table')).toContainText('On Going')
  })

  test('cancels an appointment via the trash icon', async ({ page, api }) => {
    await showOwnBookings(page, api, ['11:00'])
    await page.locator('button[aria-label="Cancel appointment"]').first().click()
    // Confirm dialog should appear. Match the title by role: "Cancel
    // appointment" is also the confirm button's label, so a bare text=
    // resolves to two elements and Playwright's strict mode rejects it.
    const dialog = page.getByRole('dialog')
    await expect(dialog.getByRole('heading', { name: 'Cancel appointment' })).toBeVisible()
    await dialog.getByRole('button', { name: 'Cancel appointment' }).click()
    await expect(page.locator('.toast').first()).toBeVisible()
  })

  test('status filter shows only appointments with selected status', async ({ page }) => {
    // Select "Completed" from the status dropdown.
    await page.selectOption('select.input:first-of-type', '2')
    // Every badge in the table should say "Completed".
    const badges = page.locator('.badge')
    const count = await badges.count()
    for (let i = 0; i < count; i++) {
      const text = await badges.nth(i).textContent()
      if (text && text.trim() !== '') {
        expect(['Completed', '']).toContain(text.trim())
      }
    }
  })

  test('text filter hides rows that do not match', async ({ page }) => {
    // Type something unlikely to match any name.
    await page.fill('input[type="search"]', 'zzzzznotexist')
    await expect(page.locator('text=No appointments found')).toBeVisible()
  })

  test('batch delay: selects 2 rows and delays them', async ({ page, api }) => {
    await ownTwoRows(page, api)

    await page.click('button:has-text("Delay")')
    await page.fill('input[type="number"]', '60')
    await page.click('button:has-text("Confirm")')

    await expect(page.locator('.toast').first()).toContainText('Delayed 2 appointment(s)')
  })

  test('batch cancel: selects 2 rows and cancels them', async ({ page, api }) => {
    await ownTwoRows(page, api)

    await page.click('button:has-text("Cancel all")')
    await expect(page.locator('text=Cancel all selected')).toBeVisible()
    await page.click('button:has-text("Cancel all"):last-of-type')

    await expect(page.locator('.toast').first()).toContainText('Cancelled 2 appointment(s)')
  })
})
