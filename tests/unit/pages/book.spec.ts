// Unit tests for pages/book/index.vue — the customer record reused across
// booking attempts, the booking token that travels with it, and the ordering
// of worker-roster requests.
//
// The step components are replaced with bare stubs: the page is what is under
// test, and driving it through the stubs' events is exactly how the real steps
// talk to it.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import type { VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import en from '~/i18n/locales/en.json'
import type { Service, Worker } from '~/types'

// ── Mocks ─────────────────────────────────────────────────────────────────────

const api = vi.hoisted(() => ({
  servicesAll: vi.fn(),
  reviewsSummary: vi.fn(),
  workersByService: vi.fn(),
  availability: vi.fn(),
  customersCreate: vi.fn(),
  appointmentsCreate: vi.fn(),
  appointmentsCreateRecurring: vi.fn(),
  usersMe: vi.fn(),
  customersMe: vi.fn(),
}))

mockNuxtImport('useApi', () => () => ({
  api: {
    services: { all: api.servicesAll },
    reviews: { summary: api.reviewsSummary },
    workers: { workersByService: api.workersByService, availability: api.availability },
    customers: { create: api.customersCreate, me: api.customersMe },
    appointments: { create: api.appointmentsCreate, createRecurring: api.appointmentsCreateRecurring },
    users: { me: api.usersMe },
  },
}))

// An anonymous visitor by default: the page creates the customer record
// itself. A test that needs a signed-in client sets `auth.signedIn`.
const auth = vi.hoisted(() => ({ signedIn: false }))
mockNuxtImport('useAuth', () => () => ({
  isLoggedIn: { value: auth.signedIn },
  userId: { value: auth.signedIn ? '42' : null },
  userEmail: { value: auth.signedIn ? 'emily@example.com' : null },
}))

const router = vi.hoisted(() => ({ push: vi.fn(), replace: vi.fn() }))
mockNuxtImport('useRouter', () => () => router)
mockNuxtImport('useRoute', () => () => ({ query: {}, fullPath: '/book' }))

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }))
mockNuxtImport('useToast', () => () => toast)

mockNuxtImport('useSignalR', () => () => ({ onAppointmentsChanged: () => () => {} }))

mockNuxtImport('definePageMeta', () => vi.fn())

// Stubs keep their real names, so findComponent({ name }) reaches them. Mocked
// at the module path because Nuxt resolves component auto-imports at compile
// time, so a VTU `stubs` entry keyed by the tag name never applies.
function stub(name: string, props: string[]) {
  return { default: { name, props, render: () => null } }
}
vi.mock('~/components/layout/PublicNavbar.vue', () => stub('LayoutPublicNavbar', []))
vi.mock('~/components/BookingStepper.vue', () => stub('BookingStepper', ['currentStep', 'steps']))
vi.mock('~/components/booking/StepService.vue', () =>
  stub('BookingStepService', ['services', 'selectedId', 'loading']))
vi.mock('~/components/booking/StepWorkerTime.vue', () =>
  stub('BookingStepWorkerTime', [
    'workers', 'loadingWorkers', 'ratings', 'selectedWorkerId', 'selectedDate', 'dayIsClosed',
    'dayIsFullyBooked', 'loadingSchedule', 'timeSlots', 'selectedTime', 'onWaitlist', 'joiningWaitlist',
  ]))
vi.mock('~/components/booking/StepConfirm.vue', () =>
  stub('BookingStepConfirm', [
    'service', 'worker', 'selectedDate', 'selectedTime', 'submitting', 'prefill', 'contactLocked',
  ]))

// ── Fixtures ──────────────────────────────────────────────────────────────────

const haircut = { id: 1, name: 'Haircut', duration: 30, price: 50 } as Service
const beard = { id: 2, name: 'Beard trim', duration: 20, price: 30 } as Service
const john = { id: 10, name: 'John' } as Worker
const maria = { id: 20, name: 'Maria' } as Worker

function deferred<T>() {
  let resolve!: (v: T) => void
  const promise = new Promise<T>((r) => { resolve = r })
  return { promise, resolve }
}

beforeEach(() => {
  auth.signedIn = false
  api.servicesAll.mockResolvedValue([haircut, beard])
  api.reviewsSummary.mockResolvedValue([])
  api.workersByService.mockResolvedValue([john])
  api.availability.mockResolvedValue({ slots: ['10:00'], isOpen: true })
  router.push.mockResolvedValue(undefined)
})

async function mountPage(): Promise<VueWrapper> {
  const { default: Page } = await import('~/pages/book/index.vue')
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en, 'pt-BR': en } })
  const wrapper = mount(Page, { global: { plugins: [createPinia(), i18n] } })
  await flushPromises()
  return wrapper
}

const step = (w: VueWrapper, name: string) => w.findComponent({ name })

async function clickButton(w: VueWrapper, label: string): Promise<void> {
  const button = w.findAll('button').find((b) => b.text().includes(label))
  if (!button) throw new Error(`No "${label}" button`)
  await button.trigger('click')
  await flushPromises()
}

async function pickService(w: VueWrapper, id: number): Promise<void> {
  step(w, 'BookingStepService').vm.$emit('select', id)
  await flushPromises()
}

// Service → worker → date → time → step 3.
async function reachConfirmStep(w: VueWrapper): Promise<void> {
  await pickService(w, haircut.id)
  await clickButton(w, 'Continue')
  const workerTime = step(w, 'BookingStepWorkerTime')
  workerTime.vm.$emit('select-worker', john.id)
  workerTime.vm.$emit('select-date', '2099-01-05')
  await flushPromises()
  workerTime.vm.$emit('select-time', '10:00')
  await flushPromises()
  await clickButton(w, 'Continue')
  expect(step(w, 'BookingStepConfirm').exists()).toBe(true)
}

async function confirm(
  w: VueWrapper,
  payload: { name: string; email: string; phone: string; repeatWeeks?: number },
) {
  step(w, 'BookingStepConfirm').vm.$emit('confirm', payload)
  await flushPromises()
}

// ── Customer record across attempts ──────────────────────────────────────────

describe('booking — the customer record across attempts', () => {
  const typo = { name: 'Alice Silva', email: 'alice@exmaple.com', phone: '+64 21 555 0000' }
  const fixed = { ...typo, email: 'alice@example.com' }

  it('creates a fresh record when the contact details were corrected after a failure', async () => {
    api.customersCreate.mockResolvedValueOnce({ id: 11 }).mockResolvedValueOnce({ id: 12 })
    api.appointmentsCreate
      .mockRejectedValueOnce({ response: { status: 409, data: 'Slot taken' } })
      .mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)

    await confirm(wrapper, typo)
    expect(router.push).not.toHaveBeenCalled()

    // The customer notices the typo and fixes the email before retrying.
    await confirm(wrapper, fixed)

    // The bug: the id from the first attempt was reused unconditionally, so
    // the booking went to the record with the misspelled address.
    expect(api.customersCreate).toHaveBeenCalledTimes(2)
    expect(api.customersCreate).toHaveBeenLastCalledWith(
      expect.objectContaining({ email: 'alice@example.com' }),
    )
    expect(api.appointmentsCreate).toHaveBeenLastCalledWith(expect.objectContaining({ customerId: 12 }))
  })

  it('reuses the record from a failed attempt when the details are unchanged', async () => {
    // The reason the id is cached at all: without it, every retry after a 409
    // created another duplicate customer for the same person.
    api.customersCreate.mockResolvedValueOnce({ id: 11 })
    api.appointmentsCreate
      .mockRejectedValueOnce({ response: { status: 409, data: 'Slot taken' } })
      .mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)

    await confirm(wrapper, typo)
    // Same details, only re-spaced and re-cased: not a correction.
    await confirm(wrapper, { ...typo, email: ' ALICE@exmaple.com ' })

    expect(api.customersCreate).toHaveBeenCalledTimes(1)
    expect(api.appointmentsCreate).toHaveBeenLastCalledWith(expect.objectContaining({ customerId: 11 }))
    expect(router.push).toHaveBeenCalled()
  })
})

// ── Signed-in client's contact details ───────────────────────────────────────

describe('booking — a signed-in client books as their own record', () => {
  const record = { id: 7, name: 'Emily Johnson', email: 'emily@example.com', phoneNumber: '555-0100' }

  it('locks the contact step to the linked record and books for it', async () => {
    // The bug: the fields were editable, and whatever was typed was dropped —
    // the booking went to the linked record by id regardless. Now the step is
    // told the details are the account's, so it shows them read-only.
    auth.signedIn = true
    api.usersMe.mockResolvedValue({ id: 42, customerId: 7, workerId: null })
    api.customersMe.mockResolvedValue(record)
    api.appointmentsCreate.mockResolvedValue({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)

    const confirmStep = step(wrapper, 'BookingStepConfirm')
    expect(confirmStep.props('contactLocked')).toBe(true)
    expect(confirmStep.props('prefill')).toEqual({ name: 'Emily Johnson', email: 'emily@example.com', phone: '555-0100' })

    await confirm(wrapper, { name: 'Emily Johnson', email: 'emily@example.com', phone: '555-0100' })
    expect(api.customersCreate).not.toHaveBeenCalled()
    expect(api.appointmentsCreate).toHaveBeenCalledWith(expect.objectContaining({ customerId: 7 }))
  })

  it('leaves the contact step editable for a signed-in user with no customer record', async () => {
    // Their details are typed and used: the page creates a record from them.
    auth.signedIn = true
    api.usersMe.mockResolvedValue({ id: 42, customerId: null, workerId: null })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)

    expect(step(wrapper, 'BookingStepConfirm').props('contactLocked')).toBe(false)
  })

  it('leaves the contact step editable for an anonymous visitor', async () => {
    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)

    expect(step(wrapper, 'BookingStepConfirm').props('contactLocked')).toBe(false)
  })
})

// ── Booking token ─────────────────────────────────────────────────────────────

describe('booking — the booking token', () => {
  // The API refuses an anonymous booking, or one for a customer other than the
  // caller's own linked record, unless it carries the token issued when that
  // customer was created — so nobody can book (and mail) an existing customer
  // by guessing their id. The page has to send the right token, every time.
  const alice = { name: 'Alice Silva', email: 'alice@example.com', phone: '+64 21 555 0000' }
  const typo = { ...alice, email: 'alice@exmaple.com' }
  const slotTaken = { response: { status: 409, data: 'Slot taken' } }
  const tokenRefused = {
    response: { status: 403, data: 'This booking needs the customer details entered in this visit.' },
  }
  const bookings = () => api.appointmentsCreate.mock.calls.map(([body]) => body)

  it('sends the token issued with the customer it has just created', async () => {
    api.customersCreate.mockResolvedValueOnce({ id: 11, bookingToken: 'tok-a' })
    api.appointmentsCreate.mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)
    await confirm(wrapper, alice)

    expect(bookings()).toEqual([expect.objectContaining({ customerId: 11, bookingToken: 'tok-a' })])
    expect(router.push).toHaveBeenCalled()
  })

  it('sends it with a weekly series too', async () => {
    api.customersCreate.mockResolvedValueOnce({ id: 11, bookingToken: 'tok-a' })
    api.appointmentsCreateRecurring.mockResolvedValueOnce({
      recurrenceId: 'r-1', created: [{ id: 99 }], skippedDates: [],
    })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)
    await confirm(wrapper, { ...alice, repeatWeeks: 4 })

    expect(api.appointmentsCreateRecurring).toHaveBeenCalledWith(
      expect.objectContaining({ customerId: 11, repeatWeeks: 4, bookingToken: 'tok-a' }),
    )
  })

  it('sends it for a signed-in user with no linked customer, whose record the page creates', async () => {
    auth.signedIn = true
    api.usersMe.mockResolvedValue({ id: 42, customerId: null, workerId: null })
    api.customersCreate.mockResolvedValueOnce({ id: 11, bookingToken: 'tok-a' })
    api.appointmentsCreate.mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)
    await confirm(wrapper, alice)

    expect(bookings()).toEqual([expect.objectContaining({ customerId: 11, bookingToken: 'tok-a' })])
  })

  it('reuses the cached record together with its own token on a retry', async () => {
    api.customersCreate.mockResolvedValueOnce({ id: 11, bookingToken: 'tok-a' })
    api.appointmentsCreate.mockRejectedValueOnce(slotTaken).mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)
    await confirm(wrapper, alice)
    await confirm(wrapper, alice)

    expect(api.customersCreate).toHaveBeenCalledTimes(1)
    expect(bookings()).toEqual([
      expect.objectContaining({ customerId: 11, bookingToken: 'tok-a' }),
      expect.objectContaining({ customerId: 11, bookingToken: 'tok-a' }),
    ])
  })

  it("books a corrected record with that record's new token, not the old one", async () => {
    api.customersCreate
      .mockResolvedValueOnce({ id: 11, bookingToken: 'tok-a' })
      .mockResolvedValueOnce({ id: 12, bookingToken: 'tok-b' })
    api.appointmentsCreate.mockRejectedValueOnce(slotTaken).mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)
    await confirm(wrapper, typo)
    await confirm(wrapper, alice)

    expect(bookings()[1]).toEqual(expect.objectContaining({ customerId: 12, bookingToken: 'tok-b' }))
  })

  it('sends no token for a signed-in client booking for their own linked record', async () => {
    auth.signedIn = true
    api.usersMe.mockResolvedValue({ id: 42, customerId: 7, workerId: null })
    api.customersMe.mockResolvedValue({ id: 7, name: 'Emily', email: 'emily@example.com', phoneNumber: '555' })
    api.appointmentsCreate.mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)
    await confirm(wrapper, { name: 'Emily', email: 'emily@example.com', phone: '555' })

    expect(bookings()).toHaveLength(1)
    expect(bookings()[0]).toEqual(expect.objectContaining({ customerId: 7 }))
    expect(bookings()[0]).not.toHaveProperty('bookingToken')
  })

  it('sends no token when the API issued none (a staff caller)', async () => {
    api.customersCreate.mockResolvedValueOnce({ id: 11, bookingToken: null })
    api.appointmentsCreate.mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)
    await confirm(wrapper, alice)

    expect(bookings()[0]).not.toHaveProperty('bookingToken')
  })

  it('recovers from a refused token: says so, and the retry creates a fresh customer and token', async () => {
    // Typically a token that expired while the visitor sat on the confirm
    // step. Reusing the cached record would be refused again on every retry.
    api.customersCreate
      .mockResolvedValueOnce({ id: 11, bookingToken: 'tok-a' })
      .mockResolvedValueOnce({ id: 12, bookingToken: 'tok-b' })
    api.appointmentsCreate.mockRejectedValueOnce(tokenRefused).mockResolvedValueOnce({ id: 99 })

    const wrapper = await mountPage()
    await reachConfirmStep(wrapper)
    await confirm(wrapper, alice)

    expect(toast.error).toHaveBeenCalledWith(expect.stringMatching(/couldn't confirm your contact details/))
    expect(router.push).not.toHaveBeenCalled()
    // Still on the confirm step and not busy, so the user can press Confirm again.
    expect(step(wrapper, 'BookingStepConfirm').props('submitting')).toBe(false)

    // The same details, unchanged: still a fresh record, because the old
    // one's token is no good.
    await confirm(wrapper, alice)

    expect(api.customersCreate).toHaveBeenCalledTimes(2)
    expect(bookings()[1]).toEqual(expect.objectContaining({ customerId: 12, bookingToken: 'tok-b' }))
    expect(router.push).toHaveBeenCalled()
  })
})

// ── Worker roster ordering ────────────────────────────────────────────────────

describe('booking — worker roster requests', () => {
  // Step 2 for Haircut, back, then step 2 for Beard trim: two roster requests
  // in flight at once.
  async function switchServiceMidFetch() {
    const forHaircut = deferred<Worker[]>()
    const forBeard = deferred<Worker[]>()
    api.workersByService.mockImplementation((id: number) =>
      id === haircut.id ? forHaircut.promise : forBeard.promise)

    const wrapper = await mountPage()
    await pickService(wrapper, haircut.id)
    await clickButton(wrapper, 'Continue')
    await clickButton(wrapper, 'Back')
    await pickService(wrapper, beard.id)
    await clickButton(wrapper, 'Continue')

    return { wrapper, forHaircut, forBeard }
  }

  it("ignores an earlier service's roster that arrives last", async () => {
    const { wrapper, forHaircut, forBeard } = await switchServiceMidFetch()

    forBeard.resolve([maria])
    await flushPromises()
    forHaircut.resolve([john])
    await flushPromises()

    // The bug: the Haircut roster, finishing last, replaced the Beard one.
    expect(step(wrapper, 'BookingStepWorkerTime').props('workers')).toEqual([maria])
  })

  it('keeps the spinner on until the current roster arrives', async () => {
    const { wrapper, forHaircut, forBeard } = await switchServiceMidFetch()

    forHaircut.resolve([john])
    await flushPromises()

    // The bug: the stale response cleared the spinner (and showed its roster)
    // while the current request was still in flight.
    const workerTime = step(wrapper, 'BookingStepWorkerTime')
    expect(workerTime.props('loadingWorkers')).toBe(true)
    expect(workerTime.props('workers')).toEqual([])

    forBeard.resolve([maria])
    await flushPromises()
    expect(workerTime.props('loadingWorkers')).toBe(false)
    expect(workerTime.props('workers')).toEqual([maria])
  })
})
