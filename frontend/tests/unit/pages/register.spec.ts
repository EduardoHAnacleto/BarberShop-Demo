// Unit tests for pages/register.vue — what the page claims after the account
// is created.
//
// The page ignored setToken()'s result. When the API returned a token the
// client could not use (malformed, already expired), it still showed "Account
// created! Redirecting…", and the redirect three seconds later met the auth
// guard with no session and landed on /login.
//
// Only the failure path is mounted here. The success path swaps the form for
// the confirmation panel, and happy-dom 16 reports a <form>'s nextSibling as
// null, so Vue cannot unmount the branch holding it and the switch throws in
// this environment (not in a browser). setToken's own true/false contract is
// covered in useAuth.spec.
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { ref } from 'vue'
import { mount, flushPromises } from '@vue/test-utils'
import type { VueWrapper } from '@vue/test-utils'
import { createI18n } from 'vue-i18n'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import en from '~/i18n/locales/en.json'
import { MIN_PASSWORD_LENGTH } from '~/utils/validation'

// ── Mocks ─────────────────────────────────────────────────────────────────────

const register = vi.hoisted(() => vi.fn())
mockNuxtImport('useApi', () => () => ({ api: { auth: { register } } }))

// setToken's result is what the page must act on; the stub also flips
// isLoggedIn on success, as the real one does, so the page's redirect-away
// watcher sees what it would see in the app.
const auth = vi.hoisted(() => ({ tokenUsable: true }))
const isLoggedIn = ref(false)
mockNuxtImport('useAuth', () => () => ({
  isLoggedIn,
  setToken: () => {
    isLoggedIn.value = auth.tokenUsable
    return auth.tokenUsable
  },
}))

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }))
mockNuxtImport('useToast', () => () => toast)

const navigate = vi.hoisted(() => vi.fn())
mockNuxtImport('navigateTo', () => navigate)

mockNuxtImport('useLocalePath', () => () => (path: string) => path)

mockNuxtImport('definePageMeta', () => vi.fn())

// ── Helpers ───────────────────────────────────────────────────────────────────

beforeEach(() => {
  // Only the timers: flushPromises below waits on setImmediate.
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] })
  isLoggedIn.value = false
  auth.tokenUsable = true
  register.mockResolvedValue({ token: 'issued-token', email: 'alice@example.com', userRole: 'Client' })
  toast.error.mockReset()
  navigate.mockReset()
})

afterEach(() => {
  vi.useRealTimers()
})

async function registerAlice(): Promise<VueWrapper> {
  const { default: Page } = await import('~/pages/register.vue')
  const i18n = createI18n({ legacy: false, locale: 'en', messages: { en, 'pt-BR': en } })
  const wrapper = mount(Page, {
    global: { plugins: [i18n], stubs: { NuxtLink: { template: '<a><slot /></a>' } } },
  })

  await wrapper.find('#reg-name').setValue('Alice Silva')
  await wrapper.find('#reg-email').setValue('alice@example.com')
  await wrapper.find('#reg-password').setValue('x'.repeat(MIN_PASSWORD_LENGTH))
  await wrapper.find('form').trigger('submit')
  await flushPromises()
  return wrapper
}

// ── Tests ─────────────────────────────────────────────────────────────────────

describe('/register — after the account is created', () => {
  it('does not announce success when the returned token is unusable', async () => {
    auth.tokenUsable = false

    const wrapper = await registerAlice()

    expect(toast.error).toHaveBeenCalledWith(
      "Your account was created, but we couldn't sign you in. Please sign in with your new password.",
    )
    // The bug: the success panel, then a redirect that bounced to /login.
    expect(wrapper.text()).not.toContain('Account created!')
    expect(wrapper.find('#reg-name').exists()).toBe(true)

    vi.advanceTimersByTime(5_000)
    expect(navigate).not.toHaveBeenCalled()
  })
})
