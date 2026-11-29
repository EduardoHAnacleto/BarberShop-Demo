// The dashboard numbers have to be the numbers.
//
// The suite already checked that the KPI cards render — "Revenue (30d) is
// visible" and a count of cards. Neither says anything about the figures
// being right, so a KPI reading the wrong field, filtering on the wrong
// status or formatting cents as dollars would have passed.
//
// Each case recomputes the expected value from the API the page itself reads
// and compares it with what the card shows.
import type { Page } from '@playwright/test'
import { test, expect, API_URL } from './fixtures'

interface Appointment { id: number, scheduledFor: string, status: number }

/** Status values as the API serialises them. */
const Status = { Scheduled: 0, OnGoing: 1, Completed: 2, Cancelled: 3 } as const

/**
 * The shop's time zone, which decides what "today" is. The dashboard reads it
 * from NUXT_PUBLIC_SHOP_TIME_ZONE; the stack this runs against uses the
 * default from nuxt.config.ts unless SHOP_TIME_ZONE says otherwise.
 */
const SHOP_TIME_ZONE = process.env.SHOP_TIME_ZONE ?? 'Pacific/Auckland'

/** "YYYY-MM-DD" in the shop's zone, right now. en-CA formats dates that way. */
function shopToday(): string {
  return new Intl.DateTimeFormat('en-CA', {
    timeZone: SHOP_TIME_ZONE,
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).format(new Date())
}

/**
 * The newest body the page received from a GET endpoint.
 *
 * The cards are computed from what the page fetched, and the page fetches
 * again whenever a SignalR hub reports a change. With the rest of the suite
 * booking and cancelling in another worker, that happens often. These cases
 * used to compare a card with a separate API call made before the page
 * loaded, which compared two different moments and failed whenever the data
 * moved in between. A recurring booking adds several rows at once:
 * "expected 26, received 42". Reading what the page itself was given
 * compares like with like. Responses are ranked in arrival order, which is
 * the order the page applied them.
 */
function newestResponse<T>(page: Page, path: string): () => T | undefined {
  let newest: T | undefined
  let newestRank = 0
  let rank = 0
  page.on('response', async (response) => {
    if (response.request().method() !== 'GET') return
    if (new URL(response.url()).pathname !== path || !response.ok()) return
    const mine = ++rank
    try {
      const body = await response.json() as T
      if (mine > newestRank) {
        newest = body
        newestRank = mine
      }
    }
    catch {
      // The body of a response a reload cut short cannot be read. The page
      // never used it either, and the request that replaced it lands here too.
    }
  })
  return () => newest
}

/** What a card shows under its caption, or '' while it is still a skeleton. */
async function cardText(page: Page, caption: string): Promise<string> {
  const card = page.locator('.card').filter({ hasText: caption }).first()
  return ((await card.textContent()) ?? '').replace(caption, '').trim()
}

/**
 * Waits for the card to show what `expected` computes from the page's newest
 * data, and fails with both values if it never does.
 *
 * Polled, because a card is behind its data for a moment after each fetch.
 * While the sources are in flight the card is a skeleton with no text at
 * all, and Number('') is 0, a number that looks like an answer. Reading too
 * early once reported "expected 51, received 0": not a wrong KPI, a KPI read
 * before it had rendered.
 */
async function expectCard(page: Page, caption: string, expected: () => string | undefined): Promise<void> {
  await expect(page.locator('.card').filter({ hasText: caption }).first()).toBeVisible()
  await expect.poll(async () => {
    const want = expected()
    const shown = await cardText(page, caption)
    return want !== undefined && shown === want ? 'match' : `card shows "${shown}", data says "${want}"`
  }, { timeout: 30_000, message: `the ${caption} card never matched the page's data` }).toBe('match')
}

test.describe('dashboard statistics match the data', () => {
  test.beforeEach(async ({ adminPage }) => {
    await adminPage.goto('/admin')
    // Scoped to the first match: "Customers" also appears in the Recent
    // activity card's table header, and two matches is a strict-mode violation.
    await expect(adminPage.locator('.card').filter({ hasText: 'Customers' }).first()).toBeVisible()
  })

  test('Scheduled and On Going count appointments by status', async ({ adminPage }) => {
    const appointments = newestResponse<Appointment[]>(adminPage, '/api/appointments/all')
    const withStatus = (status: number) => () =>
      appointments()?.filter((a) => a.status === status).length.toString()

    await adminPage.reload()
    await expectCard(adminPage, 'Scheduled', withStatus(Status.Scheduled))
    await expectCard(adminPage, 'On Going', withStatus(Status.OnGoing))
  })

  test("Today counts only appointments on the shop's date", async ({ adminPage }) => {
    const appointments = newestResponse<Appointment[]>(adminPage, '/api/appointments/all')

    await adminPage.reload()
    // scheduledFor is naive shop wall-clock, so its first ten characters are
    // the shop's date. Today is the shop's too, not this machine's: the card
    // used the browser's date, and showed another day from another zone.
    await expectCard(adminPage, 'Today', () => {
      const today = shopToday()
      return appointments()?.filter((a) => a.scheduledFor.startsWith(today)).length.toString()
    })
  })

  test('Workers and Customers match the directory counts', async ({ adminPage }) => {
    const workers = newestResponse<unknown[]>(adminPage, '/api/workers/all')
    const customers = newestResponse<unknown[]>(adminPage, '/api/customers/all')

    await adminPage.reload()
    await expectCard(adminPage, 'Workers', () => workers()?.length.toString())
    await expectCard(adminPage, 'Customers', () => customers()?.length.toString())
  })

  test('Revenue (30d) shows the figure the reports endpoint returns', async ({ adminPage }) => {
    const summary = newestResponse<{ revenueLast30Days: number }>(adminPage, '/api/reports/summary')

    await adminPage.reload()
    // Compared as amounts, to the cent, so the card's currency formatting
    // does not matter; a card off by a factor of 100 still fails.
    const amount = (text: string) => Number(text.replace(/[^0-9.-]/g, '')).toFixed(2)
    await expect.poll(async () => {
      const want = summary()?.revenueLast30Days.toFixed(2)
      const shown = amount(await cardText(adminPage, 'Revenue (30d)'))
      return want !== undefined && shown === want ? 'match' : `card shows ${shown}, data says ${want}`
    }, { timeout: 30_000 }).toBe('match')
  })

  test('a new appointment moves the Scheduled count in step with the data', async ({ adminPage, api }) => {
    // The counts are derived, so this checks they track reality rather than
    // happening to agree with it once: after a booking of this test's own,
    // the page's data has to include it, and the card has to count it.
    const appointments = newestResponse<Appointment[]>(adminPage, '/api/appointments/all')

    const d = new Date()
    d.setDate(d.getDate() + 40)
    const pad = (n: number) => String(n).padStart(2, '0')
    const created = await api.appointment(
      `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T10:00:00`,
    )

    await adminPage.reload()
    await expect.poll(
      () => appointments()?.some((a) => a.id === created.id && a.status === Status.Scheduled) ?? false,
      { timeout: 30_000, message: 'the page never received the new booking' },
    ).toBe(true)
    await expectCard(adminPage, 'Scheduled', () =>
      appointments()?.filter((a) => a.status === Status.Scheduled).length.toString())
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
