// Unit tests for pages/admin/schedule.vue.
//
// Mounts the real page over the real schedule store, with the API mocked at
// useApi, and covers two review findings:
//   * a saved row's dirty flag must be cleared, or the row ignores every later
//     refetch and the next Save reverts another admin's change;
//   * a closures load failure must stay visible until closures load, and must
//     not be hidden by retrying (or refetching) the weekly hours.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import type { VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { createPinia } from 'pinia'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import en from '~/i18n/locales/en.json'
import { ClosureType } from '~/types'
import type { BusinessSchedule, WorkingHours } from '~/types'

// ── Mocks ─────────────────────────────────────────────────────────────────────

const api = vi.hoisted(() => ({
  getSchedule: vi.fn(),
  getClosures: vi.fn(),
  updateSchedule: vi.fn(),
  addClosure: vi.fn(),
  removeClosure: vi.fn(),
  isOpen: vi.fn(),
}))

mockNuxtImport('useApi', () => () => ({ api: { schedule: api } }))

mockNuxtImport('useToast', () => () => ({ success: vi.fn(), error: vi.fn() }))

mockNuxtImport('definePageMeta', () => vi.fn())

// Captures the ScheduleChanged callback so a test can fire it like the hub,
// standing in for another admin's edit.
const hub = vi.hoisted(() => ({ fire: null as null | (() => void) }))
mockNuxtImport('useSignalR', () => () => ({
  onScheduleChanged: (cb: () => void) => {
    hub.fire = cb
    return () => {}
  },
}))

// ── Fixtures ──────────────────────────────────────────────────────────────────

function monday(over: Partial<BusinessSchedule> = {}): BusinessSchedule {
  return {
    id: 1,
    dayOfWeek: 1,
    isOpen: true,
    openTime: '09:00:00',
    closeTime: '18:00:00',
    ...over,
  }
}

const christmas: WorkingHours = {
  id: 7,
  closedFrom: '2026-12-25T00:00:00',
  reason: 'Christmas',
  closureType: ClosureType.UntilNextOpening,
}

// A promise the test resolves by hand, to hold a request in flight.
function deferred<T>() {
  let resolve!: (v: T) => void
  const promise = new Promise<T>((r) => { resolve = r })
  return { promise, resolve }
}

beforeEach(() => {
  hub.fire = null
  api.getSchedule.mockResolvedValue([monday()])
  api.getClosures.mockResolvedValue([])
  api.updateSchedule.mockResolvedValue(null)
})

async function mountPage(): Promise<VueWrapper> {
  const { default: Page } = await import('~/pages/admin/schedule.vue')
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

const openTimeInput = (w: VueWrapper) =>
  w.find<HTMLInputElement>('input[aria-label="Monday opening time"]')

const tryAgainButtons = (w: VueWrapper) =>
  w.findAll('button').filter((b) => b.text().trim() === 'Try again')

// ── Saved rows follow later refetches ─────────────────────────────────────────

describe('admin schedule — saving a row', () => {
  it("shows another admin's later change to a row once it has been saved", async () => {
    const wrapper = await mountPage()
    expect(openTimeInput(wrapper).element.value).toBe('09:00')

    // Edit Monday and save it; the refetch returns what the server stored.
    await openTimeInput(wrapper).setValue('10:00')
    api.getSchedule.mockResolvedValue([monday({ openTime: '10:00:00' })])
    const saveButton = wrapper.findAll('button').find((b) => b.text().trim() === 'Save')!
    await saveButton.trigger('click')
    await flushPromises()
    expect(api.updateSchedule).toHaveBeenCalledWith(1, expect.objectContaining({ openTime: '10:00:00' }))

    // Another admin then moves Monday to 11:00, and the hub pushes it.
    api.getSchedule.mockResolvedValue([monday({ openTime: '11:00:00' })])
    hub.fire!()
    await flushPromises()

    // The bug: the row stayed marked dirty after the save, the watcher skipped
    // it, and it kept showing 10:00, ready to be saved back over the 11:00.
    expect(openTimeInput(wrapper).element.value).toBe('11:00')
  })

  it('keeps an unsaved edit when the save fails', async () => {
    const wrapper = await mountPage()

    await openTimeInput(wrapper).setValue('10:00')
    api.updateSchedule.mockRejectedValue(new Error('boom'))
    const saveButton = wrapper.findAll('button').find((b) => b.text().trim() === 'Save')!
    await saveButton.trigger('click')
    await flushPromises()

    // A refetch must not wipe the edit the operator could not save.
    hub.fire!()
    await flushPromises()

    expect(openTimeInput(wrapper).element.value).toBe('10:00')
  })
})

// ── Load failures ─────────────────────────────────────────────────────────────

describe('admin schedule — load failures', () => {
  it('keeps a closures failure visible after the weekly hours are retried', async () => {
    api.getSchedule.mockRejectedValueOnce(new Error('Schedule is down'))
    api.getClosures.mockRejectedValue(new Error('Closures are down'))

    const wrapper = await mountPage()
    expect(wrapper.text()).toContain('Closures are down')

    // Retry the weekly hours, which now load.
    await tryAgainButtons(wrapper)[0]!.trigger('click')
    await flushPromises()

    // The bug: one shared `error`, reset by fetchSchedule, so the closures
    // failure vanished and the table claimed there were no closures at all.
    expect(wrapper.text()).toContain('Closures are down')
    expect(wrapper.text()).not.toContain('No closures scheduled')
  })

  it('clears the closures failure once closures actually load', async () => {
    api.getClosures.mockRejectedValueOnce(new Error('Closures are down'))

    const wrapper = await mountPage()
    expect(wrapper.text()).toContain('Closures are down')

    api.getClosures.mockResolvedValue([christmas])
    const retry = tryAgainButtons(wrapper)
    expect(retry).toHaveLength(1)
    await retry[0]!.trigger('click')
    await flushPromises()

    expect(wrapper.text()).not.toContain('Closures are down')
    expect(wrapper.text()).toContain('Christmas')
  })

  it('keeps the weekly skeleton until the weekly hours load, whatever finishes first', async () => {
    const schedule = deferred<BusinessSchedule[]>()
    api.getSchedule.mockReturnValue(schedule.promise)
    api.getClosures.mockResolvedValue([])

    const wrapper = await mountPage()

    // Closures have loaded; the weekly hours have not. The shared `loading`
    // used to go false here and leave an empty weekly table, no skeleton.
    const weekly = wrapper.findAll('section')[0]!
    expect(weekly.findAll('.skeleton').length).toBeGreaterThan(0)

    schedule.resolve([monday()])
    await flushPromises()
    expect(weekly.findAll('.skeleton')).toHaveLength(0)
    expect(openTimeInput(wrapper).element.value).toBe('09:00')
  })
})
