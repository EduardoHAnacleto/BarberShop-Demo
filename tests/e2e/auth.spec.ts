// E2E tests for the authentication flow.
// Precondition: API running at http://localhost:8080 with the seeded admin.
//
// The lockout test used to burn five failed logins against that shared admin
// and leave it locked for every spec that ran afterwards — the single largest
// source of cascading failures in this suite. It now locks a throwaway account
// it creates and deletes itself.
import { test, expect, seedSession, ADMIN } from './fixtures'

const ADMIN_EMAIL = ADMIN.email
const ADMIN_PASSWORD = ADMIN.password

// ── Shared helper ─────────────────────────────────────────────────────────────

// Fills the login form and clicks submit. Does not wait for navigation.
async function fillLoginForm(
  page: import('@playwright/test').Page,
  email: string,
  password: string,
): Promise<void> {
  await page.fill('#email', email)
  await page.fill('#password', password)
  await page.click('button[type="submit"]')
}

// ── Auth tests ────────────────────────────────────────────────────────────────

test.describe('auth — login flow', () => {
  test('login with valid admin credentials redirects to /admin with sidebar visible', async ({
    page,
  }) => {
    await page.goto('/login')
    await fillLoginForm(page, ADMIN_EMAIL, ADMIN_PASSWORD)

    // After a successful login the watchEffect in login.vue redirects to /admin.
    await expect(page).toHaveURL('/admin')

    // The admin layout renders the sidebar as an <aside> element.
    await expect(page.locator('aside')).toBeVisible()
  })

  test('login with invalid credentials stays on /login and shows an error toast', async ({
    page,
  }) => {
    await page.goto('/login')
    await fillLoginForm(page, 'wrong@example.com', 'wrongpassword')

    // A failed login must not leave the login page.
    await expect(page).toHaveURL('/login')

    // An error toast must appear with a non-empty message.
    const toast = page.locator('.toast').first()
    await expect(toast).toBeVisible()
    await expect(toast.locator('span.flex-1')).not.toBeEmpty()
  })

  test('logout clears the cookie and redirects to /login', async ({ page, api }) => {
    // Its own admin account: signing out rotates the SecurityStamp and
    // revokes every token for that user, and doing that to the shared admin
    // quietly broke specs scheduled later in the run.
    const user = await api.adminUser()

    await page.goto('/login')
    await fillLoginForm(page, user.email, user.password)
    await expect(page).toHaveURL('/admin')

    // Click "Sign out" in the sidebar footer.
    await page.click('button[aria-label="Sign out"]')
    await expect(page).toHaveURL('/login')

    // The bs_token cookie must be absent after logout.
    const cookies = await page.context().cookies()
    const token = cookies.find((c) => c.name === 'bs_token')
    expect(token).toBeUndefined()
  })

  test('accessing a protected route without login redirects to /login with redirect param', async ({
    page,
  }) => {
    await page.goto('/admin')

    // The middleware builds the param with encodeURIComponent, but asserting
    // the encoded spelling tests Vue Router's serialiser rather than the app:
    // the router re-serialises the query and leaves "/" literal, which RFC
    // 3986 allows in a query value. Assert the decoded value instead — that
    // is what login.vue actually reads.
    await expect(page).toHaveURL(/\/login\?redirect=/)
    expect(new URL(page.url()).searchParams.get('redirect')).toBe('/admin')
  })

  test('post-login redirect sends user to the originally requested route', async ({ page }) => {
    // Navigate to a protected sub-route without being logged in.
    await page.goto('/admin/appointments')
    await expect(page).toHaveURL(/\/login\?redirect=/)
    expect(new URL(page.url()).searchParams.get('redirect')).toBe('/admin/appointments')

    // Log in — login.vue reads route.query.redirect and navigates there.
    await fillLoginForm(page, ADMIN_EMAIL, ADMIN_PASSWORD)
    await expect(page).toHaveURL('/admin/appointments')
  })

  test('password field visibility toggles between password and text type', async ({ page }) => {
    await page.goto('/login')

    const passwordInput = page.locator('#password')

    // Default state: input should mask the value.
    await expect(passwordInput).toHaveAttribute('type', 'password')

    // Click the eye icon to reveal the password.
    await page.click('button[aria-label="Show password"]')
    await expect(passwordInput).toHaveAttribute('type', 'text')

    // Click again to re-mask.
    await page.click('button[aria-label="Hide password"]')
    await expect(passwordInput).toHaveAttribute('type', 'password')
  })
})

// ── Role-based access ─────────────────────────────────────────────────────────

test.describe('auth — role-based redirect', () => {
  test('user with non-Admin role is redirected to / when accessing /admin', async ({ page, api }) => {
    // Creates the account it needs, rather than waiting for one to exist.
    //
    // This used to skip itself unless USER_EMAIL and USER_PASSWORD were set,
    // which nothing sets, so the one case covering "a signed-in non-admin
    // cannot reach the admin area" never ran anywhere — the single rule that
    // keeps a client out of the staff console. UserRoles.User is 1; the
    // fixture deletes the account on teardown.
    const user = await api.throwawayUser(1, 'nonadmin')

    await page.goto('/login')
    await seedSession(page, { email: user.email, password: user.password })

    // Not /admin yet: establish that the account really is signed in, so a
    // redirect below is the role guard turning it away and not an
    // unauthenticated bounce, which would pass for the wrong reason.
    await page.goto('/')
    await expect(page).toHaveURL('/')
    await expect(page.getByRole('link', { name: 'Dashboard' })).toHaveCount(0)

    await page.goto('/admin')
    await expect(page).toHaveURL('/')
  })
})

// ── Lockout test — potentially destructive ────────────────────────────────────

test.describe('auth — account lockout', () => {
  test('5 failed login attempts trigger an account-locked message', async ({ page, api }) => {
    // Its own account, created and deleted by this test. Locking the shared
    // admin here is what used to break every admin spec scheduled after it,
    // with a failure message that pointed nowhere near the cause.
    const victim = await api.lockoutUser()

    // The threshold is reached through the API helper rather than six form
    // submissions: the auth endpoint allows 30 requests per minute per IP,
    // and in a full run that budget is already spent by the time this spec
    // starts, so the attempts came back throttled and never locked anything.
    // The helper waits the window out and confirms the account really locked.
    await api.lockAccount(victim.email)

    // What this test is actually about: the UI surfaces the lockout.
    await page.goto('/login')
    await page.fill('#email', victim.email)
    await page.fill('#password', 'WrongPassword!99')
    await page.click('button[type="submit"]')

    // Match by text, not position: toasts linger and stack, so .first() was
    // the oldest one and still read "Invalid credentials".
    await expect(page.locator('.toast').filter({ hasText: /locked/i })).toBeVisible()
  })
})
