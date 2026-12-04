// The signed-in state, its empty value, the one way to clear it, and a way to
// read the session cookie without subscribing to it.
//
// A module of its own so that useApi can clear the state without importing
// useAuth: useAuth already imports useApi, and the cycle broke the mocks in
// useAuth's tests, which then reached the real API module.

/** Reactive auth state shared across all composable calls via useState. */
export interface AuthState {
  token: string | null
  email: string | null
  role: string | null
  userId: string | null
}

/**
 * Reads the auth cookie straight from document.cookie, in the browser. Null on
 * the server, where there is no document: server code that needs the request's
 * cookie has to use useCookie(), which is safe there (see below).
 *
 * Deliberately NOT useCookie(): every useCookie() call in the browser registers
 * a listener on window.cookieStore (or a BroadcastChannel) plus a watcher, and
 * releases them only when the effect scope it ran in is disposed. Two callers
 * never have a scope that ends:
 *
 *   * axios interceptors run in a microtask, with no scope at all, so nothing
 *     was ever cleaned up — a busy admin session issuing a few hundred requests
 *     accumulated a few hundred permanent listeners (SignalR's token factory
 *     keeps its own copy of this reader for the same reason);
 *   * route middleware runs inside the Nuxt app's own scope, which lasts as
 *     long as the tab — so the auth and admin guards added one listener and
 *     one watcher on every navigation through them.
 *
 * Each of those re-ran on every cookie write anywhere in the app, and the tab
 * got slower through the day with nothing in the console to explain it. On the
 * server the app instance is per request and thrown away with it, so a
 * useCookie() there costs nothing past the response.
 */
export function readTokenCookie(): string | null {
  if (import.meta.server || typeof document === 'undefined') return null
  const match = document.cookie.match(/(?:^|;\s*)bs_token=([^;]*)/)
  return match?.[1] ? decodeURIComponent(match[1]) : null
}

/** The state of nobody signed in. */
export function emptyAuthState(): AuthState {
  return { token: null, email: null, role: null, userId: null }
}

/**
 * Empties the signed-in state: what signing out does, minus the navigation
 * and the server call.
 *
 * For useApi's 401 handler, which used to clear only the cookie. The state in
 * useState('auth') kept its token, so isLoggedIn stayed true, and everything
 * that reads it carried on as if signed in: /login sent the visitor straight
 * back to where they came from, the admin middleware let them through, and
 * every request went out with no token and came back 401, until a full
 * reload. Signing out on another device is enough to cause it, because it
 * rotates the SecurityStamp and revokes this device's token.
 */
export function clearAuthState(): void {
  useState<AuthState>('auth', emptyAuthState).value = emptyAuthState()
}
