// Unit tests for pages/my.vue — Upcoming/Past and the reschedule picker's
// minimum date follow the shop's clock, not the browser's.
//
// scheduledFor is the shop's naive wall-clock. The page used to compare it with
// `new Date(scheduledFor)` (read in the browser's zone) and to take "today" from
// the browser's calendar. The clock is frozen at 2026-11-28T10:30Z, and the shop
// is put in a zone far from wherever the test runs:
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

const api = vi.hoisted(() => ({
  appointments: [] as Appointment[],
}))

mockNuxtImport('useApi', () => () => ({
  api: {
    users: { me: () => Promise.resolve({ id: 42, customerId: 7, workerId: null }) },
    customers: {
      me: () => Promise.resolve({ id: 7, name: 'Alice Silva', email: 'alice@example.com', phoneNumber: '1' }),
      myLoyalty: () => Promise.reject(new Error('not needed')),
    },
    appointments: { byCustomer: () => Promise.resolve(api.appointments) },
    reviews: { mine: () => Promise.resolve([]) },
    waitlist: { mine: () => Promise.resolve([]) },
  },
}))

mockNuxtImport('useAuth', () => () => ({ userId: { value: '42' }, logout: vi.fn() }))

mockNuxtImport('useToast', () => () => ({ success: vi.fn(), error: vi.fn() }))

mockNuxtImport('definePageMeta', () => vi.fn())

vi.mock('~/components/layout/PublicNavbar.vue', () => ({
  default: { name: 'LayoutPublicNavbar', render: () => null },
}))

// ── Fixtures ──────────────────────────────────────────────────────────────────

function appt(scheduledFor: string, id = 1, serviceName = 'Haircut'): Appointment {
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
  const { default: Page } = await import('~/pages/my.vue')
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

// ── Tests ─────────────────────────────────────────────────────────────────────

describe("/my — the shop's clock decides Upcoming vs Past", () => {
  it('puts a booking that started 30 minutes ago in the shop in Past', async () => {
    // 00:00 on the 29th, and it is 00:30 on the 29th in Kiritimati. The
    // browser's clock read this as hours away and kept it in Upcoming, with
    // a Cancel button for an appointment that had already begun.
    shop.zone = 'Pacific/Kiritimati'
    api.appointments = [appt('2026-11-29T00:00:00')]

    const wrapper = await mountPage()

    expect(wrapper.text()).toContain('No upcoming appointments')
    expect(wrapper.text()).not.toContain('No past appointments yet')
  })

  it('keeps a booking 30 minutes away in the shop in Upcoming', async () => {
    // 00:00 on the 28th, and it is 23:30 on the 27th in Pago Pago. The
    // browser's clock read this as hours ago and moved it to Past, taking
    // its Cancel and Reschedule buttons with it.
    shop.zone = 'Pacific/Pago_Pago'
    api.appointments = [appt('2026-11-28T00:00:00')]

    const wrapper = await mountPage()

    expect(wrapper.text()).not.toContain('No upcoming appointments')
    expect(wrapper.text()).toContain('No past appointments yet')
  })
})

describe("/my — the period filter follows the shop's calendar", () => {
  it("\"Today\" shows the shop's today, not the browser's", async () => {
    // It is the 29th in Kiritimati and still the 28th on the browser's
    // calendar, which is the day "Today" used to list.
    shop.zone = 'Pacific/Kiritimati'
    api.appointments = [
      appt('2026-11-29T09:00:00', 1, 'Shop-today cut'),
      appt('2026-11-28T17:00:00', 2, 'Shop-yesterday cut'),
    ]

    const wrapper = await mountPage()
    await wrapper.findAll('button').find((b) => b.text() === 'Today')!.trigger('click')

    expect(wrapper.text()).toContain('Shop-today cut')
    expect(wrapper.text()).not.toContain('Shop-yesterday cut')
  })
})

describe("/my — the reschedule picker starts at the shop's today", () => {
  async function rescheduleMin(): Promise<string | undefined> {
    api.appointments = [appt('2099-06-01T10:00:00')]
    const wrapper = await mountPage()
    const button = wrapper.findAll('button').find((b) => b.text().trim() === 'Reschedule')!
    await button.trigger('click')
    await flushPromises()
    return wrapper.find('#reschedule-date').attributes('min')
  }

  it('is already the 29th when the shop is ahead of the browser', async () => {
    shop.zone = 'Pacific/Kiritimati'
    expect(await rescheduleMin()).toBe('2026-11-29')
  })

  it('is still the 27th when the shop is behind the browser', async () => {
    shop.zone = 'Pacific/Pago_Pago'
    expect(await rescheduleMin()).toBe('2026-11-27')
  })
})
