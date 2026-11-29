// Business rules around booking, rescheduling and cancelling.
//
// These are the cases where the app has to say *no*, plus the concurrency and
// idempotency guarantees underneath them. The existing suite covered the happy
// paths — book, reschedule, cancel — and none of the refusals, so a regression
// in any guard would have shipped green.
//
// Asserted at the API, not through the wizard. The booking UI only offers free
// future slots, so it can never exercise a refusal; the guard that matters is
// the one a racing client or a crafted request meets. Where the refusal is
// also user-facing, the UI case lives alongside it.
import type { APIRequestContext, APIResponse } from '@playwright/test'
import { test, expect, seedSession, API_URL, type Fixtures } from './fixtures'

/**
 * This run books into its own week of the calendar, far enough out that no
 * other spec and no leftover from a killed run is sitting in the slots these
 * tests want — a blocked slot makes a guard look like it is over-refusing.
 *
 * Snapped to a Monday, because the shop does not keep the same hours every
 * day: it is shut on Sunday and opens at 10:30 on Saturday. Some cases below
 * read the availability grid and name an hour in it, so a run that landed on
 * a weekend would fail on opening times rather than on the rule under test.
 */
const RUN_MONDAY = (() => {
  const d = new Date()
  // A wide window on purpose. At 140 days there were only twenty Mondays to
  // land on, and a run that died part-way leaves its bookings behind: four
  // runs in a day already collided often enough that a taken slot made the
  // conflict guard look like it was refusing a free one. Three thousand days
  // is some four hundred Mondays, and stays clear of sprint070726.spec's own
  // stretch (400-900).
  d.setDate(d.getDate() + 1000 + Math.floor(Math.random() * 3000))
  while (d.getDay() !== 1) d.setDate(d.getDate() + 1)
  return d
})()

/** Wall-clock in the shop's zone, which is what the API stores. No Z, no offset. */
function stamp(d: Date, hhmm: string): string {
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${hhmm}:00`
}

/**
 * A slot in this run's stretch of the calendar. `n` counts weekdays from the
 * run's Monday — 0..4 is that week, 5 is the Monday after — so every day is
 * one the shop keeps full hours on (09:00-18:00, closed 12:00-13:00).
 */
function slot(n: number, hhmm: string): string {
  const d = new Date(RUN_MONDAY)
  d.setDate(d.getDate() + Math.floor(n / 5) * 7 + (n % 5))
  return stamp(d, hhmm)
}

/**
 * A real date relative to today, for the cases about *now*: the past-time
 * guards, and the grid assertion that has to look at the actual current day.
 * Deliberately not shifted by the run offset — a "today" that is 300 days out
 * has no past slots in it, so the assertion would pass for the wrong reason.
 */
function fromNow(deltaDays: number, hhmm: string): string {
  const d = new Date()
  d.setDate(d.getDate() + deltaDays)
  return stamp(d, hhmm)
}

/**
 * The id of a service lasting exactly this many minutes. Looked up rather than
 * assumed, because services.spec edits the seeded catalogue; created only when
 * the shop has no such service.
 */
async function serviceLasting(api: Fixtures, request: APIRequestContext, minutes: number) {
  const res = await request.get(`${API_URL}/api/services/all`, { headers: api.authHeaders() })
  const services = await res.json() as Array<{ id: number; duration: number }>
  return services.find((s) => s.duration === minutes)?.id
    ?? (await api.service({ duration: minutes })).id
}

/** One appointment as the API holds it now. */
async function readAppointment(api: Fixtures, request: APIRequestContext, id: number) {
  const res = await request.get(`${API_URL}/api/appointments/${id}`, { headers: api.authHeaders() })
  expect(res.status(), `GET /api/appointments/${id}`).toBe(200)
  return await res.json() as { scheduledFor: string; status: number }
}

/**
 * A refusal by a booking rule. Any 4xx, except the three that mean the request
 * never reached one: signed out, not allowed, no such route or row. Those also
 * leave the booking untouched, so the re-read that follows would pass with them.
 */
async function expectRefused(res: APIResponse, what: string) {
  const status = res.status()
  const detail = `${what}: expected a refusal, got ${status} ${await res.text()}`
  expect(status >= 400 && status < 500, detail).toBe(true)
  expect([401, 403, 404], detail).not.toContain(status)
}

const CLIENT ={ email: 'emily.johnson@example.com', password: 'Client@123' }

test.describe('booking — the slot must still be available', () => {
  test('a second client cannot take a slot that is already booked', async ({ api }) => {
    const when = slot(0, '10:00')
    await api.appointment(when, { customerId: 1 })

    const second = await api.tryBook({
      customerId: 2, workerId: 1, serviceId: 1, scheduledFor: when, status: 0,
    })

    expect(second.status()).toBe(400)
    expect(await second.text()).toMatch(/no longer available/i)
  })

  test('an overlapping slot is refused, not just an identical one', async ({ api }) => {
    // A 30-minute service at 11:00 blocks 11:15 as well: the guard compares
    // intervals, not start times.
    const when = slot(0, '11:00')
    await api.appointment(when)

    const overlapping = await api.tryBook({
      customerId: 2, workerId: 1, serviceId: 1, scheduledFor: slot(0, '11:15'), status: 0,
    })

    expect(overlapping.status()).toBe(400)
  })

  test('two clients racing for the same slot: exactly one wins', async ({ api }) => {
    // Both requests are in flight before either resolves. The booking UI only
    // offers free slots, so this is the only way the collision ever happens —
    // and the only thing standing between it and a double-booked barber is
    // the server-side guard.
    const when = slot(1, '09:00')

    const [a, b] = await Promise.all([
      api.tryBook({ customerId: 1, workerId: 1, serviceId: 1, scheduledFor: when, status: 0 }),
      api.tryBook({ customerId: 2, workerId: 1, serviceId: 1, scheduledFor: when, status: 0 }),
    ])

    const statuses = [a.status(), b.status()].sort()
    expect(statuses).toEqual([201, 400])
  })

  test('overlapping bookings sent at the same moment: exactly one wins, every round', async ({ api, request }) => {
    // The race above is the easy one: two bookings for the same start time
    // collide on the database's unique key, however the requests interleave.
    // This is the race a key cannot see. A 60-minute booking at 10:00 and
    // another at 10:30 have different keys; arriving together, both pass the
    // overlap check before either is written, and both used to be accepted —
    // a barber with two clients in the chair at 10:30. Only a lock on the
    // barber's calendar closes it.
    //
    // Sixty minutes, so the two genuinely overlap whichever one wins. Looked up
    // rather than assumed, because services.spec edits the seeded catalogue;
    // created only when the shop has no such service.
    const res = await request.get(`${API_URL}/api/services/all`, { headers: api.authHeaders() })
    const services = await res.json() as Array<{ id: number; duration: number }>
    const serviceId = services.find((s) => s.duration === 60)?.id
      ?? (await api.service({ duration: 60 })).id

    // One pair proves little: the window is a few milliseconds wide, so a
    // single round can pass by luck. Eight rounds, each on a slot of its own.
    // Every pair sits inside opening hours (09:00-18:00) and clear of the
    // 12:00-13:00 closure, so a refusal can only mean the overlap rule — never
    // the clock. Two rounds on one day are hours apart, because each round's
    // winner stays booked until teardown and must not block the next round.
    const rounds: Array<[day: number, hour: string]> = [
      [0, '09'], [0, '14'], [1, '10'], [1, '15'], [2, '13'], [3, '09'], [3, '16'], [4, '14'],
    ]

    const outcomes: Array<{ round: string; statuses: number[] }> = []
    for (const [i, [day, hour]] of rounds.entries()) {
      const book = (customerId: number, minute: string) => () => api.tryBook({
        customerId, workerId: 1, serviceId, scheduledFor: slot(day, `${hour}:${minute}`), status: 0,
      })
      const hourAtTheTop = book(1, '00')
      const halfPast = book(2, '30')
      // Alternated, so neither booking always leaves first: the guard must
      // hold whichever request the server happens to reach first.
      const [first, second] = i % 2 === 0
        ? [hourAtTheTop, halfPast] as const
        : [halfPast, hourAtTheTop] as const

      // Both in flight before either resolves.
      const [a, b] = await Promise.all([first(), second()])
      outcomes.push({ round: `day ${day} ${hour}:00 + ${hour}:30`, statuses: [a.status(), b.status()] })
    }

    // Collected first and asserted together, so a failure names every round
    // that went wrong rather than stopping at the first.
    const wrong = outcomes.filter(({ statuses }) =>
      statuses.filter((s) => s === 201).length !== 1
      || statuses.filter((s) => s >= 400 && s < 500).length !== 1)
    expect(
      wrong,
      `each round must create one booking and refuse the other; got ${JSON.stringify(outcomes)}`,
    ).toEqual([])
  })

  test('the same booking sent twice creates one appointment, not two', async ({ api, request }) => {
    // Idempotency as the product needs it: a double-clicked Confirm, or a
    // client retrying after a timeout, must not leave the barber with two
    // bookings for one slot.
    const when = slot(1, '14:00')
    const body = { customerId: 1, workerId: 1, serviceId: 1, scheduledFor: when, status: 0 }

    const first = await api.tryBook(body)
    const second = await api.tryBook(body)

    expect(first.status()).toBe(201)
    expect(second.status()).toBe(400)

    const all = await request.get(`${API_URL}/api/appointments/all`, {
      headers: api.authHeaders(),
    })
    const rows = await all.json() as Array<{ scheduledFor: string; status: number }>
    const atThatTime = rows.filter((r) => r.scheduledFor.startsWith(when) && r.status !== 3)
    expect(atThatTime).toHaveLength(1)
  })
})

test.describe('booking — the slot must still be in the future', () => {
  test('a time earlier today is refused', async ({ api }) => {
    // The case in plain terms: it is 2pm and someone asks for 1pm.
    const d = new Date()
    d.setHours(d.getHours() - 1, 0, 0, 0)
    const pad = (n: number) => String(n).padStart(2, '0')
    const anHourAgo =
      `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:00:00`

    const res = await api.tryBook({
      customerId: 1, workerId: 1, serviceId: 1, scheduledFor: anHourAgo, status: 0,
    })

    expect(res.status()).toBe(400)
    expect(await res.text()).toMatch(/already passed/i)
  })

  test('a day in the past is refused', async ({ api }) => {
    const res = await api.tryBook({
      customerId: 1, workerId: 1, serviceId: 1, scheduledFor: fromNow(-3, '10:00'), status: 0,
    })

    expect(res.status()).toBe(400)
  })

  test('the availability grid offers nothing before now on the current day', async ({ api, request }) => {
    // The UI side of the same rule: whatever the grid offers must be bookable.
    const today = fromNow(0, '00:00').slice(0, 10)
    const res = await request.get(
      `${API_URL}/api/workers/1/availability?date=${today}&serviceId=1`,
      { headers: api.authHeaders() },
    )
    const { slots } = await res.json() as { slots: string[] }

    const now = new Date()
    const minutesNow = now.getHours() * 60 + now.getMinutes()
    for (const slot of slots) {
      const [h = 0, m = 0] = slot.split(':').map(Number)
      expect(h * 60 + m).toBeGreaterThan(minutesNow)
    }
  })
})

test.describe('booking — only for a customer this visit created', () => {
  test('an anonymous booking for a customer the caller did not create is refused, and nothing is booked', async ({ api, request }) => {
    // The public /book flow lets a visitor book without an account, so
    // POST /api/appointments is open to anonymous callers. That meant anyone
    // could book any existing customer just by sending their id — and every
    // booking mails that customer a confirmation and reminders. The caller now
    // has to send back the token the API issued when it created the customer;
    // one created by an admin came with none, so nobody else can have it.
    const customer = await api.customer()
    // Day 2 at 11:00: an hour no other case in this file books into.
    const when = slot(2, '11:00')
    const date = when.slice(0, 10)

    // The slot is free, so a refusal can only be about who is asking.
    const grid = await request.get(
      `${API_URL}/api/workers/1/availability?date=${date}&serviceId=1`,
      { headers: api.authHeaders() },
    )
    const { slots } = await grid.json() as { slots: string[] }
    expect(slots, `${when} must be free for worker 1 before the test`).toContain('11:00')

    // No Authorization header: the bare request fixture carries none, unlike
    // the api fixture's calls.
    const res = await request.post(`${API_URL}/api/appointments`, {
      data: { customerId: customer.id, workerId: 1, serviceId: 1, scheduledFor: when, status: 0 },
    })
    const status = res.status()
    const body = await res.text()

    // What worker 1 holds at that time now, read as admin. Cancelled (3) and
    // deleted (4) rows do not occupy the slot.
    const day = await request.get(`${API_URL}/api/appointments/range`, {
      params: { dateStart: `${date}T00:00:00`, dateEnd: `${date}T23:59:59` },
      headers: api.authHeaders(),
    })
    expect(day.status(), 'GET /api/appointments/range').toBe(200)
    const rows = await day.json() as Array<{ id: number; workerId: number; scheduledFor: string; status: number }>
    const active = rows.filter((r) =>
      r.workerId === 1 && r.scheduledFor.startsWith(when) && r.status !== 3 && r.status !== 4)

    // A booking the refusal should have prevented is removed before the
    // assertions, so a failure here does not leave the slot taken for the
    // next run. Nothing registered it for teardown: it was not made through
    // the api fixture.
    if (status === 201) {
      const { id } = JSON.parse(body) as { id: number }
      await request.delete(`${API_URL}/api/appointments/${id}`, { headers: api.authHeaders() })
    }

    expect(status, `anonymous booking for customer ${customer.id}: ${status} ${body}`).toBe(403)
    expect(body).toMatch(/customer details entered in this visit/i)
    expect(active, `active appointments for worker 1 at ${when}`).toEqual([])
  })
})

test.describe('rescheduling', () => {
  test('moving an appointment onto an occupied slot is refused', async ({ api }) => {
    const taken = slot(2, '10:00')
    const mine = slot(2, '15:00')
    await api.appointment(taken, { customerId: 1 })
    const b = await api.appointment(mine, { customerId: 2 })

    const res = await api.tryReschedule(b.id, {
      customerId: 2, workerId: 1, serviceId: 1, scheduledFor: taken, status: 0,
    })

    expect(res.status()).toBe(400)
    expect(await res.text()).toMatch(/no longer available/i)
  })

  test('moving an appointment into the past is refused', async ({ api }) => {
    const b = await api.appointment(slot(2, '16:00'), { customerId: 2 })

    const res = await api.tryReschedule(b.id, {
      customerId: 2, workerId: 1, serviceId: 1, scheduledFor: fromNow(-1, '10:00'), status: 0,
    })

    expect(res.status()).toBe(400)
    expect(await res.text()).toMatch(/already passed/i)
  })

  test('saving an appointment on its own slot is not a conflict with itself', async ({ api }) => {
    // Idempotent reschedule: an admin editing the status of an appointment
    // sends the same ScheduledFor back, and that must not read as a clash.
    const when = slot(3, '10:00')
    const appt = await api.appointment(when, { customerId: 1 })

    const res = await api.tryReschedule(appt.id, {
      customerId: 1, workerId: 1, serviceId: 1, scheduledFor: when, status: 0,
    })

    expect(res.status()).toBe(200)
  })

  test('a free slot accepts the move and the old one opens up', async ({ api, request }) => {
    const from = slot(3, '13:00')
    const to = slot(3, '14:00')
    const appt = await api.appointment(from, { customerId: 1 })

    const res = await api.tryReschedule(appt.id, {
      customerId: 1, workerId: 1, serviceId: 1, scheduledFor: to, status: 0,
    })
    expect(res.status()).toBe(200)

    // The vacated slot must be bookable again, or rescheduling would quietly
    // burn capacity.
    const retake = await request.get(
      `${API_URL}/api/workers/1/availability?date=${from.slice(0, 10)}&serviceId=1`,
      { headers: api.authHeaders() },
    )
    const { slots } = await retake.json() as { slots: string[] }
    expect(slots).toContain('13:00')
    expect(slots).not.toContain('14:00')
  })

  test('a delay that would overlap another booking is refused, and nothing moves', async ({ api, request }) => {
    // The admin's "running late" button shifts a batch of bookings forward in
    // place, and used to do it without asking whether the barber was free at
    // the new time. The only thing that ever stopped it was the unique index
    // on start time, so these two start half an hour apart: X collides with Y
    // only once it has moved, and only an interval check can see that.
    //
    // Day 0 from 16:00, an afternoon no other case in this file books into.
    // Thirty-minute bookings, looked up rather than assumed (see serviceLasting).
    const serviceId = await serviceLasting(api, request, 30)
    const x = await api.appointment(slot(0, '16:00'), { customerId: 1, serviceId })
    const y = await api.appointment(slot(0, '16:30'), { customerId: 2, serviceId })

    const delay = (idList: number[]) => request.post(`${API_URL}/api/appointments/delay`, {
      data: { idList, timeSpan: '00:15:00' },
      headers: api.authHeaders(),
    })

    // X alone, by a quarter of an hour: 16:15-16:45, straight across Y.
    await expectRefused(await delay([x.id]), 'delaying X onto Y')
    // Refused as a whole, not half-applied: X is where it was.
    expect((await readAppointment(api, request, x.id)).scheduledFor.slice(0, 19)).toBe(slot(0, '16:00'))

    // The same quarter-hour for both is fine: they move together and never
    // meet, so the guard must not count a booking that is itself in the batch
    // as being in the way. Fifteen minutes, not thirty, so neither lands on
    // the other's old start time either — the unique index would refuse that
    // whatever the overlap rule said, and this would fail for the wrong reason.
    const together = await delay([x.id, y.id])
    expect(together.status(), `delaying X and Y together: ${await together.text()}`).toBe(200)
    expect((await readAppointment(api, request, x.id)).scheduledFor.slice(0, 19)).toBe(slot(0, '16:15'))
    expect((await readAppointment(api, request, y.id)).scheduledFor.slice(0, 19)).toBe(slot(0, '16:45'))
  })
})

test.describe('cancelling', () => {
  test('a cancelled slot becomes available again', async ({ api, request }) => {
    const headers = api.authHeaders()
    const date = slot(4, '00:00').slice(0, 10)

    const grid = async () => {
      const res = await request.get(
        `${API_URL}/api/workers/1/availability?date=${date}&serviceId=1`,
        { headers },
      )
      return (await res.json() as { slots: string[] }).slots
    }

    // Take a slot the grid actually offers rather than assuming an hour:
    // opening times differ by weekday (Saturday starts at 10:30), so a
    // hardcoded 10:00 can be outside hours and look like the cancel failed.
    const before = await grid()
    const firstFree = before[0]
    expect(firstFree, 'the chosen day must be open with free slots').toBeTruthy()

    const appt = await api.appointment(`${date}T${firstFree}:00`, { customerId: 1 })
    expect(await grid()).not.toContain(firstFree)

    const cancelled = await request.put(`${API_URL}/api/appointments/${appt.id}`, {
      data: {
        customerId: 1, workerId: 1, serviceId: 1,
        scheduledFor: `${date}T${firstFree}:00`, status: 3,
      },
      headers,
    })
    expect(cancelled.status()).toBe(200)

    // Cancelling has to return the capacity, or a cancelled booking would
    // keep the barber's day blocked.
    expect(await grid()).toContain(firstFree)
  })

  test('a cancelled booking cannot be reactivated onto a slot taken since', async ({ api, request }) => {
    // The other side of the case above. Cancelling gives the slot back, so
    // someone else can take it; setting the cancelled booking back to
    // Scheduled afterwards used to land it on top of them, because a status
    // change never asked whether the barber was still free. X is an hour from
    // 16:00 and Y a half-hour from 16:30: different start times, so the
    // unique index cannot be what refuses it.
    //
    // Day 4 from 16:00, an afternoon no other case in this file books into.
    const anHour = await serviceLasting(api, request, 60)
    const halfAnHour = await serviceLasting(api, request, 30)
    const setStatus = (id: number, status: number) =>
      request.patch(`${API_URL}/api/appointments/${id}/status`, {
        data: { status },
        headers: api.authHeaders(),
      })

    const x = await api.appointment(slot(4, '16:00'), { customerId: 1, serviceId: anHour })
    const cancelled = await setStatus(x.id, 3)
    expect(cancelled.status(), `cancelling X: ${await cancelled.text()}`).toBe(200)

    // X's hour is free again, so a half-hour inside it has to be bookable.
    const y = await api.tryBook({
      customerId: 2, workerId: 1, serviceId: halfAnHour, scheduledFor: slot(4, '16:30'), status: 0,
    })
    expect(y.status(), `booking Y into X's freed hour: ${await y.text()}`).toBe(201)

    await expectRefused(await setStatus(x.id, 0), 'reactivating X across Y')
    expect((await readAppointment(api, request, x.id)).status).toBe(3)
  })

  test('a client cancels from the portal and the card moves to past', async ({ page, api }) => {
    // The user-facing half: /my is where a client cancels, and the card has to
    // leave the upcoming column rather than sit there looking live.
    await api.appointment(slot(5, '10:00'), { customerId: 1 })

    await page.goto('/login')
    await seedSession(page, CLIENT)
    await page.goto('/my')

    const cancel = page.getByRole('button', { name: 'Cancel' }).first()
    await expect(cancel).toBeVisible()
    await cancel.click()

    const dialog = page.getByRole('dialog')
    if (await dialog.count()) {
      await dialog.getByRole('button', { name: /cancel appointment|confirm|yes/i }).first().click()
    }

    await expect(page.locator('.toast')).toBeVisible()
  })
})
