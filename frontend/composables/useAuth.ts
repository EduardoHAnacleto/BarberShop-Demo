// Authentication composable. Manages the JWT stored in the bs_token cookie,
// hydrates global auth state on client load, and exposes login/logout actions.
// See sprint plan S1.4 for the full spec.
import { jwtDecode } from 'jwt-decode'
import type { AuthResponse } from '~/types'
import { markGoogleSignOut } from '~/utils/googleSignIn'
import { emptyAuthState, readTokenCookie, type AuthState } from '~/composables/authState'

// .NET's default JwtSecurityTokenHandler emits role under the long Microsoft
// claim URI rather than the short "role" key. We accept either so the same
// composable works against any IdP that follows the JWT short-name convention.
const ROLE_CLAIM_URI = 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role'

// Shape of the decoded JWT payload issued by the BarberShop API.
interface JwtPayload {
  sub: string
  email: string
  role?: string
  'http://schemas.microsoft.com/ws/2008/06/identity/claims/role'?: string
  exp: number
}

export function useAuth() {
  // Global state — one instance per Nuxt app, shared across all components.
  const state = useState<AuthState>('auth', emptyAuthState)

  // The JWT stays valid until the user logs out or their credentials change
  // (server-side SecurityStamp revocation), so the cookie only controls how
  // long the browser keeps the session: session-scoped by default, one year
  // when "Remember me" is checked (matching the token's own expiry).
  const REMEMBER_ME_MAX_AGE = 60 * 60 * 24 * 365

  // Single source of truth for the bs_token cookie binding. `secure` is
  // enabled in production only; dev runs over plain HTTP on localhost and
  // browsers refuse to set Secure cookies on non-HTTPS origins. maxAge
  // undefined creates a session cookie that dies when the browser closes.
  function tokenCookie(maxAge?: number) {
    return useCookie<string | null>('bs_token', {
      maxAge,
      secure: !import.meta.dev,
      sameSite: 'lax',
    })
  }

  const { api } = useApi()
  const toast = useToast()

  // ── Internal helpers ────────────────────────────────────────────────────

  // Clears auth state and the cookie without navigating anywhere. Used for
  // tokens that are unusable on arrival, where there is no session to end and
  // no reason to interrupt whatever page the visitor is on.
  function _clearSession(): void {
    state.value = emptyAuthState()
    tokenCookie().value = null
  }

  // Decodes the JWT, validates expiry, and populates auth state + cookie.
  // Returns false (having cleared the session) when the token is unusable.
  // When rememberMe=true, rewrites the cookie with a one-year lifetime so the
  // session survives browser restarts.
  function _hydrate(token: string, rememberMe: boolean = false): boolean {
    let decoded: JwtPayload

    try {
      decoded = jwtDecode<JwtPayload>(token)
    } catch {
      // A malformed cookie value must not be able to take the app down.
      // This runs in the *body* of the composable, which means it runs in the
      // setup of PublicNavbar (on every public page) and of /login itself — so
      // an unparseable bs_token threw a fatal error on every route the visitor
      // could use to fix it, including the one that clears the cookie. The
      // only escape was devtools.
      _clearSession()
      return false
    }

    // `exp` is typed as required but nothing validates the payload at runtime.
    // A token without it produced `undefined * 1000 = NaN`, and `NaN < x` is
    // false — so a token with no expiry was accepted as valid forever.
    if (typeof decoded.exp !== 'number' || decoded.exp * 1000 < Date.now()) {
      _clearSession()
      return false
    }

    state.value = {
      token,
      email: decoded.email,
      role: decoded.role ?? decoded[ROLE_CLAIM_URI] ?? null,
      userId: decoded.sub,
    }

    tokenCookie(rememberMe ? REMEMBER_ME_MAX_AGE : undefined).value = token
    return true
  }

  // Re-hydrate from an existing cookie when the client first loads and the
  // global state is still empty (e.g. after a page refresh).
  //
  // A stale cookie here is cleared in place rather than routed away from:
  // this code path runs during the setup of any component that calls useAuth(),
  // so navigating from it would eject a visitor reading the public home page
  // to /login for no reason they could perceive.
  //
  // Read without subscribing (see readTokenCookie). This body runs on every
  // useAuth() call, and the admin route guard makes one on every navigation,
  // inside the app-wide scope that is never disposed: the tokenCookie() that
  // stood here left a cookie listener and a watcher behind each time, only to
  // read one value. On the server nothing is hydrated, so nothing is read.
  if (import.meta.client && !state.value.token) {
    const existingToken = readTokenCookie()
    if (existingToken) _hydrate(existingToken)
  }

  // ── Public actions ───────────────────────────────────────────────────────

  // Authenticates with email/password; returns true on success.
  // rememberMe asks the API for a long-lived JWT and persists the cookie 30 days.
  async function login(
    email: string,
    password: string,
    rememberMe: boolean = false,
  ): Promise<boolean> {
    try {
      const res: AuthResponse = await api.auth.login({ email, password, rememberMe })
      // A token the client cannot use is a failed sign-in, not a successful
      // one: reporting success here would leave the user on a "signed in" UI
      // with no session behind it.
      if (!_hydrate(res.token, rememberMe)) {
        toast.error('Sign-in failed: the server returned an unusable session token.')
        return false
      }
      toast.success('Signed in successfully')
      return true
    } catch (error: unknown) {
      // Show the API's error message verbatim so lockout messages reach the user.
      toast.error(apiErrorMessage(error, 'Login failed'))
      return false
    }
  }

  // Authenticates with a Google Identity Services credential; returns true on
  // success. rememberMe behaves identically to the email/password flow.
  async function loginWithGoogle(
    idToken: string,
    rememberMe: boolean = false,
  ): Promise<boolean> {
    try {
      const res: AuthResponse = await api.auth.google(idToken, rememberMe)
      if (!_hydrate(res.token, rememberMe)) {
        toast.error('Sign-in failed: the server returned an unusable session token.')
        return false
      }
      toast.success('Signed in with Google')
      return true
    } catch (error: unknown) {
      toast.error(apiErrorMessage(error, 'Google login failed'))
      return false
    }
  }

  // Revokes the session server-side (SecurityStamp rotation kills every JWT
  // issued for this user), then clears all local auth state and redirects to
  // the login page. Also tells Google to skip auto-select on the next visit
  // so the user can pick a different account (without this, One Tap would
  // immediately re-sign them in with the same Google account they just
  // logged out from).
  async function logout(): Promise<void> {
    // Best-effort: the call must happen while the cookie still holds the
    // token. A failure (offline, token already revoked/expired) must never
    // block the local logout.
    try {
      if (state.value.token) await api.auth.logout()
    } catch {
      // Local logout proceeds regardless.
    }

    // Close every hub. These sockets authenticated with a token the server has
    // just revoked (logout rotates the SecurityStamp), so leaving them open
    // kept pushing events into a dead session — each one triggering a refetch
    // that 401s, which the interceptor answers by clearing the cookie and
    // redirecting again, in a slow loop.
    //
    // Deliberately not awaited: signing out must not wait on a WebSocket close
    // handshake, and _hydrate() calls logout() from a synchronous path where an
    // extra await would defer the redirect past the caller's next tick.
    if (import.meta.client) {
      void useSignalR().disconnectAll().catch(() => {
        // Sockets already gone; local logout proceeds regardless.
      })
    }

    state.value = emptyAuthState()
    tokenCookie().value = null
    if (import.meta.client) {
      // Direct when the SDK is in this document — after signing in on /login
      // it stays loaded across client-side navigation. The marker covers the
      // case where it is not: after a full reload here the SDK was never
      // loaded, this call is a no-op, and /login records the sign-out before
      // showing One Tap instead. See utils/googleSignIn.ts.
      window.google?.accounts.id.disableAutoSelect()
      markGoogleSignOut()
    }
    navigateTo('/login')
  }

  // ── Computed flags ───────────────────────────────────────────────────────

  // True whenever a valid (non-null) token is present.
  const isLoggedIn = computed(() => !!state.value.token)

  // True when the decoded JWT role is "Admin".
  const isAdmin = computed(() => state.value.role === 'Admin')

  // The email address from the decoded JWT, or null if not authenticated.
  const userEmail = computed(() => state.value.email)

  // The subject (user ID) from the decoded JWT, or null if not authenticated.
  const userId = computed(() => state.value.userId)

  // Hydrates auth state from an externally obtained token (e.g. registration
  // response). Returns false, having cleared the session, when the token is
  // unusable — the same contract as login(), so a caller cannot report a
  // sign-in that did not happen.
  function setToken(token: string): boolean {
    return _hydrate(token)
  }

  return { login, loginWithGoogle, logout, setToken, isLoggedIn, isAdmin, userEmail, userId }
}
