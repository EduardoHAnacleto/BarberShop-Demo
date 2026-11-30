// Unit tests for pages/worker.vue — load failures and refetch ordering.
//
// Covers two review findings:
//   * a failed first load (/users/me or the appointments call) must show an
//     error state with a retry, not an empty grid forever, and a later hub
//     push or retry must recover the page;
//   * a slow refetch that predates a status change must not undo it.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import type { VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import en from '~/i18n/locales/en.json'
import { AppointmentStatus } from '~/types'
import type { Appointment } from '~/types'

// ── Mocks ─────────────────────────────────────────────────────────────────────

const api = vi.hoisted(() => ({
  me: vi.fn(),
  byWorker: vi.fn(),
  changeStatus: vi.fn(),
}))

mockNuxtImport('useApi', () => () => ({
  api: {
    users: { me: api.me },
    appointments: { byWorker: api.byWorker, changeStatus: api.changeStatus },
  },
}))

mockNuxtImport('useAuth', () => () => ({ userId: { value: '2' } }))

mockNuxtImport('useToast', () => () => ({ success: vi.fn(), error: vi.fn() }))

mockNuxtImport('definePageMeta', () => vi.fn())

// Captures the AppointmentsChanged callback so a test can fire it like the hub.
const hub = vi.hoisted(() => ({ fire: null as null | (() => Promise<void> | void) }))
mockNuxtImport('useSignalR', () => () => ({
  onAppointmentsChanged: (cb: () => void) => {
    hub.fire = cb
    return () => {}
  },
}))

// The navbar is a sibling concern with its own API calls; mocked at the module
// path because Nuxt resolves component auto-imports at compile time.
vi.mock('~/components/layout/PublicNavbar.vue', () => ({
  default: { name: 'LayoutPublicNavbar', render: () => null },
}))

// ── Fixtures ──────────────────────────────────────────────────────────────────

function appt(over: Partial<Appointment> = {}): Appointment {
  return {
    id: 1,
    workerId: 1,
    workerName: 'John Carter',
    customerId: 7,
    customerName: 'Alice Silva',
    serviceId: 5,
    serviceName: 'Haircut',
    // Far in the future so it is "Upcoming" wherever the test runs.
    scheduledFor: '2099-06-01T10:00:00',
    status: AppointmentStatus.Scheduled,
    extraDetails: '',
    createdAt: '2024-01-01T00:00:00Z',
    ...over,
  }
}

function deferred<T>() {
  let resolve!: (v: T) => void
  const promise = new Promise<T>((r) => { resolve = r })
  return { promise, resolve }
}

beforeEach(() => {
  hub.fire = null
  api.me.mockResolvedValue({ id: 2, workerId: 1, customerId: null })
  api.byWorker.mockResolvedValue([])
  api.changeStatus.mockResolvedValue(null)
})

async function mountPage(): Promise<VueWrapper> {
  const { default: Page } = await import('~/pages/worker.vue')
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en, 'pt-BR': en } })
  const wrapper = mount(Page, {
    global: {
      plugins: [createPinia(), i18n],
      stubs: { NuxtLink: { template: '<a><slot /></a>' }, teleport: true },
    },
  })
  await flushPromises()
  return wrapper
}

const buttonByText = (w: VueWrapper, label: string) =>
  w.findAll('button').find((b) => b.text().trim() === label)

// Section heading followed by its count badge, e.g. "Upcoming 1".
function sectionCount(w: VueWrapper, heading: string): string | undefined {
  const section = w.findAll('section').find((s) => s.find('h2').text() === heading)
  return section?.find('.badge').text()
}

// ── First-load failures ───────────────────────────────────────────────────────

describe('worker portal — first load fails', () => {
  it('shows a retryable error instead of an empty grid when /users/me fails', async () => {
    api.me.mockRejectedValueOnce(new Error('Network Error'))

    const wrapper = await mountPage()

    // The bug: a toast, then an empty grid reading "No upcoming appointments".
    expect(wrapper.text()).toContain("Couldn't load this")
    expect(buttonByText(wrapper, 'Try again')).toBeTruthy()
    expect(wrapper.text()).not.toContain('No upcoming appointments')
  })

  it('recovers on retry', async () => {
    api.me.mockRejectedValueOnce(new Error('Network Error'))
    api.byWorker.mockResolvedValue([appt()])

    const wrapper = await mountPage()
    await buttonByText(wrapper, 'Try again')!.trigger('click')
    await flushPromises()

    expect(wrapper.text()).not.toContain("Couldn't load this")
    expect(sectionCount(wrapper, 'Upcoming')).toBe('1')
  })

  it('recovers on the next hub push, re-resolving the profile', async () => {
    api.me.mockRejectedValueOnce(new Error('Network Error'))
    api.byWorker.mockResolvedValue([appt()])

    const wrapper = await mountPage()
    expect(wrapper.text()).toContain("Couldn't load this")

    // The bug: workerId stayed null, so every push returned early, forever.
    await hub.fire!()
    await flushPromises()

    expect(api.me).toHaveBeenCalledTimes(2)
    expect(api.byWorker).toHaveBeenCalledWith(1)
    expect(wrapper.text()).not.toContain("Couldn't load this")
    expect(sectionCount(wrapper, 'Upcoming')).toBe('1')
  })

  it('shows the error when the appointments call itself fails', async () => {
    api.byWorker.mockRejectedValueOnce(new Error('Network Error'))

    const wrapper = await mountPage()

    expect(wrapper.text()).toContain("Couldn't load this")
    expect(wrapper.text()).not.toContain('No upcoming appointments')
  })

  it('keeps the list on screen when a later background refetch fails', async () => {
    api.byWorker.mockResolvedValueOnce([appt()])
    const wrapper = await mountPage()

    api.byWorker.mockRejectedValueOnce(new Error('Network Error'))
    await hub.fire!()
    await flushPromises()

    expect(wrapper.text()).not.toContain("Couldn't load this")
    expect(sectionCount(wrapper, 'Upcoming')).toBe('1')
  })
})

// ── Refetch ordering ──────────────────────────────────────────────────────────

describe('worker portal — refetch ordering', () => {
  it('does not let a refetch that predates a status change undo it', async () => {
    api.byWorker.mockResolvedValueOnce([appt()])
    const wrapper = await mountPage()
    expect(sectionCount(wrapper, 'Upcoming')).toBe('1')

    // A push starts a slow refetch. The server answers it with a snapshot
    // taken before the barber pressed Start.
    const slow = deferred<Appointment[]>()
    api.byWorker.mockReturnValueOnce(slow.promise)
    void hub.fire!()

    await buttonByText(wrapper, 'Start')!.trigger('click')
    await flushPromises()
    expect(sectionCount(wrapper, 'Ongoing')).toBe('1')

    slow.resolve([appt({ status: AppointmentStatus.Scheduled })])
    await flushPromises()

    // The bug: the stale snapshot overwrote the list and the card jumped back
    // to Upcoming, as though Start had not happened.
    expect(sectionCount(wrapper, 'Ongoing')).toBe('1')
    expect(sectionCount(wrapper, 'Upcoming')).toBe('0')
  })

  it('applies only the newest of two overlapping refetches', async () => {
    api.byWorker.mockResolvedValueOnce([])
    const wrapper = await mountPage()

    const older = deferred<Appointment[]>()
    const newer = deferred<Appointment[]>()
    api.byWorker.mockReturnValueOnce(older.promise).mockReturnValueOnce(newer.promise)
    void hub.fire!()
    void hub.fire!()

    newer.resolve([appt({ id: 1 }), appt({ id: 2 })])
    await flushPromises()
    older.resolve([appt({ id: 1 })])
    await flushPromises()

    expect(sectionCount(wrapper, 'Upcoming')).toBe('2')
  })
})
