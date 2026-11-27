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

/** The number a KPI card is showing, by its caption. */
async function kpi(page: import('@playwright/test').Page, caption: string): Promise<string> {
  const card = page.locator('.card').filter({ hasText: caption }).first()
  await expect(card).toBeVisible()
  const text = await card.textContent() ?? ''
  return text.replace(caption, '').trim()
}

test.describe('dashboard statistics match the data', () => {
  test.beforeEach(async ({ adminPage }) => {
    await adminPage.goto('/admin')
    // The cards render skeletons until every source has resolved.
    await expect(adminPage.locator('.card').filter({ hasText: 'Customers' })).toBeVisible()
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
    const workers = await (await request.get(`${API_URL}/api/workers/all`, { headers })).json() as unknown[]
    const customers = await (await request.get(`${API_URL}/api/customers/all`, { headers })).json() as unknown[]

    await adminPage.reload()
    expect(await kpi(adminPage, 'Workers')).toBe(String(workers.length))
    expect(await kpi(adminPage, 'Customers')).toBe(String(customers.length))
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

  test('a new appointment moves the Scheduled count by exactly one', async ({ adminPage, api }) => {
    // The counts are derived, so this checks they track reality rather than
    // happening to agree with it once.
    await adminPage.reload()
    const before = Number(await kpi(adminPage, 'Scheduled'))

    const d = new Date()
    d.setDate(d.getDate() + 40)
    const pad = (n: number) => String(n).padStart(2, '0')
    await api.appointment(
      `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T10:00:00`,
    )

    await adminPage.reload()
    expect(Number(await kpi(adminPage, 'Scheduled'))).toBe(before + 1)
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
