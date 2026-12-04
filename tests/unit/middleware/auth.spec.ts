// Unit tests for middleware/auth.ts.
// Verifies the redirect-to-login behaviour when the cookie is absent and the
// passthrough behaviour when the cookie is present.
//
// In the browser the guard reads document.cookie directly rather than through
// useCookie() (see readTokenCookie), so the tests set the real cookie. The
// listener that useCookie() would leave behind on each navigation is covered
// in cookieListeners.spec.ts.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
import type { RouteLocationNormalized } from 'vue-router'

// ── Cookie ────────────────────────────────────────────────────────────────────

function setTokenCookie(value: string | null): void {
  document.cookie = value === null
    ? 'bs_token=; max-age=0; path=/'
    : `bs_token=${encodeURIComponent(value)}; path=/`
}

// ── Nuxt composable mocks ─────────────────────────────────────────────────────

// vi.hoisted ensures the variable is initialized before mockNuxtImport's hoisted factory runs.
const mockNavigateTo = vi.hoisted(() => vi.fn())
mockNuxtImport('navigateTo', () => mockNavigateTo)

// defineNuxtRouteMiddleware just returns its callback unchanged in test context.
mockNuxtImport('defineNuxtRouteMiddleware', () => {
  return (fn: (to: RouteLocationNormalized) => unknown) => fn
})

// ── Import middleware after mocks ─────────────────────────────────────────────

const { default: authMiddleware } = await import('~/middleware/auth')

// ── Tests ─────────────────────────────────────────────────────────────────────

beforeEach(() => {
  setTokenCookie(null)
  mockNavigateTo.mockReset()
})

describe('middleware/auth', () => {
  it('redirects to /login with encoded path when cookie is absent', () => {
    setTokenCookie(null)

    const to = { fullPath: '/admin/appointments' } as RouteLocationNormalized
    ;(authMiddleware as (to: RouteLocationNormalized) => unknown)(to)

    expect(mockNavigateTo).toHaveBeenCalledWith(
      '/login?redirect=%2Fadmin%2Fappointments',
    )
  })

  it('does not redirect when a valid cookie is present', () => {
    setTokenCookie('valid-token')

    const to = { fullPath: '/admin/appointments' } as RouteLocationNormalized
    ;(authMiddleware as (to: RouteLocationNormalized) => unknown)(to)

    expect(mockNavigateTo).not.toHaveBeenCalled()
  })
})
