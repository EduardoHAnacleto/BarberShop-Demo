// Unit tests for pages/worker.vue — "Running late" vs "Upcoming", and the
// "Today" filter, follow the shop's clock, not the device's.
//
// scheduledFor is the shop's naive wall-clock. The page compared it with
// `new Date(scheduledFor)`, read in the device's zone, and the period filter
// took "today" from the device's calendar. As in myShopClock.spec, the clock is
// frozen at 2026-11-28T10:30Z and the shop is put in a zone far from wherever
// the test runs:
//   * Pacific/Kiritimati (UTC+14): 00:30 on the 29th — already "tomorrow" for
//     UTC, Sao Paulo and Auckland;
//   * Pacific/Pago_Pago (UTC-11): 23:30 on the 27th — still "yesterday" there.
// So the old code fails these cases in any zone a runner is realistically in.
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import type { VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import en from '~/i18n/locales/en.json'
import { AppointmentStatus } from '~/types'
import type { Appointment } from '~/types'

// ── Mocks ─────────────────────────────────────────────────────────────────────

const shop = vi.hoisted(() => ({ zone: 'Pacific/Kiritimati' }))
mockNuxtImport('useRuntimeConfig', () => () => ({
  public: { apiBase: 'http://api.invalid', shopTimeZone: shop.zone },
}))

const api = vi.hoisted(() => ({ appointments: [] as Appointment[] }))
mockNuxtImport('useApi', () => () => ({
  api: {
    users: { me: () => Promise.resolve({ id: 2, workerId: 3, customerId: null }) },
    appointments: { byWorker: () => Promise.resolve(api.appointments), changeStatus: vi.fn() },
  },
}))

mockNuxtImport('useAuth', () => () => ({ userId: { value: '2' } }))

mockNuxtImport('useToast', () => () => ({ success: vi.fn(), error: vi.fn() }))

mockNuxtImport('definePageMeta', () => vi.fn())

mockNuxtImport('useSignalR', () => () => ({ onAppointmentsChanged: () => () => {} }))

vi.mock('~/components/layout/PublicNavbar.vue', () => ({
  default: { name: 'LayoutPublicNavbar', render: () => null },
}))

// ── Fixtures ──────────────────────────────────────────────────────────────────

function appt(id: number, scheduledFor: string, serviceName = 'Haircut'): Appointment {
  return {
    id,
    workerId: 3,
    workerName: 'John Carter',
    customerId: 7,
    customerName: 'Alice Silva',
    serviceId: 5,
    serviceName,
    scheduledFor,
    status: AppointmentStatus.Scheduled,
    extraDetails: '',
    createdAt: '2024-01-01T00:00:00Z',
  }
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-11-28T10:30:00Z'))
})

afterEach(() => {
  vi.useRealTimers()
  shop.zone = 'Pacific/Kiritimati'
  api.appointments = []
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

// The section under a heading, e.g. "Running late"; undefined when not rendered.
function section(w: VueWrapper, heading: string) {
  return w.findAll('section').find((s) => s.find('h2').text() === heading)
}

// ── Tests ─────────────────────────────────────────────────────────────────────

describe("/worker — the shop's clock decides Running late vs Upcoming", () => {
  it('lists a booking that started 30 minutes ago in the shop as running late', async () => {
    // 00:00 on the 29th, and it is 00:30 on the 29th in Kiritimati. The
    // device's clock read it as hours away and kept it under Upcoming, so the
    // barber never saw that the customer was already waiting.
    shop.zone = 'Pacific/Kiritimati'
    api.appointments = [appt(1, '2026-11-29T00:00:00')]

    const wrapper = await mountPage()

    expect(section(wrapper, 'Running late')?.find('.badge').text()).toBe('1')
    expect(section(wrapper, 'Upcoming')?.find('.badge').text()).toBe('0')
  })

  it('keeps a booking 30 minutes away in the shop under Upcoming', async () => {
    // 00:00 on the 28th, and it is 23:30 on the 27th in Pago Pago. The
    // device's clock read it as hours ago and flagged it as running late.
    shop.zone = 'Pacific/Pago_Pago'
    api.appointments = [appt(1, '2026-11-28T00:00:00')]

    const wrapper = await mountPage()

    expect(section(wrapper, 'Running late')).toBeUndefined()
    expect(section(wrapper, 'Upcoming')?.find('.badge').text()).toBe('1')
  })
})

describe("/worker — \"Today\" is the shop's today", () => {
  it("shows the shop's today and not the device's", async () => {
    // It is the 29th in Kiritimati. The device's calendar still says the
    // 28th, and "Today" used to list the 28th's bookings in place of these.
    shop.zone = 'Pacific/Kiritimati'
    api.appointments = [
      appt(1, '2026-11-29T09:00:00', 'Shop-today cut'),
      appt(2, '2026-11-28T17:00:00', 'Shop-yesterday cut'),
    ]

    const wrapper = await mountPage()
    await wrapper.findAll('button').find((b) => b.text() === 'Today')!.trigger('click')

    expect(wrapper.text()).toContain('Shop-today cut')
    expect(wrapper.text()).not.toContain('Shop-yesterday cut')
  })
})
