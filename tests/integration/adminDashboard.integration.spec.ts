// Integration test for pages/admin/index.vue.
// Regression guard: "Revenue (30d)" and the top-services/top-workers panels
// come from GET /api/reports/summary, fetched once in onMounted. Unlike the
// KPI counts (Today/Scheduled/On Going), which are computed from the
// appointmentsStore and live-update because the store subscribes to the
// appointments SignalR hub, the reports summary was never refetched — so
// marking a booking Completed changed revenue on the server but the
// dashboard kept showing the load-time snapshot until a manual page reload.
import { describe, it, expect, vi, beforeAll, afterEach, afterAll } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { setupServer } from 'msw/node'
import { http, HttpResponse } from 'msw'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'

// The shop's zone is Kiritimati (UTC+14), the earliest on Earth, on purpose:
// see the "Today" case below for why it has to differ from every zone a test
// runner is likely to be in.
mockNuxtImport('useRuntimeConfig', () => () => ({
  public: { apiBase: 'http://localhost:8080', shopTimeZone: 'Pacific/Kiritimati' },
}))

mockNuxtImport('definePageMeta', () => vi.fn())

// Captures every onAppointmentsChanged registration (both the appointments
// store's own subscription and the dashboard's new reports subscription)
// so the test can fire them like the SignalR hub would.
const appointmentsCallbacks: Array<() => void> = []
const scheduleCallbacks: Array<() => void> = []

mockNuxtImport('useSignalR', () => () => ({
  connect: vi.fn().mockResolvedValue(undefined),
  disconnect: vi.fn(),
  disconnectAll: vi.fn(),
  isConnected: { value: false },
  onAppointmentsChanged: (cb: () => void) => {
    appointmentsCallbacks.push(cb)
    return vi.fn()
  },
  onScheduleChanged: (cb: () => void) => {
    scheduleCallbacks.push(cb)
    return vi.fn()
  },
  onWorkersChanged: vi.fn().mockReturnValue(vi.fn()),
  onCustomersChanged: vi.fn().mockReturnValue(vi.fn()),
  onServicesChanged: vi.fn().mockReturnValue(vi.fn()),
  onUsersChanged: vi.fn().mockReturnValue(vi.fn()),
}))

// ── MSW server ────────────────────────────────────────────────────────────────

let reportsCallCount = 0
let isOpenCallCount = 0

const server = setupServer(
  http.get('http://localhost:8080/api/appointments/all', () => HttpResponse.json([])),
  http.get('http://localhost:8080/api/workers/all', () => HttpResponse.json([])),
  http.get('http://localhost:8080/api/customers/all', () => HttpResponse.json([])),
  http.get('http://localhost:8080/api/working-hours/is-open', () => {
    isOpenCallCount += 1
    return HttpResponse.json({ isOpen: isOpenCallCount === 1 })
  }),
  http.get('http://localhost:8080/api/reports/summary', () => {
    reportsCallCount += 1
    const revenue = reportsCallCount === 1 ? 100 : 250
    return HttpResponse.json({
      totalRevenue: revenue,
      revenueLast30Days: revenue,
      completedCount: reportsCallCount,
      cancelledCount: 0,
      cancellationRate: 0,
      topServicesByRevenue: [],
      topWorkersByRevenue: [],
    })
  }),
)

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }))
afterEach(() => {
  server.resetHandlers()
  appointmentsCallbacks.length = 0
  scheduleCallbacks.length = 0
  reportsCallCount = 0
  isOpenCallCount = 0
})
afterAll(() => server.close())

// ── Helpers ───────────────────────────────────────────────────────────────────

async function mountDashboard() {
  setActivePinia(createPinia())
  const { default: Page } = await import('~/pages/admin/index.vue')
  const wrapper = mount(Page, {
    global: {
      plugins: [createPinia()],
      // The status badge translates its label, and this mount has no i18n
      // instance. Stubbed: what these cases check is which rows are listed,
      // not how a status reads. Without it, any case with a booking in the
      // tables failed to render them at all.
      stubs: { AppointmentsStatusBadge: true, StatusBadge: true },
    },
  })
  await flushPromises()
  return wrapper
}

// ── Tests ─────────────────────────────────────────────────────────────────────

describe('/admin dashboard — revenue live updates', () => {
  it('loads the revenue summary on mount', async () => {
    const wrapper = await mountDashboard()

    expect(wrapper.text()).toContain('$100.00')
  })

  it('refetches revenue when the appointments hub pushes a change (e.g. a completed booking)', async () => {
    const wrapper = await mountDashboard()
    expect(wrapper.text()).toContain('$100.00')
    expect(reportsCallCount).toBe(1)

    // Simulate the backend's AppointmentsChanged broadcast, fired on every
    // appointment mutation including ChangeStatus → Completed.
    appointmentsCallbacks.forEach((cb) => cb())
    await flushPromises()

    expect(reportsCallCount).toBe(2)
    expect(wrapper.text()).toContain('$250.00')
  })
})

describe("/admin dashboard — Today is the shop's today", () => {
  afterEach(() => {
    vi.useRealTimers()
  })

  it("counts the appointments on the shop's date, not the browser's", async () => {
    // 2026-11-28T10:30Z is 00:30 on Sunday the 29th in the shop (UTC+14), and
    // still the 28th in UTC, in Sao Paulo (UTC-3) and in Auckland (UTC+13).
    // So whichever of those this runs in, the browser's date is the 28th and
    // the shop's is the 29th. The dashboard used to take the browser's: it
    // would count the 28th's booking here, and miss the 29th's.
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-11-28T10:30:00Z'))

    const booking = (id: number, scheduledFor: string, customerName: string) => ({
      id,
      workerId: 1,
      workerName: 'James Carter',
      customerId: id,
      customerName,
      serviceId: 1,
      serviceName: 'Haircut',
      scheduledFor,
      status: 0,
      extraDetails: '',
      createdAt: '2026-11-01T10:00:00',
    })
    server.use(
      http.get('http://localhost:8080/api/appointments/all', () => HttpResponse.json([
        booking(1, '2026-11-29T09:00:00', 'Shop Today'),
        booking(2, '2026-11-28T15:00:00', 'Browser Today'),
      ])),
    )

    const wrapper = await mountDashboard()

    const todayCard = wrapper.findAll('.card')
      .find((card) => card.find('p').exists() && card.find('p').text() === 'Today')
    expect(todayCard?.text()).toBe('Today1')

    const todayTable = wrapper.findAll('.card')
      .find((card) => card.text().includes("Today's appointments"))
    expect(todayTable?.text()).toContain('Shop Today')
    expect(todayTable?.text()).not.toContain('Browser Today')
  })
})

describe('/admin dashboard — shop status live updates', () => {
  it('refreshes the Shop Open/Closed badge when the schedule hub pushes a change', async () => {
    const wrapper = await mountDashboard()
    expect(wrapper.text()).toContain('Shop Open')

    // Simulate the backend's ScheduleChanged broadcast — e.g. another admin
    // just added an exceptional closure for right now.
    scheduleCallbacks.forEach((cb) => cb())
    await flushPromises()

    expect(wrapper.text()).toContain('Shop Closed')
  })
})
