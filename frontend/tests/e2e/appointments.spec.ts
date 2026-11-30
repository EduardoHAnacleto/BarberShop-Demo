// E2E tests for /admin/appointments.
// Precondition: API running at http://localhost:8080, admin logged in.
import { test, expect, API_URL } from './fixtures'

// ── Helpers ───────────────────────────────────────────────────────────────────

/**
 * Picks the option with this exact label from a UiSearchSelect, typing to
 * narrow the list first.
 *
 * Customer, worker and service used to be native <select>s and these tests
 * drove them with selectOption. The a11y work replaced them with a searchable
 * combobox — an <input role="combobox"> plus a <ul role="listbox"> — so
 * selectOption now fails outright with "Element is not a <select> element".
 * Clicking the input opens the list; the options take mousedown.
 */
async function pickOption(page: import('@playwright/test').Page, inputId: string, label: string) {
  await page.locator(`#${inputId}`).click()
  await page.locator(`#${inputId}`).fill(label)
  const listbox = page.locator(`#${inputId}`).locator('xpath=../ul[@role="listbox"]')
  await listbox.getByRole('option', { name: label, exact: true }).click()
}

/**
 * A slot the API says is free: an afternoon on a far-off Monday in this
 * file's stretch of days (showOwnBookings books mornings there).
 *
 * The create test used to assume 14:00 on a random Monday was free. Every
 * run left its booking behind on one of those ~114 Mondays, and after enough
 * runs most picks collided. The API answered 400 "This time slot is no longer
 * available", and that toast had faded by the time the test looked for the
 * success one.
 */
async function freeAfternoonSlot(
  request: import('@playwright/test').APIRequestContext,
  headers: Record<string, string>,
  workerId: number,
  serviceId: number,
): Promise<string> {
  const pad = (n: number) => String(n).padStart(2, '0')
  for (let attempt = 0; attempt < 20; attempt++) {
    const d = new Date()
    d.setDate(d.getDate() + 5000 + Math.floor(Math.random() * 800))
    while (d.getDay() !== 1) d.setDate(d.getDate() + 1)
    const day = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
    const res = await request.get(
      `${API_URL}/api/workers/${workerId}/availability?date=${day}&serviceId=${serviceId}`,
      { headers },
    )
    expect(res.ok(), `availability for ${day}`).toBe(true)
    const { slots } = await res.json() as { slots: string[] }
    const afternoon = slots.filter((s) => s >= '13:00')
    if (afternoon.length > 0) return `${day}T${afternoon[Math.floor(Math.random() * afternoon.length)]}`
  }
  throw new Error('no free afternoon slot on any of the Mondays tried')
}

/** The id of the record at `path` with this name, looked up through the API. */
async function idByName(
  request: import('@playwright/test').APIRequestContext,
  headers: Record<string, string>,
  path: string,
  name: string,
): Promise<number> {
  const res = await request.get(`${API_URL}${path}/all`, { headers })
  expect(res.ok(), `GET ${path}/all`).toBe(true)
  const row = (await res.json() as Array<{ id: number; name: string }>).find((r) => r.name === name)
  if (!row) throw new Error(`${name} not found at ${path}`)
  return row.id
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
  test('creates an appointment and it appears in the table', async ({ page, api, request }) => {
    // A customer of the test's own: the booking it makes can be found in the
    // table afterwards, and is removed at teardown, which frees the slot.
    const customer = await api.customer()
    api.trackUiCreated('/api/appointments', customer.name, 'customerName')
    await page.reload()
    await page.waitForSelector('table')

    // Seeded barber and service, named rather than "first in the list", so
    // the free slot is asked for the same pair the form submits.
    const worker = 'James Carter'
    const service = 'Haircut'
    const headers = api.authHeaders()
    const when = await freeAfternoonSlot(
      request,
      headers,
      await idByName(request, headers, '/api/workers', worker),
      await idByName(request, headers, '/api/services', service),
    )

    await page.click('button:has-text("New appointment")')
    await page.waitForSelector('[id="appt-customer"]')
    await pickOption(page, 'appt-customer', customer.name)
    await pickOption(page, 'appt-worker', worker)
    await pickOption(page, 'appt-service', service)
    await page.fill('#appt-date', when)

    // The API's answer, checked first: a refusal shows only a toast that fades
    // in 5 s, and a test waiting for the success toast then failed with
    // nothing saying why.
    const [created] = await Promise.all([
      page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/appointments'),
      page.click('button:has-text("Save")'),
    ])
    expect(created.status(), `POST /api/appointments for ${when}: ${await created.text()}`).toBe(201)

    // Modal should close and the success toast appear, not just any toast.
    await expect(page.locator('.toast').filter({ hasText: 'Appointment created' })).toBeVisible({ timeout: 10_000 })
    // This test's own row, not "Scheduled" anywhere in a table full of others.
    await page.fill('input[type="search"]', customer.name)
    await expect(page.locator('tbody tr')).toHaveCount(1)
    await expect(page.locator('tbody tr')).toContainText('Scheduled')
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
