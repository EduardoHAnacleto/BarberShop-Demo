// E2E tests for the public booking flow.
// Precondition: API running at http://localhost:8080 with at least one service
// and one worker configured (standard seed data).
import { test, expect } from './fixtures'

/**
 * Fills the date picker with the first weekday, from tomorrow on, that shows
 * a free slot, waiting for the slots to actually load.
 *
 * These tests used to try tomorrow only, after a fixed 1.5 s sleep, and skip
 * when nothing showed. On a slow stack or a full day they skipped silently,
 * and the main flow of the site went unexercised while the suite stayed
 * green. Two weeks is far more than any real schedule needs, so finding
 * nothing there fails the test instead of skipping it.
 */
async function pickFirstOpenDay(page: import('@playwright/test').Page): Promise<void> {
  const pad = (n: number) => String(n).padStart(2, '0')
  const day = new Date()
  let found = false
  for (let tried = 0; tried < 14 && !found; tried++) {
    day.setDate(day.getDate() + 1)
    if (day.getDay() === 0 || day.getDay() === 6) continue
    // The local calendar date. toISOString() would give the UTC one, a day
    // off for part of every day in zones ahead of UTC.
    await page.fill('#booking-date', `${day.getFullYear()}-${pad(day.getMonth() + 1)}-${pad(day.getDate())}`)
    found = await page.locator('button.font-mono').first()
      .waitFor({ state: 'visible', timeout: 5_000 })
      .then(() => true, () => false)
  }
  expect(found, 'no weekday with a free slot in the next two weeks').toBe(true)
}

// ── Full booking flow ─────────────────────────────────────────────────────────

test.describe('booking flow — complete journey', () => {
  test('completes a booking and lands on the success page', async ({ page }) => {
    // Start at the booking page.
    await page.goto('/book')
    await expect(page.getByRole('heading', { name: 'Book an Appointment' })).toBeVisible()

    // Step 1: wait for services to load and click the first one.
    await page.waitForSelector('button.card', { timeout: 10_000 })
    const firstService = page.locator('button.card').first()
    await firstService.click()

    // Advance to step 2.
    await page.getByRole('button', { name: /continue/i }).click()

    // Step 2: wait for worker cards to load and click the first one.
    await page.waitForSelector('button.card', { timeout: 10_000 })
    const firstWorker = page.locator('button.card').first()
    await firstWorker.click()

    await pickFirstOpenDay(page)

    // Click the first available time slot.
    await page.locator('button.font-mono').first().click()

    // Advance to step 3.
    await page.getByRole('button', { name: /continue/i }).click()

    // Step 3: fill customer details.
    await page.fill('#customer-name', 'Test Customer')
    await page.fill('#customer-email', 'test.e2e@example.com')

    // Submit the booking.
    await page.getByRole('button', { name: /confirm booking/i }).click()

    // Success page should appear with an appointment ID.
    await expect(page).toHaveURL(/\/book\/success/, { timeout: 15_000 })
    await expect(page.getByText('Booking Confirmed!')).toBeVisible()
    await expect(page.getByText(/Appointment #/i)).toBeVisible()
  })
})

// ── Pre-selection via query param ─────────────────────────────────────────────

test.describe('booking — serviceId pre-selection', () => {
  test('navigating with ?serviceId=1 pre-selects that service', async ({ page }) => {
    await page.goto('/book?serviceId=1')

    // Wait for services to load.
    await page.waitForSelector('button.card', { timeout: 10_000 })

    // The service with id=1 card should have the gold border active class.
    // We check that the Continue button is enabled (which only happens when
    // a service is already selected via the query param).
    const continueBtn = page.getByRole('button', { name: /continue/i })
    await expect(continueBtn).not.toBeDisabled({ timeout: 5_000 })
  })
})

// ── Closed day message ────────────────────────────────────────────────────────

test.describe('booking — closed day handling', () => {
  test('selecting a date that is closed shows the unavailability message', async ({ page }) => {
    await page.goto('/book')
    await page.waitForSelector('button.card', { timeout: 10_000 })

    // Select the first service.
    await page.locator('button.card').first().click()
    await page.getByRole('button', { name: /continue/i }).click()

    // Select the first worker.
    await page.waitForSelector('button.card', { timeout: 10_000 })
    await page.locator('button.card').first().click()

    // Pick the nearest Sunday — typically closed for a barbershop.
    const nextSunday = new Date()
    const daysUntilSunday = (7 - nextSunday.getDay()) % 7 || 7
    nextSunday.setDate(nextSunday.getDate() + daysUntilSunday)
    // The local calendar date; toISOString() would give the UTC one.
    const pad = (n: number) => String(n).padStart(2, '0')
    await page.fill('#booking-date', `${nextSunday.getFullYear()}-${pad(nextSunday.getMonth() + 1)}-${pad(nextSunday.getDate())}`)

    // Either the closed message or time slots must show once the schedule
    // has loaded; both are valid. Waited for, not slept on: a fixed 2 s was
    // too short right after the API restarted, and the test failed with the
    // page still loading.
    const closedMsg = page.getByText(/closed on this day/i)
    const slots = page.locator('button.font-mono')
    await expect.poll(
      async () => (await closedMsg.isVisible()) || (await slots.count()) > 0,
      { timeout: 15_000, message: 'neither the closed message nor any slot appeared' },
    ).toBe(true)
  })
})

// ── Email validation ──────────────────────────────────────────────────────────

test.describe('booking — form validation', () => {
  test('confirm button is disabled when email is invalid', async ({ page }) => {
    // Navigate directly to the booking flow and advance to step 3 via URL
    // manipulation is not possible with a stepper; instead we use a helper.
    // We need to complete steps 1 and 2 first.
    await page.goto('/book')
    await page.waitForSelector('button.card', { timeout: 10_000 })
    await page.locator('button.card').first().click()
    await page.getByRole('button', { name: /continue/i }).click()

    await page.waitForSelector('button.card', { timeout: 10_000 })
    await page.locator('button.card').first().click()

    await pickFirstOpenDay(page)
    await page.locator('button.font-mono').first().click()
    await page.getByRole('button', { name: /continue/i }).click()

    // Step 3: provide an invalid email.
    await page.fill('#customer-name', 'Test User')
    await page.fill('#customer-email', 'not-an-email')

    // The confirm button should be disabled because validation fails.
    const confirmBtn = page.getByRole('button', { name: /confirm booking/i })
    await expect(confirmBtn).toBeDisabled()
  })
})
