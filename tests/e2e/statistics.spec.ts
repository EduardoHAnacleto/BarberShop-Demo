// The dashboard numbers have to be the numbers.
//
// The suite already checked that the KPI cards render — "Revenue (30d) is
// visible" and a count of cards. Neither says anything about the figures
// being right, so a KPI reading the wrong field, filtering on the wrong
// status or formatting cents as dollars would have passed.
//
// Each case recomputes the expected value from the API the page itself reads
// and compares it with what the card shows.
import { test, expect, API_URL } from './fixtures'

interface Appointment { id: number, scheduledFor: string, status: number }

/** Status values as the API serialises them. */
const Status = { Scheduled: 0, OnGoing: 1, Completed: 2, Cancelled: 3 } as const

/**
 * The number a KPI card is showing, by its caption.
 *
 * Waits for the figure rather than reading as soon as the card appears. While
 * the dashboard's sources are in flight each card renders a skeleton with no
 * text in it at all, so the caption-stripped content is the empty string —
 * and `Number('')` is 0, a number that looks like an answer. That is how this
 * reported "expected 51, received 0" on a slow page: not a wrong KPI, a KPI
 * read too early.
 */
async function kpi(page: import('@playwright/test').Page, caption: string): Promise<string> {
  const card = page.locator('.card').filter({ hasText: caption }).first()
  await expect(card).toBeVisible()

  const read = async () => (await card.textContent() ?? '').replace(caption, '').trim()

  await expect.poll(read, { timeout: 30_000 }).not.toBe('')

  return read()
}

test.describe('dashboard statistics match the data', () => {
  test.beforeEach(async ({ adminPage }) => {
    await adminPage.goto('/admin')
    // The cards render skeletons until every source has resolved. Scoped to
    // the first match: "Customers" also appears in the Recent activity card's
    // table header, and two matches is a strict-mode violation.
    await expect(adminPage.locator('.card').filter({ hasText: 'Customers' }).first()).toBeVisible()
    await expect(adminPage.getByText('—')).toHaveCount(0, { timeout: 15_000 }).catch(() => {})
  })

  test('Scheduled and On Going count appointments by status', async ({ adminPage, api, request }) => {
    const headers = api.authHeaders()
    const res = await request.get(`${API_URL}/api/appointments/all`, { headers })
    const rows = await res.json() as Appointment[]

    const expectedScheduled = rows.filter((a) => a.status === Status.Scheduled).length
    const expectedOngoing = rows.filter((a) => a.status === Status.OnGoing).length

    await adminPage.reload()
    expect(await kpi(adminPage, 'Scheduled')).toBe(String(expectedScheduled))
    expect(await kpi(adminPage, 'On Going')).toBe(String(expectedOngoing))
  })

  test('Today counts only appointments dated today', async ({ adminPage, api, request }) => {
    const headers = api.authHeaders()
    const rows = await (await request.get(`${API_URL}/api/appointments/all`, { headers })).json() as Appointment[]

    // scheduledFor is naive shop wall-clock, so the day is the first ten
    // characters — parsing it as a Date would reinterpret it as UTC and move
    // the boundary by the shop's offset.
    const d = new Date()
    const pad = (n: number) => String(n).padStart(2, '0')
    const today = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
    const expected = rows.filter((a) => a.scheduledFor.startsWith(today)).length

    await adminPage.reload()
    expect(await kpi(adminPage, 'Today')).toBe(String(expected))
  })

  test('Workers and Customers match the directory counts', async ({ adminPage, api, request }) => {
    const headers = api.authHeaders()
    const count = async (path: string) =>
      ((await (await request.get(`${API_URL}${path}`, { headers })).json()) as unknown[]).length

    // Counted either side of the read, and the card has to land in between.
    //
    // These are counts of the whole directory, and the rest of the suite is
    // creating and deleting workers and customers the whole time this runs —
    // so a single reading taken before the page loads can be stale by one or
    // two before the card renders. The range is still a real assertion: a card
    // wired to the wrong collection, or showing a count of something else, is
    // out by far more than the handful of rows a parallel run can move.
    const workersBefore = await count('/api/workers/all')
    const customersBefore = await count('/api/customers/all')

    await adminPage.reload()
    const shownWorkers = Number(await kpi(adminPage, 'Workers'))
    const shownCustomers = Number(await kpi(adminPage, 'Customers'))

    const workersAfter = await count('/api/workers/all')
    const customersAfter = await count('/api/customers/all')

    expect(shownWorkers).toBeGreaterThanOrEqual(Math.min(workersBefore, workersAfter))
    expect(shownWorkers).toBeLessThanOrEqual(Math.max(workersBefore, workersAfter))
    expect(shownCustomers).toBeGreaterThanOrEqual(Math.min(customersBefore, customersAfter))
    expect(shownCustomers).toBeLessThanOrEqual(Math.max(customersBefore, customersAfter))
  })

  test('Revenue (30d) shows the figure the reports endpoint returns', async ({ adminPage, api, request }) => {
    const headers = api.authHeaders()
    const summary = await (await request.get(`${API_URL}/api/reports/summary`, { headers })).json() as {
      revenueLast30Days: number
    }

    await adminPage.reload()
    const shown = await kpi(adminPage, 'Revenue (30d)')
    const asNumber = Number(shown.replace(/[^0-9.-]/g, ''))

    expect(asNumber).toBeCloseTo(summary.revenueLast30Days, 2)
  })

  test('a new appointment moves the Scheduled count in step with the data', async ({ adminPage, api, request }) => {
    // The counts are derived, so this checks they track reality rather than
    // happening to agree with it once.
    //
    // The card's movement is compared with the data's movement, not with a
    // literal +1. Booking one appointment is this test's own contribution, but
    // the rest of the suite is booking and cancelling at the same time, so the
    // Scheduled total can move by any amount while this runs. What must hold
    // is that the card moved by whatever the data moved by — which is the
    // actual claim, and a stronger one than +1: a card that ignored five
    // bookings from elsewhere would pass a +1 check and fail this.
    const scheduled = async () => {
      const rows = await (await request.get(`${API_URL}/api/appointments/all`, {
        headers: api.authHeaders(),
      })).json() as Appointment[]
      return rows.filter((a) => a.status === Status.Scheduled).length
    }

    await adminPage.reload()
    const cardBefore = Number(await kpi(adminPage, 'Scheduled'))
    const dataBefore = await scheduled()

    const d = new Date()
    d.setDate(d.getDate() + 40)
    const pad = (n: number) => String(n).padStart(2, '0')
    await api.appointment(
      `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T10:00:00`,
    )

    await adminPage.reload()
    const cardAfter = Number(await kpi(adminPage, 'Scheduled'))
    const dataAfter = await scheduled()

    // At least this test's own booking, and exactly what the data did.
    expect(dataAfter).toBeGreaterThan(dataBefore)
    expect(cardAfter - cardBefore).toBe(dataAfter - dataBefore)
  })
})

test.describe('reports summary is internally consistent', () => {
  test('the cancellation rate equals cancelled over the decided total', async ({ api, request }) => {
    const summary = await (await request.get(`${API_URL}/api/reports/summary`, {
      headers: api.authHeaders(),
    })).json() as {
      completedCount: number
      cancelledCount: number
      cancellationRate: number
    }

    const decided = summary.completedCount + summary.cancelledCount
    const expected = decided === 0 ? 0 : summary.cancelledCount / decided

    expect(summary.cancellationRate).toBeCloseTo(expected, 4)
  })

  test('top services revenue never exceeds total revenue', async ({ api, request }) => {
    const summary = await (await request.get(`${API_URL}/api/reports/summary`, {
      headers: api.authHeaders(),
    })).json() as {
      totalRevenue: number
      topServicesByRevenue: Array<{ revenue: number }>
    }

    const top = summary.topServicesByRevenue.reduce((sum, s) => sum + s.revenue, 0)

    // The breakdown is a subset of the whole, so it cannot be larger. A
    // double-counted join would show up here first.
    expect(top).toBeLessThanOrEqual(summary.totalRevenue + 0.01)
  })
})
