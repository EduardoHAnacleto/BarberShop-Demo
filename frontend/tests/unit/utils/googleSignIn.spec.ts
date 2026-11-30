// Unit tests for utils/googleSignIn.ts — the sign-out marker that keeps One Tap
// from signing a user straight back in after they log out.
//
// The case it exists for: login.vue initialises GSI with auto_select and shows
// One Tap on arrival, and logout() lands there. If the sign-out is not recorded
// with disableAutoSelect() first, the user is signed back in without a click —
// the "dead loop" Google's docs warn about. The SDK is only loaded on /login, so
// a logout after a full reload elsewhere cannot record it directly; it leaves
// this marker for /login to act on instead.
import { describe, it, expect, beforeEach, vi, afterEach } from 'vitest'
import { markGoogleSignOut, consumeGoogleSignOut, GSI_SRC } from '~/utils/googleSignIn'

describe('googleSignIn — the sign-out marker', () => {
  beforeEach(() => {
    localStorage.clear()
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('reports nothing pending when no one has signed out', () => {
    expect(consumeGoogleSignOut()).toBe(false)
  })

  it('reports a sign-out recorded by logout()', () => {
    markGoogleSignOut()
    expect(consumeGoogleSignOut()).toBe(true)
  })

  it('reports it exactly once', () => {
    // The sign-out only has to be recorded a single time. Reporting it again
    // would call disableAutoSelect() on every later visit to /login, and a user
    // who had since signed back in with Google would never get auto sign-in
    // again — the opposite failure.
    markGoogleSignOut()
    expect(consumeGoogleSignOut()).toBe(true)
    expect(consumeGoogleSignOut()).toBe(false)
  })

  it('collapses repeated sign-outs into one', () => {
    markGoogleSignOut()
    markGoogleSignOut()
    expect(consumeGoogleSignOut()).toBe(true)
    expect(consumeGoogleSignOut()).toBe(false)
  })

  it('survives across tabs, which share localStorage', () => {
    // Written as another tab would see it: a /login opened elsewhere after the
    // logout must still honour it. sessionStorage would not.
    markGoogleSignOut()
    expect(localStorage.getItem('gsi:signed-out')).toBe('1')
  })

  it('does not throw when storage is unavailable', () => {
    // Private mode and storage policies make localStorage throw. logout() must
    // still finish — its direct disableAutoSelect() covers the common case.
    //
    // The whole global is replaced rather than spying on Storage.prototype:
    // under happy-dom the methods live on the instance, so a prototype spy is
    // never reached and the real storage quietly answers instead.
    const denied = () => { throw new DOMException('denied', 'SecurityError') }
    vi.stubGlobal('localStorage', {
      getItem: denied,
      setItem: denied,
      removeItem: denied,
      clear: denied,
      key: denied,
      length: 0,
    })

    expect(() => markGoogleSignOut()).not.toThrow()
    expect(consumeGoogleSignOut()).toBe(false)
  })
})

describe('googleSignIn — the SDK location', () => {
  it('points at Google\'s client library', () => {
    expect(GSI_SRC).toBe('https://accounts.google.com/gsi/client')
  })
})
