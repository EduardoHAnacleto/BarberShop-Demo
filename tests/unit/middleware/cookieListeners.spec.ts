// Unit tests for middleware/auth.ts and middleware/admin.ts — a navigation
// through either guard must not leave a cookie subscription behind.
//
// Nuxt runs route middleware inside the app's own effect scope, which lasts as
// long as the tab. useCookie() subscribes to the cookie in the browser (a
// cookieStore listener, or a BroadcastChannel where there is no cookieStore,
// plus a watcher) and releases that only when its scope is disposed — so each
// navigation through a guard that called it added one more, for good. The auth
// guard called useCookie() itself; the admin guard did through useAuth().
//
// Nothing here is mocked: the real useCookie, useAuth and middleware run the
// way the router runs them, via nuxtApp.runWithContext. happy-dom has no
// cookieStore, so useCookie subscribes through a BroadcastChannel named after
// the cookie, and that is what is counted.
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import type { RouteLocationNormalized } from 'vue-router'
import { clearAuthState } from '~/composables/authState'

// ── Counting subscriptions ───────────────────────────────────────────────────

const opened: BroadcastChannel[] = []

class CountingChannel extends BroadcastChannel {
  constructor(name: string) {
    super(name)
    if (name === 'nuxt:cookies:bs_token') opened.push(this)
  }
}

// ── Cookie ───────────────────────────────────────────────────────────────────

// A token useAuth accepts: decodable, an hour from expiry, Admin role.
function adminToken(): string {
  const encode = (o: object) => btoa(JSON.stringify(o))
  const exp = Math.floor(Date.now() / 1000) + 3600
  return `${encode({ alg: 'HS256', typ: 'JWT' })}.${encode({ sub: '1', email: 'a@b.com', role: 'Admin', exp })}.sig`
}

beforeEach(() => {
  vi.stubGlobal('BroadcastChannel', CountingChannel)
  clearAuthState()
  document.cookie = `bs_token=${adminToken()}; path=/`
})

afterEach(() => {
  for (const channel of opened.splice(0)) channel.close()
  vi.unstubAllGlobals()
  document.cookie = 'bs_token=; max-age=0; path=/'
  clearAuthState()
})

// ── Helpers ──────────────────────────────────────────────────────────────────

type Guard = (to: RouteLocationNormalized, from: RouteLocationNormalized) => unknown

// Navigates through the guard `times` times, in the app-wide scope, exactly as
// the router plugin calls middleware.
function navigate(guard: Guard, times: number): void {
  const nuxtApp = useNuxtApp()
  for (let i = 0; i < times; i++) {
    const to = { fullPath: `/admin/page-${i}`, path: `/admin/page-${i}` } as RouteLocationNormalized
    const result = nuxtApp.runWithContext(() => guard(to, to))
    // A signed-in admin is let through: no redirect was asked for.
    expect(result).toBeUndefined()
  }
}

// ── Tests ────────────────────────────────────────────────────────────────────

describe('route guards — no cookie subscription per navigation', () => {
  it('the auth guard subscribes to nothing, however many times it runs', async () => {
    const { default: authGuard } = await import('~/middleware/auth')

    navigate(authGuard as Guard, 10)

    // The bug: one subscription per navigation, ten after ten.
    expect(opened).toHaveLength(0)
  })

  it('the admin guard does not add a subscription on each navigation', async () => {
    const { default: adminGuard } = await import('~/middleware/admin')

    // The first navigation signs the session in from the cookie, which writes
    // the cookie once — a single subscription, once per page load.
    navigate(adminGuard as Guard, 1)
    const afterFirst = opened.length

    navigate(adminGuard as Guard, 9)

    // The bug: useAuth() opened another one on every call, so ten
    // navigations left ten more behind than the first did.
    expect(opened).toHaveLength(afterFirst)
    expect(afterFirst).toBeLessThanOrEqual(1)
  })
})
