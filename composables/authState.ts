// The signed-in state, its empty value, and the one way to clear it.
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
