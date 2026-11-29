// Unit tests for pages/admin/appointments.vue: paging, and batch selection
// limited to the rows on screen.
//
// The page used to render every booking the shop ever had. At 1,650 rows
// each save and each realtime push re-rendered all of them, and the browser
// stalled for seconds. It now shows 50 at a time. "Select all" and the batch
// actions act on the rows on screen only: a booking behind "Show more" is not
// one the operator can see, so it must never be cancelled or delayed with
// the rest.
//
// Mounts the real page over the real stores, with the API mocked at useApi.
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
  appointments: { all: vi.fn(), cancel: vi.fn(), delay: vi.fn() },
  workers: { all: vi.fn() },
  customers: { all: vi.fn() },
  services: { all: vi.fn() },
}))

mockNuxtImport('useApi', () => () => ({ api }))

mockNuxtImport('useToast', () => () => ({ success: vi.fn(), error: vi.fn() }))

mockNuxtImport('definePageMeta', () => vi.fn())

mockNuxtImport('useSignalR', () => () => ({
  onAppointmentsChanged: () => () => {},
  onWorkersChanged: () => () => {},
  onCustomersChanged: () => () => {},
  onServicesChanged: () => () => {},
}))

// ── Fixtures ──────────────────────────────────────────────────────────────────

// `count` bookings, one a day from 2030-01-01, so the default sort (by time,
// ascending) puts them in id order.
function bookings(count: number): Appointment[] {
  return Array.from({ length: count }, (_, i) => {
    const day = new Date(Date.UTC(2030, 0, 1 + i))
    return {
      id: i + 1,
      workerId: 1,
      workerName: 'James Carter',
      customerId: 1,
      customerName: `Customer ${i + 1}`,
      serviceId: 1,
      serviceName: 'Haircut',
      servicePrice: 35,
      scheduledFor: `${day.toISOString().slice(0, 10)}T10:00:00`,
      status: AppointmentStatus.Scheduled,
      completedAt: null,
      extraDetails: '',
      createdAt: '2026-01-01T00:00:00Z',
    } as unknown as Appointment
  })
}

beforeEach(() => {
  vi.clearAllMocks()
  api.appointments.all.mockResolvedValue(bookings(120))
  api.appointments.cancel.mockResolvedValue(null)
  api.workers.all.mockResolvedValue([])
  api.customers.all.mockResolvedValue([])
  api.services.all.mockResolvedValue([])
})

async function mountPage(): Promise<VueWrapper> {
  const { default: Page } = await import('~/pages/admin/appointments.vue')
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en, 'pt-BR': en } })
  const wrapper = mount(Page, {
    global: {
      plugins: [createPinia(), i18n],
      stubs: { teleport: true },
    },
  })
  await flushPromises()
  return wrapper
}

const rows = (w: VueWrapper) => w.findAll('tbody tr')
const button = (w: VueWrapper, label: string) =>
  w.findAll('button').filter((b) => b.text().trim() === label)

// ── Paging ────────────────────────────────────────────────────────────────────

describe('admin appointments — paging', () => {
  it('shows 50 rows at first and 50 more on each "Show more"', async () => {
    const wrapper = await mountPage()

    expect(rows(wrapper)).toHaveLength(50)
    expect(wrapper.text()).toContain('Showing 50 of 120')

    await button(wrapper, 'Show 50 more')[0]!.trigger('click')
    expect(rows(wrapper)).toHaveLength(100)

    await button(wrapper, 'Show 50 more')[0]!.trigger('click')
    expect(rows(wrapper)).toHaveLength(120)
    expect(button(wrapper, 'Show 50 more')).toHaveLength(0)
  })
})

// ── Batch selection ───────────────────────────────────────────────────────────

describe('admin appointments — batch selection', () => {
  it('"select all" takes the rows on screen, and a cancel sends only those', async () => {
    const wrapper = await mountPage()

    await wrapper.find('input[aria-label="Select all appointments"]').setValue(true)
    expect(wrapper.text()).toContain('50 selected')

    await button(wrapper, 'Cancel all')[0]!.trigger('click')
    await flushPromises()
    // The dialog's own confirm button, the last one with that label.
    const confirm = button(wrapper, 'Cancel all')
    await confirm[confirm.length - 1]!.trigger('click')
    await flushPromises()

    expect(api.appointments.cancel).toHaveBeenCalledTimes(1)
    expect(api.appointments.cancel.mock.calls[0]![0]).toEqual(
      Array.from({ length: 50 }, (_, i) => i + 1),
    )
  })

  it('rows revealed by "Show more" join a later "select all", not an earlier one', async () => {
    const wrapper = await mountPage()
    const selectAll = () => wrapper.find('input[aria-label="Select all appointments"]')

    await selectAll().setValue(true)
    await button(wrapper, 'Show 50 more')[0]!.trigger('click')

    // The 50 new rows are not selected: the operator never saw them when
    // they ticked the box.
    expect(wrapper.text()).toContain('50 selected')
    expect((selectAll().element as HTMLInputElement).checked).toBe(false)

    await selectAll().setValue(true)
    expect(wrapper.text()).toContain('100 selected')
  })
})
