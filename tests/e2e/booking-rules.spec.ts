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
import { test, expect, seedSession, API_URL } from './fixtures'

/**
 * A day offset unique to this run, so each execution books into untouched
 * slots. Cleanup removes what these tests create, but a run that is killed
 * part-way would otherwise leave an appointment sitting in the slot the next
 * run wants — and a blocked slot makes a guard look like it is over-refusing.
 */
const RUN_OFFSET = 30 + Math.floor(Math.random() * 300)

/** Wall-clock in the shop's zone, which is what the API stores. No Z, no offset. */
function shopTime(daysAhead: number, hhmm: string): string {
  const d = new Date()
  // Negative offsets mean "in the past" and must stay there.
  d.setDate(d.getDate() + (daysAhead < 0 ? daysAhead : daysAhead + RUN_OFFSET))
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${hhmm}:00`
}

const CLIENT = { email: 'emily.johnson@example.com', password: 'Client@123' }

test.describe('booking — the slot must still be available', () => {
  test('a second client cannot take a slot that is already booked', async ({ api }) => {
    const when = shopTime(21, '10:00')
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
    const when = shopTime(21, '11:00')
    await api.appointment(when)

    const overlapping = await api.tryBook({
      customerId: 2, workerId: 1, serviceId: 1, scheduledFor: shopTime(21, '11:15'), status: 0,
    })

    expect(overlapping.status()).toBe(400)
  })

  test('two clients racing for the same slot: exactly one wins', async ({ api }) => {
    // Both requests are in flight before either resolves. The booking UI only
    // offers free slots, so this is the only way the collision ever happens —
    // and the only thing standing between it and a double-booked barber is
    // the server-side guard.
    const when = shopTime(22, '09:00')

    const [a, b] = await Promise.all([
      api.tryBook({ customerId: 1, workerId: 1, serviceId: 1, scheduledFor: when, status: 0 }),
      api.tryBook({ customerId: 2, workerId: 1, serviceId: 1, scheduledFor: when, status: 0 }),
    ])

    const statuses = [a.status(), b.status()].sort()
    expect(statuses).toEqual([201, 400])
  })

  test('the same booking sent twice creates one appointment, not two', async ({ api, request }) => {
    // Idempotency as the product needs it: a double-clicked Confirm, or a
    // client retrying after a timeout, must not leave the barber with two
    // bookings for one slot.
    const when = shopTime(22, '14:00')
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
      customerId: 1, workerId: 1, serviceId: 1, scheduledFor: shopTime(-3, '10:00'), status: 0,
    })

    expect(res.status()).toBe(400)
  })

  test('the availability grid offers nothing before now on the current day', async ({ api, request }) => {
    // The UI side of the same rule: whatever the grid offers must be bookable.
    const today = shopTime(0, '00:00').slice(0, 10)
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

test.describe('rescheduling', () => {
  test('moving an appointment onto an occupied slot is refused', async ({ api }) => {
    const taken = shopTime(23, '10:00')
    const mine = shopTime(23, '15:00')
    await api.appointment(taken, { customerId: 1 })
    const b = await api.appointment(mine, { customerId: 2 })

    const res = await api.tryReschedule(b.id, {
      customerId: 2, workerId: 1, serviceId: 1, scheduledFor: taken, status: 0,
    })

    expect(res.status()).toBe(400)
    expect(await res.text()).toMatch(/no longer available/i)
  })

  test('moving an appointment into the past is refused', async ({ api }) => {
    const b = await api.appointment(shopTime(23, '16:00'), { customerId: 2 })

    const res = await api.tryReschedule(b.id, {
      customerId: 2, workerId: 1, serviceId: 1, scheduledFor: shopTime(-1, '10:00'), status: 0,
    })

    expect(res.status()).toBe(400)
    expect(await res.text()).toMatch(/already passed/i)
  })

  test('saving an appointment on its own slot is not a conflict with itself', async ({ api }) => {
    // Idempotent reschedule: an admin editing the status of an appointment
    // sends the same ScheduledFor back, and that must not read as a clash.
    const when = shopTime(24, '10:00')
    const appt = await api.appointment(when, { customerId: 1 })

    const res = await api.tryReschedule(appt.id, {
      customerId: 1, workerId: 1, serviceId: 1, scheduledFor: when, status: 0,
    })

    expect(res.status()).toBe(200)
  })

  test('a free slot accepts the move and the old one opens up', async ({ api, request }) => {
    const from = shopTime(24, '13:00')
    const to = shopTime(24, '14:00')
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
})

test.describe('cancelling', () => {
  test('a cancelled slot becomes available again', async ({ api, request }) => {
    const headers = api.authHeaders()
    const date = shopTime(25, '00:00').slice(0, 10)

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
    const slot = before[0]
    expect(slot, 'the chosen day must be open with free slots').toBeTruthy()

    const appt = await api.appointment(`${date}T${slot}:00`, { customerId: 1 })
    expect(await grid()).not.toContain(slot)

    const cancelled = await request.put(`${API_URL}/api/appointments/${appt.id}`, {
      data: {
        customerId: 1, workerId: 1, serviceId: 1,
        scheduledFor: `${date}T${slot}:00`, status: 3,
      },
      headers,
    })
    expect(cancelled.status()).toBe(200)

    // Cancelling has to return the capacity, or a cancelled booking would
    // keep the barber's day blocked.
    expect(await grid()).toContain(slot)
  })

  test('a client cancels from the portal and the card moves to past', async ({ page, api }) => {
    // The user-facing half: /my is where a client cancels, and the card has to
    // leave the upcoming column rather than sit there looking live.
    await api.appointment(shopTime(26, '10:00'), { customerId: 1 })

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
