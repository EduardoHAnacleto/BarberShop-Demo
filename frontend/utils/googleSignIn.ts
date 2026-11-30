// Google Identity Services (GSI): where the SDK lives, and the one piece of
// state that has to outlive the page it was loaded on.
//
// The SDK is loaded by pages/login.vue and nowhere else. It used to be injected
// into the <head> of every page from nuxt.config.ts, so every visitor to the
// landing page downloaded 96 KB of Google's JavaScript — 81 KB of it never run
// — on a page with no sign-in on it, and on deployments with no Google client
// ID configured at all.

/** The GSI client library. */
export const GSI_SRC = 'https://accounts.google.com/gsi/client'

const SIGNED_OUT_KEY = 'gsi:signed-out'

/**
 * Remember that the user signed out, so the next GSI initialisation records it.
 *
 * login.vue initialises GSI with auto_select and shows One Tap on arrival, and
 * logout() lands there. Google's guidance for exactly that flow is that the
 * sign-out has to be recorded with disableAutoSelect(), or One Tap signs the
 * user straight back in — the "dead loop" its docs describe. disableAutoSelect
 * writes the g_state cookie, so it needs the SDK loaded.
 *
 * logout() still calls it directly, which covers the usual case: the user
 * signed in on /login, the SDK is still in this document after client-side
 * navigation, and the call lands. But after a full reload on /admin or /my the
 * SDK was never loaded there, the direct call is a no-op, and without this the
 * next /login would silently sign the user back in. Persisted in localStorage
 * rather than sessionStorage so a /login opened in another tab honours it too.
 */
export function markGoogleSignOut(): void {
  try {
    localStorage.setItem(SIGNED_OUT_KEY, '1')
  } catch {
    // Storage disabled (private mode, policy). The direct disableAutoSelect()
    // in logout() still covers the common case.
  }
}

/**
 * True, once, when a sign-out has happened since GSI last initialised.
 * Consumes the marker: the sign-out only has to be recorded a single time.
 */
export function consumeGoogleSignOut(): boolean {
  try {
    if (localStorage.getItem(SIGNED_OUT_KEY) !== '1') return false
    localStorage.removeItem(SIGNED_OUT_KEY)
    return true
  } catch {
    return false
  }
}
