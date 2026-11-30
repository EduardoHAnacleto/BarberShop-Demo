// Unit tests for components/schedule/IsOpenBanner.vue.
// Verifies that the correct badge and text are shown for open and closed states.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import { createI18n } from 'vue-i18n'
import en from '~/i18n/locales/en.json'
import ptBR from '~/i18n/locales/pt-BR.json'

// The banner's texts come from the locale files, as on the site.
function withLocale(locale: 'en' | 'pt-BR' = 'en') {
  return {
    global: {
      plugins: [createI18n({ legacy: false, locale, messages: { en, 'pt-BR': ptBR } })],
    },
  }
}

// ── Mocks ─────────────────────────────────────────────────────────────────────

const mockIsOpen = vi.hoisted(() => vi.fn())
const mockGetByDay = vi.hoisted(() => vi.fn())

// Re-apply resolved values after vitest restoreMocks strips them.
beforeEach(() => {
  mockIsOpen.mockResolvedValue({ isOpen: false })
  mockGetByDay.mockResolvedValue({ isOpen: false, openTime: null, closeTime: null })
})

mockNuxtImport('useApi', () => () => ({
  api: {
    schedule: {
      isOpen: mockIsOpen,
      getByDay: mockGetByDay,
    },
  },
}))

// ── Tests ─────────────────────────────────────────────────────────────────────

describe('IsOpenBanner', () => {
  it('shows "Open Now" badge when the shop is open', async () => {
    mockIsOpen.mockResolvedValue({ isOpen: true })
    mockGetByDay.mockResolvedValue({
      isOpen: true,
      openTime: '09:00:00',
      closeTime: '18:00:00',
    })

    const { default: IsOpenBanner } = await import('~/components/schedule/IsOpenBanner.vue')
    const wrapper = mount(IsOpenBanner, withLocale())
    await flushPromises()

    expect(wrapper.text()).toContain('Open')
    expect(wrapper.text()).not.toContain('Closed')
  })

  it('speaks Portuguese on the Portuguese site', async () => {
    // These texts were hard-coded in English, so /pt-BR read "Open Now Closes
    // at 18:00" under a Portuguese headline.
    mockIsOpen.mockResolvedValue({ isOpen: true })
    mockGetByDay.mockResolvedValue({ isOpen: true, openTime: '09:00:00', closeTime: '18:00:00' })

    const { default: IsOpenBanner } = await import('~/components/schedule/IsOpenBanner.vue')
    const wrapper = mount(IsOpenBanner, withLocale('pt-BR'))
    await flushPromises()

    expect(wrapper.text()).toContain('Aberto agora')
    expect(wrapper.text()).toContain('Fecha às 18:00')
    expect(wrapper.text()).not.toContain('Open Now')
  })

  it('shows "Closed" badge when the shop is closed', async () => {
    mockIsOpen.mockResolvedValue({ isOpen: false })
    mockGetByDay.mockResolvedValue({
      isOpen: false,
      openTime: '09:00:00',
      closeTime: '18:00:00',
    })

    const { default: IsOpenBanner } = await import('~/components/schedule/IsOpenBanner.vue')
    const wrapper = mount(IsOpenBanner, withLocale())
    await flushPromises()

    expect(wrapper.text()).toContain('Closed')
    expect(wrapper.text()).not.toContain('Open Now')
  })

  it('shows the skeleton before the first fetch resolves', async () => {
    // Never resolve — component stays in loading state.
    mockIsOpen.mockReturnValue(new Promise(() => {}))

    const { default: IsOpenBanner } = await import('~/components/schedule/IsOpenBanner.vue')
    const wrapper = mount(IsOpenBanner, withLocale())

    // Before flushPromises: the status is still 'loading' → skeleton renders.
    expect(wrapper.find('.skeleton').exists()).toBe(true)
  })

  it('stops the skeleton and shows no verdict when the first check fails', async () => {
    // The bug: the error was swallowed and the status stayed "not loaded yet",
    // so the skeleton spun forever.
    mockIsOpen.mockRejectedValue(new Error('API down'))

    const { default: IsOpenBanner } = await import('~/components/schedule/IsOpenBanner.vue')
    const wrapper = mount(IsOpenBanner, withLocale())
    await flushPromises()

    expect(wrapper.find('.skeleton').exists()).toBe(false)
    // An outage is neither open nor closed.
    expect(wrapper.text()).not.toContain('Closed')
    expect(wrapper.text()).not.toContain('Open Now')
  })

  it('drops a previous answer when a later check fails, and recovers on the next', async () => {
    vi.useFakeTimers()
    try {
      mockIsOpen.mockResolvedValueOnce({ isOpen: true })
        .mockRejectedValueOnce(new Error('API down'))
        .mockResolvedValueOnce({ isOpen: false })

      const { default: IsOpenBanner } = await import('~/components/schedule/IsOpenBanner.vue')
      const wrapper = mount(IsOpenBanner, withLocale())
      await flushPromises()
      expect(wrapper.text()).toContain('Open Now')

      // Next poll fails: "Open Now" may no longer be true, so it goes.
      await vi.advanceTimersByTimeAsync(5 * 60 * 1_000)
      expect(wrapper.text()).not.toContain('Open Now')
      expect(wrapper.text()).not.toContain('Closed')

      // And the poll after that answers again.
      await vi.advanceTimersByTimeAsync(5 * 60 * 1_000)
      expect(wrapper.text()).toContain('Closed')

      wrapper.unmount()
    } finally {
      vi.useRealTimers()
    }
  })

  it("keeps the open/closed answer when only today's hours fail to load", async () => {
    mockIsOpen.mockResolvedValue({ isOpen: true })
    mockGetByDay.mockRejectedValue(new Error('API down'))

    const { default: IsOpenBanner } = await import('~/components/schedule/IsOpenBanner.vue')
    const wrapper = mount(IsOpenBanner, withLocale())
    await flushPromises()

    expect(wrapper.text()).toContain('Open Now')
    expect(wrapper.text()).not.toContain('Closes at')
  })

  it('clears the interval on unmount', async () => {
    const clearSpy = vi.spyOn(globalThis, 'clearInterval')
    const { default: IsOpenBanner } = await import('~/components/schedule/IsOpenBanner.vue')
    const wrapper = mount(IsOpenBanner, withLocale())
    await flushPromises()

    wrapper.unmount()

    expect(clearSpy).toHaveBeenCalled()
  })
})
