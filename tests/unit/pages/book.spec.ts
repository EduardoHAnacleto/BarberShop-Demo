// Unit tests for pages/book/index.vue — the customer record reused across
// booking attempts, and the ordering of worker-roster requests.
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
  usersMe: vi.fn(),
  customersMe: vi.fn(),
}))

mockNuxtImport('useApi', () => () => ({
  api: {
    services: { all: api.servicesAll },
    reviews: { summary: api.reviewsSummary },
    workers: { workersByService: api.workersByService, availability: api.availability },
    customers: { create: api.customersCreate, me: api.customersMe },
    appointments: { create: api.appointmentsCreate },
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

async function confirm(w: VueWrapper, payload: { name: string; email: string; phone: string }) {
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
