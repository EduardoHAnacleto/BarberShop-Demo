// The appointments list must show a customer's, worker's or service's current
// name, not the one it had when the list was last cached.
//
// GET /api/appointments/all is cached in Redis for up to ten minutes, and every
// row carries customerName, workerName and serviceName, joined in when the list
// was loaded. A write invalidates only its own cache: renaming a customer bumps
// "customers", not "appointments". So an admin who corrects a customer's name
// saw the customers page update at once while the appointments page and the
// dashboard, both built from this list, kept the old name for as long as the
// cached entry lived.
//
// Each case below primes the cache with one read, renames the entity, reads
// again, and expects the new name. Asserted at the API: the admin page renders
// whatever this endpoint returns, so this is where the stale name comes from.
//
// One caveat on reading a failure: any appointment write anywhere invalidates
// the whole list, so when other specs run alongside, a booking of theirs
// between the two reads refreshes the list and a case can pass on an API that
// still has the bug. The reverse cannot happen — a correct API never serves
// the old name — so a failure here is always real.
import type { APIRequestContext } from '@playwright/test'
import { test, expect, API_URL, uniqueSuffix, type Fixtures } from './fixtures'

/**
 * This spec's own stretch of the calendar, clear of every other spec's:
 * booking-rules uses 1000-4000 days out, dashboard-charts 4100-4900,
 * appointments 5000-5800. Snapped to a Monday so the day keeps full hours.
 *
 * The shop's calendar is not what is under test here, but the booking has to
 * be accepted for there to be a row to read, and a slot left behind by a
 * killed run would refuse it.
 */
const RUN_MONDAY = (() => {
  const d = new Date()
  d.setDate(d.getDate() + 5900 + Math.floor(Math.random() * 700))
  while (d.getDay() !== 1) d.setDate(d.getDate() + 1)
  return d
})()

/** Wall-clock in the shop's zone, which is what the API stores. No Z, no offset. */
function slot(hhmm: string): string {
  const pad = (n: number) => String(n).padStart(2, '0')
  const d = RUN_MONDAY
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${hhmm}:00`
}

interface AppointmentRow {
  id: number
  customerName: string
  workerName: string
  serviceName: string
}

/** One appointment as GET /api/appointments/all — the cached list — shows it. */
async function listed(api: Fixtures, request: APIRequestContext, id: number): Promise<AppointmentRow> {
  const res = await request.get(`${API_URL}/api/appointments/all`, { headers: api.authHeaders() })
  expect(res.status(), 'GET /api/appointments/all').toBe(200)
  const row = (await res.json() as AppointmentRow[]).find((r) => r.id === id)
  expect(row, `appointment ${id} in /api/appointments/all`).toBeDefined()
  return row!
}

/**
 * Renames a record through its own admin endpoint, then confirms the record
 * itself now has the new name.
 *
 * PUT replaces the whole record — the service maps every field of the body
 * onto the entity — so the body is the record as the API holds it, with only
 * the name changed. Sending just the name would blank the email, the price,
 * and the rest.
 *
 * The read-back is what makes a failure below unambiguous: the record says the
 * new name, so if the appointments list says the old one, the list is stale.
 */
async function rename(
  api: Fixtures,
  request: APIRequestContext,
  path: string,
  id: number,
  name: string,
  adjust: (body: Record<string, unknown>) => Record<string, unknown> = (body) => body,
): Promise<void> {
  const headers = api.authHeaders()
  const current = await request.get(`${API_URL}${path}/${id}`, { headers })
  expect(current.status(), `GET ${path}/${id}`).toBe(200)
  const body = adjust({ ...await current.json() as Record<string, unknown>, name })

  const put = await request.put(`${API_URL}${path}/${id}`, { data: body, headers })
  expect(put.ok(), `PUT ${path}/${id}: ${put.status()} ${await put.text()}`).toBe(true)

  const after = await request.get(`${API_URL}${path}/${id}`, { headers })
  expect((await after.json() as { name: string }).name, `${path}/${id} after the rename`).toBe(name)
}

// Every record here is the test's own, created through the fixture and
// registered for teardown by id, so a rename does not lose track of it. Each
// case books on its own hour, so the three never compete for a slot.
test.describe('the appointments list after a rename', () => {
  test('shows a renamed customer under the new name', async ({ api, request }) => {
    const customer = await api.customer()
    const appt = await api.appointment(slot('09:00'), { customerId: customer.id })

    // Primes the cache, and proves it holds the old name.
    expect((await listed(api, request, appt.id)).customerName).toBe(customer.name)

    const renamed = `Renamed Cust ${uniqueSuffix()}`
    await rename(api, request, '/api/customers', customer.id, renamed)

    expect(
      (await listed(api, request, appt.id)).customerName,
      'the appointments list still shows the customer\'s old name: renaming a customer does not invalidate the cached list',
    ).toBe(renamed)
  })

  test('shows a renamed worker under the new name', async ({ api, request }) => {
    const worker = await api.worker()
    const appt = await api.appointment(slot('10:00'), { workerId: worker.id })

    expect((await listed(api, request, appt.id)).workerName).toBe(worker.name)

    const renamed = `Renamed Worker ${uniqueSuffix()}`
    await rename(api, request, '/api/workers', worker.id, renamed, (body) => ({
      ...body,
      // The update rebuilds the worker's services from servicesId, which the
      // GET always returns empty; the services themselves come back as
      // providedServices. Carried across, so the rename changes nothing else.
      servicesId: (body.providedServices as Array<{ id: number }> | undefined ?? []).map((s) => s.id),
    }))

    expect(
      (await listed(api, request, appt.id)).workerName,
      'the appointments list still shows the worker\'s old name: renaming a worker does not invalidate the cached list',
    ).toBe(renamed)
  })

  test('shows a renamed service under the new name', async ({ api, request }) => {
    const service = await api.service()
    const appt = await api.appointment(slot('11:00'), { serviceId: service.id })

    expect((await listed(api, request, appt.id)).serviceName).toBe(service.name)

    const renamed = `Renamed Svc ${uniqueSuffix()}`
    await rename(api, request, '/api/services', service.id, renamed)

    expect(
      (await listed(api, request, appt.id)).serviceName,
      'the appointments list still shows the service\'s old name: renaming a service does not invalidate the cached list',
    ).toBe(renamed)
  })
})
