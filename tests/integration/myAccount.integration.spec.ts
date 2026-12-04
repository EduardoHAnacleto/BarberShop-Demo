// Integration tests for the /my client portal.
//
// This page had no dedicated coverage at all, which is why its decomposition
// was kept deliberately conservative. It is also the page with the widest
// surface: profile editing, password change, appointment classification,
// cancel, reschedule, reviews and the waitlist, each with its own failure path.
//
// Mounts the real component and intercepts at the network level with MSW, so
// what is exercised is the whole stack — composable, request, response
// handling and render — rather than a mock of it.
import { describe, it, expect, vi, beforeAll, afterEach, afterAll } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import type { VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { setupServer } from 'msw/node'
import { http, HttpResponse, delay } from 'msw'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import en from '~/i18n/locales/en.json'
import { AppointmentStatus } from '~/types'
import type { Appointment, Customer, Review, WaitlistEntry } from '~/types'

// ── Nuxt composable mocks ─────────────────────────────────────────────────────

mockNuxtImport('useRuntimeConfig', () => () => ({
  public: { apiBase: 'http://localhost:8080', shopTimeZone: 'Pacific/Auckland' },
}))

mockNuxtImport('definePageMeta', () => vi.fn())

// The navbar is a sibling concern: it has its own /users/me call and pulls in
// LocaleSwitcher, which needs the Nuxt i18n module rather than plain vue-i18n.
// Mocked at the module path because Nuxt resolves component auto-imports at
// compile time, so a VTU `stubs` entry keyed by the tag name never applies.
vi.mock('~/components/layout/PublicNavbar.vue', () => ({
  default: { name: 'LayoutPublicNavbar', template: '<nav data-test="navbar" />' },
}))

const mockNavigateTo = vi.hoisted(() => vi.fn())
mockNuxtImport('navigateTo', () => mockNavigateTo)

// userId drives loadData's first branch; logout is asserted after a password
// change, which revokes every session server-side.
const mockUserId = vi.hoisted(() => ({ value: '42' as string | null }))
const mockLogout = vi.hoisted(() => vi.fn())
mockNuxtImport('useAuth', () => () => ({
  userId: mockUserId,
  logout: mockLogout,
  isLoggedIn: { value: true },
  isAdmin: { value: false },
  userEmail: { value: 'client@example.com' },
  login: vi.fn(),
  loginWithGoogle: vi.fn(),
}))

// Toasts are the page's only channel for several outcomes, so they are asserted
// rather than rendered.
const mockToastSuccess = vi.hoisted(() => vi.fn())
const mockToastError = vi.hoisted(() => vi.fn())
mockNuxtImport('useToast', () => () => ({
  success: mockToastSuccess,
  error: mockToastError,
  warning: vi.fn(),
  info: vi.fn(),
  add: vi.fn(),
  remove: vi.fn(),
  toasts: { value: [] },
}))

// ── Fixtures ──────────────────────────────────────────────────────────────────

const API = 'http://localhost:8080'

// Far enough either side of "now" that the active/past split cannot be flipped
// by the machine clock or the runner's timezone.
const FUTURE = '2099-06-01T10:00:00'
const PAST = '2001-06-01T10:00:00'

const customer: Customer = {
  id: 7,
  name: 'Alice Silva',
  email: 'alice@example.com',
  phoneNumber: '+64 21 555 0000',
  dateOfBirth: '1990-04-01',
}

function appt(over: Partial<Appointment> = {}): Appointment {
  return {
    id: 1,
    workerId: 3,
    workerName: 'John Carter',
    customerId: 7,
    customerName: 'Alice Silva',
    serviceId: 5,
    serviceName: 'Haircut',
    scheduledFor: FUTURE,
    status: AppointmentStatus.Scheduled,
    extraDetails: '',
    createdAt: '2024-01-01T00:00:00Z',
    ...over,
  }
}

const upcoming = appt({ id: 1, scheduledFor: FUTURE, status: AppointmentStatus.Scheduled })
const completed = appt({ id: 2, scheduledFor: PAST, status: AppointmentStatus.Completed })

// Mutable per-test state for the default handlers.
let appointmentsResponse: Appointment[] = []
let reviewsResponse: Review[] = []
let waitlistResponse: WaitlistEntry[] = []

const server = setupServer(
  http.get(`${API}/users/me`, () =>
    HttpResponse.json({ id: 42, email: 'alice@example.com', userRole: 0, customerId: 7, workerId: null }),
  ),
  http.get(`${API}/api/customers/me`, () => HttpResponse.json(customer)),
  http.get(`${API}/api/appointments/customer/:id`, () => HttpResponse.json(appointmentsResponse)),
  http.get(`${API}/api/reviews/mine`, () => HttpResponse.json(reviewsResponse)),
  http.get(`${API}/api/customers/me/loyalty`, () =>
    HttpResponse.json({ completedVisits: 3, visitsForReward: 10, visitsUntilReward: 7, rewardReady: false }),
  ),
  http.get(`${API}/api/waitlist/mine`, () => HttpResponse.json(waitlistResponse)),
)

beforeAll(() => server.listen({ onUnhandledRequest: 'warn' }))

afterEach(() => {
  server.resetHandlers()
  vi.clearAllMocks()
  mockUserId.value = '42'
  appointmentsResponse = []
  reviewsResponse = []
  waitlistResponse = []
})

afterAll(() => server.close())

// ── Helpers ───────────────────────────────────────────────────────────────────

async function mountPage(): Promise<VueWrapper> {
  const { default: Page } = await import('~/pages/my.vue')
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en, 'pt-BR': en } })

  const wrapper = mount(Page, {
    global: {
      plugins: [createPinia(), i18n],
      stubs: {
        NuxtLink: { template: '<a><slot /></a>' },
        // UiModal teleports to <body>, which puts the reschedule and review
        // dialogs outside the wrapper's element tree. Stubbing Teleport renders
        // them in place so they can be queried like the rest of the page.
        teleport: true,
      },
    },
  })

  await flushPromises()
  await new Promise((r) => setTimeout(r, 20))
  await flushPromises()
  return wrapper
}

// Finds a button by its exact visible label.
function buttonByText(wrapper: VueWrapper, label: string) {
  return wrapper.findAll('button').find((b) => b.text().trim() === label)
}

// ── Loading outcomes ──────────────────────────────────────────────────────────

describe('/my — load outcomes', () => {
  it('renders the profile once the data arrives', async () => {
    appointmentsResponse = [upcoming]
    const wrapper = await mountPage()

    expect(wrapper.text()).toContain('Alice Silva')
    expect(wrapper.text()).toContain('alice@example.com')
    expect(wrapper.text()).toContain('Haircut')
  })

  it('shows a retryable error instead of a blank page when the load fails', async () => {
    // The bug this covers: the catch only fired a toast, which fades after six
    // seconds. customer stayed null and noProfile stayed false, so none of the
    // template's branches matched and an authenticated user was left with the
    // page title and nothing else — no error, no way to retry.
    server.use(http.get(`${API}/api/customers/me`, () => HttpResponse.json(null, { status: 500 })))

    const wrapper = await mountPage()

    expect(wrapper.text()).toContain("Couldn't load this")
    expect(buttonByText(wrapper, 'Try again')).toBeTruthy()
    expect(wrapper.text()).not.toContain('Alice Silva')
  })

  it('recovers when the retry succeeds', async () => {
    let failNext = true
    server.use(
      http.get(`${API}/api/customers/me`, () => {
        if (failNext) {
          failNext = false
          return HttpResponse.json(null, { status: 500 })
        }
        return HttpResponse.json(customer)
      }),
    )

    const wrapper = await mountPage()
    expect(wrapper.text()).toContain("Couldn't load this")

    await buttonByText(wrapper, 'Try again')!.trigger('click')
    await flushPromises()
    await new Promise((r) => setTimeout(r, 20))
    await flushPromises()

    expect(wrapper.text()).toContain('Alice Silva')
    expect(wrapper.text()).not.toContain("Couldn't load this")
  })

  it('distinguishes "no linked profile" from a failure', async () => {
    server.use(
      http.get(`${API}/users/me`, () =>
        HttpResponse.json({ id: 42, email: 'a@b.com', userRole: 0, customerId: null, workerId: null }),
      ),
    )

    const wrapper = await mountPage()

    expect(wrapper.text()).toContain('No customer profile is linked to this account')
    expect(wrapper.text()).not.toContain("Couldn't load this")
  })

  it('treats a missing session as "no profile" without calling the API', async () => {
    mockUserId.value = null
    const wrapper = await mountPage()
    expect(wrapper.text()).toContain('No customer profile is linked to this account')
  })

  it('still renders the profile when the best-effort loads all fail', async () => {
    // reviews, loyalty and waitlist are enrichment. A failure in any of them
    // must never take down the profile the page exists to show.
    appointmentsResponse = [upcoming]
    server.use(
      http.get(`${API}/api/reviews/mine`, () => HttpResponse.json(null, { status: 500 })),
      http.get(`${API}/api/customers/me/loyalty`, () => HttpResponse.json(null, { status: 500 })),
      http.get(`${API}/api/waitlist/mine`, () => HttpResponse.json(null, { status: 500 })),
    )

    const wrapper = await mountPage()

    expect(wrapper.text()).toContain('Alice Silva')
    expect(wrapper.text()).toContain('Haircut')
    expect(wrapper.text()).not.toContain("Couldn't load this")
  })
})

// ── Appointment classification ────────────────────────────────────────────────

describe('/my — appointment split', () => {
  it('puts a future Scheduled appointment in the upcoming column only', async () => {
    appointmentsResponse = [upcoming]
    const wrapper = await mountPage()

    expect(wrapper.text()).toContain('Upcoming & Ongoing')
    expect(wrapper.text()).toContain('No past appointments yet')
  })

  it('puts a completed appointment in the past column only', async () => {
    appointmentsResponse = [completed]
    const wrapper = await mountPage()

    expect(wrapper.text()).toContain('No upcoming appointments')
    expect(wrapper.text()).toContain('Past Appointments')
  })

  it('classifies a Scheduled appointment whose time has passed as past', async () => {
    // Not merely cosmetic: the equivalent gap in the worker portal made
    // running-late appointments belong to no column at all and vanish.
    appointmentsResponse = [appt({ id: 9, scheduledFor: PAST, status: AppointmentStatus.Scheduled })]
    const wrapper = await mountPage()

    expect(wrapper.text()).toContain('No upcoming appointments')
    expect(wrapper.text()).not.toContain('No past appointments yet')
  })

  it('keeps an OnGoing appointment in the upcoming column even when its start has passed', async () => {
    appointmentsResponse = [appt({ id: 10, scheduledFor: PAST, status: AppointmentStatus.OnGoing })]
    const wrapper = await mountPage()

    expect(wrapper.text()).not.toContain('No upcoming appointments')
    expect(wrapper.text()).toContain('No past appointments yet')
  })
})

// ── Cancel ────────────────────────────────────────────────────────────────────

describe('/my — cancelling', () => {
  it('moves the card to the past column after a successful cancel', async () => {
    appointmentsResponse = [upcoming]
    let cancelled: unknown = null
    server.use(
      http.post(`${API}/api/appointments/cancel`, async ({ request }) => {
        cancelled = await request.json()
        return HttpResponse.json(null, { status: 204 })
      }),
    )

    const wrapper = await mountPage()
    expect(wrapper.text()).toContain('No past appointments yet')

    await buttonByText(wrapper, 'Cancel appointment')!.trigger('click')
    await flushPromises()

    expect(cancelled).toEqual({ idList: [1] })
    expect(mockToastSuccess).toHaveBeenCalledWith('Appointment cancelled')
    // The local status is updated so the split recomputes without a refetch.
    expect(wrapper.text()).not.toContain('No past appointments yet')
    expect(wrapper.text()).toContain('No upcoming appointments')
  })

  it('leaves the card in place and reports the API message when the cancel fails', async () => {
    appointmentsResponse = [upcoming]
    server.use(
      http.post(`${API}/api/appointments/cancel`, () =>
        HttpResponse.text('Too close to the appointment time', { status: 400 }),
      ),
    )

    const wrapper = await mountPage()
    await buttonByText(wrapper, 'Cancel appointment')!.trigger('click')
    await flushPromises()

    expect(mockToastError).toHaveBeenCalledWith('Too close to the appointment time')
    expect(wrapper.text()).toContain('No past appointments yet')
  })
})

// ── Reschedule ────────────────────────────────────────────────────────────────

describe('/my — rescheduling', () => {
  async function openRescheduleModal() {
    appointmentsResponse = [upcoming]
    const wrapper = await mountPage()
    await buttonByText(wrapper, 'Reschedule')!.trigger('click')
    await flushPromises()
    return wrapper
  }

  it('loads the slots for the chosen day', async () => {
    server.use(
      http.get(`${API}/api/workers/:id/availability`, () =>
        HttpResponse.json({ workerId: 3, serviceId: 5, date: '2099-07-01', slots: ['09:00', '09:30'], isOpen: true }),
      ),
    )

    const wrapper = await openRescheduleModal()
    const input = wrapper.find('#reschedule-date')
    await input.setValue('2099-07-01')
    await input.trigger('change')
    await flushPromises()

    expect(wrapper.text()).toContain('09:00')
    expect(wrapper.text()).toContain('09:30')
  })

  it('discards a stale availability response that resolves after a newer one', async () => {
    // The race guard. Typing a date by hand fires @change on each edit in some
    // browsers, so several requests can be in flight; before the request id,
    // whichever answered last won regardless of the date it described.
    server.use(
      http.get(`${API}/api/workers/:id/availability`, async ({ request }) => {
        const date = new URL(request.url).searchParams.get('date')
        if (date === '2099-07-01') {
          // The superseded one: slow, and must not be applied.
          await delay(80)
          return HttpResponse.json({ workerId: 3, serviceId: 5, date, slots: ['08:00'], isOpen: true })
        }
        return HttpResponse.json({ workerId: 3, serviceId: 5, date, slots: ['15:00'], isOpen: true })
      }),
    )

    const wrapper = await openRescheduleModal()
    const input = wrapper.find('#reschedule-date')

    await input.setValue('2099-07-01')
    await input.trigger('change')

    await input.setValue('2099-07-02')
    await input.trigger('change')
    await flushPromises()

    // Let the first, slower request land.
    await new Promise((r) => setTimeout(r, 120))
    await flushPromises()

    expect(wrapper.text()).toContain('15:00')
    expect(wrapper.text()).not.toContain('08:00')
  })

  it('sends the chosen day and time as a single wall-clock string', async () => {
    let sent: Record<string, unknown> | null = null
    server.use(
      http.get(`${API}/api/workers/:id/availability`, () =>
        HttpResponse.json({ workerId: 3, serviceId: 5, date: '2099-07-01', slots: ['09:00'], isOpen: true }),
      ),
      http.put(`${API}/api/appointments/:id`, async ({ request }) => {
        sent = (await request.json()) as Record<string, unknown>
        return HttpResponse.json({ ...upcoming, scheduledFor: '2099-07-01T09:00:00' })
      }),
    )

    const wrapper = await openRescheduleModal()
    const input = wrapper.find('#reschedule-date')
    await input.setValue('2099-07-01')
    await input.trigger('change')
    await flushPromises()

    await buttonByText(wrapper, '09:00')!.trigger('click')
    await buttonByText(wrapper, 'Confirm')!.trigger('click')
    await flushPromises()

    // No Z and no offset: the API stores a naive shop wall-clock, so appending
    // one here would shift every booking by the viewer's offset.
    expect(sent!.scheduledFor).toBe('2099-07-01T09:00:00')
    expect(mockToastSuccess).toHaveBeenCalledWith('Appointment rescheduled')
  })
})

// ── Reviews ───────────────────────────────────────────────────────────────────

describe('/my — leaving a review', () => {
  it('offers the review action only on a completed appointment without one', async () => {
    appointmentsResponse = [completed]
    const wrapper = await mountPage()
    expect(buttonByText(wrapper, 'Leave a review')).toBeTruthy()
  })

  it('hides the review action once a review exists for that appointment', async () => {
    appointmentsResponse = [completed]
    reviewsResponse = [{
      id: 1, appointmentId: 2, customerId: 7, customerName: 'Alice Silva',
      workerId: 3, workerName: 'John Carter', serviceName: 'Haircut',
      rating: 5, comment: 'Great', createdAt: '2024-02-01T00:00:00Z',
    }]

    const wrapper = await mountPage()
    expect(buttonByText(wrapper, 'Leave a review')).toBeUndefined()
  })

  it('submits the rating and replaces the action with the score', async () => {
    appointmentsResponse = [completed]
    let sent: Record<string, unknown> | null = null
    server.use(
      http.post(`${API}/api/reviews`, async ({ request }) => {
        sent = (await request.json()) as Record<string, unknown>
        return HttpResponse.json({
          id: 99, appointmentId: 2, customerId: 7, customerName: 'Alice Silva',
          workerId: 3, workerName: 'John Carter', serviceName: 'Haircut',
          rating: 4, comment: 'Nice', createdAt: '2024-02-01T00:00:00Z',
        })
      }),
    )

    const wrapper = await mountPage()
    await buttonByText(wrapper, 'Leave a review')!.trigger('click')
    await flushPromises()

    // Star buttons carry a pluralised aria-label.
    const fourth = wrapper.findAll('button').find((b) => b.attributes('aria-label') === '4 stars')
    await fourth!.trigger('click')
    await buttonByText(wrapper, 'Submit review')!.trigger('click')
    await flushPromises()

    expect(sent).toEqual({ appointmentId: 2, rating: 4, comment: '' })
    expect(mockToastSuccess).toHaveBeenCalledWith('Thanks for your feedback!')
    expect(buttonByText(wrapper, 'Leave a review')).toBeUndefined()
  })

  it('does not submit without a rating', async () => {
    appointmentsResponse = [completed]
    let called = false
    server.use(http.post(`${API}/api/reviews`, () => { called = true; return HttpResponse.json({}) }))

    const wrapper = await mountPage()
    await buttonByText(wrapper, 'Leave a review')!.trigger('click')
    await flushPromises()

    const submit = buttonByText(wrapper, 'Submit review')!
    expect(submit.attributes('disabled')).toBeDefined()
    await submit.trigger('click')
    await flushPromises()
    expect(called).toBe(false)
  })
})

// ── Profile editing ───────────────────────────────────────────────────────────

describe('/my — profile editing', () => {
  it('persists the edited fields and shows the server copy', async () => {
    let sent: Record<string, unknown> | null = null
    server.use(
      http.put(`${API}/api/customers/me`, async ({ request }) => {
        sent = (await request.json()) as Record<string, unknown>
        return HttpResponse.json({ ...customer, name: 'Alice Souza' })
      }),
    )

    const wrapper = await mountPage()
    await buttonByText(wrapper, 'Edit')!.trigger('click')

    await wrapper.find('#edit-name').setValue('  Alice Souza  ')
    await wrapper.find('form.space-y-4').trigger('submit.prevent')
    await flushPromises()

    // Trimmed on the way out.
    expect(sent!.name).toBe('Alice Souza')
    expect(wrapper.text()).toContain('Alice Souza')
    expect(mockToastSuccess).toHaveBeenCalledWith('Profile updated')
  })
})

// ── Change password ───────────────────────────────────────────────────────────

describe('/my — changing the password', () => {
  async function openPasswordForm() {
    const wrapper = await mountPage()
    await buttonByText(wrapper, 'Change password')!.trigger('click')
    return wrapper
  }

  async function fill(wrapper: VueWrapper, current: string, next: string, confirm: string) {
    await wrapper.find('#pw-current').setValue(current)
    await wrapper.find('#pw-next').setValue(next)
    await wrapper.find('#pw-confirm').setValue(confirm)
    await wrapper.find('form.space-y-3').trigger('submit.prevent')
    await flushPromises()
  }

  it('rejects a password below the shared minimum without calling the API', async () => {
    let called = false
    server.use(http.post(`${API}/api/auth/change-password`, () => { called = true; return HttpResponse.text('ok') }))

    const wrapper = await openPasswordForm()
    await fill(wrapper, 'current-pw', 'short', 'short')

    expect(mockToastError).toHaveBeenCalledWith('New password must be at least 8 characters')
    expect(called).toBe(false)
  })

  it('rejects a mismatched confirmation without calling the API', async () => {
    let called = false
    server.use(http.post(`${API}/api/auth/change-password`, () => { called = true; return HttpResponse.text('ok') }))

    const wrapper = await openPasswordForm()
    await fill(wrapper, 'current-pw', 'longenough1', 'longenough2')

    expect(mockToastError).toHaveBeenCalledWith('New passwords do not match')
    expect(called).toBe(false)
  })

  it('signs the user out on success, because the server revoked every session', async () => {
    server.use(http.post(`${API}/api/auth/change-password`, () => HttpResponse.text('ok')))

    const wrapper = await openPasswordForm()
    await fill(wrapper, 'current-pw', 'longenough1', 'longenough1')

    expect(mockToastSuccess).toHaveBeenCalledWith('Password changed. Please sign in again.')
    expect(mockLogout).toHaveBeenCalled()
  })

  it('surfaces the API message and stays signed in when the change is rejected', async () => {
    server.use(
      http.post(`${API}/api/auth/change-password`, () =>
        HttpResponse.text('Current password is incorrect', { status: 400 }),
      ),
    )

    const wrapper = await openPasswordForm()
    await fill(wrapper, 'wrong-pw', 'longenough1', 'longenough1')

    expect(mockToastError).toHaveBeenCalledWith('Current password is incorrect')
    expect(mockLogout).not.toHaveBeenCalled()
  })
})

// ── Waitlist ──────────────────────────────────────────────────────────────────

describe('/my — waitlist', () => {
  const entry: WaitlistEntry = {
    id: 11, customerId: 7, customerName: 'Alice Silva',
    workerId: 3, workerName: 'John Carter',
    serviceId: 5, serviceName: 'Haircut',
    preferredDate: '2099-08-01', createdAt: '2024-01-01T00:00:00Z', notified: false,
  }

  it('hides the card when there is nothing on the waitlist', async () => {
    const wrapper = await mountPage()
    expect(wrapper.text()).not.toContain('My Waitlist')
  })

  it('removes the row after leaving', async () => {
    waitlistResponse = [entry]
    server.use(http.delete(`${API}/api/waitlist/:id`, () => HttpResponse.json(null, { status: 204 })))

    const wrapper = await mountPage()
    expect(wrapper.text()).toContain('My Waitlist')

    await buttonByText(wrapper, 'Leave waitlist')!.trigger('click')
    await flushPromises()

    expect(mockToastSuccess).toHaveBeenCalledWith('Removed from waitlist')
    expect(wrapper.text()).not.toContain('My Waitlist')
  })

  it('keeps the row when leaving fails', async () => {
    waitlistResponse = [entry]
    server.use(http.delete(`${API}/api/waitlist/:id`, () => HttpResponse.json(null, { status: 500 })))

    const wrapper = await mountPage()
    await buttonByText(wrapper, 'Leave waitlist')!.trigger('click')
    await flushPromises()

    expect(mockToastError).toHaveBeenCalled()
    expect(wrapper.text()).toContain('My Waitlist')
  })
})
