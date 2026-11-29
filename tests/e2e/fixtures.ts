// Shared fixtures for the E2E suite.
//
// The suite runs serially against one long-lived database with no reset
// between tests, so until now every spec both read and wrote the same seed.
// That made results depend on execution order and on whatever earlier runs
// had left behind: the set of failing tests moved from run to run, and tests
// that passed alone failed in the full suite. Three things caused it.
//
//   1. One shared admin account. The lockout spec deliberately burns five
//      failed logins against it, and every later spec that signs in as admin
//      then failed with no obvious connection to the cause.
//   2. Rows picked positionally. `.first()` on a table means "whatever sorts
//      first right now", which is a different record depending on what other
//      specs created or deleted.
//   3. No cleanup. Records accumulated across runs, so the grid a test saw on
//      a clean machine was not the grid it saw on the tenth run.
//
// The fixtures here address all three: each test gets its own admin session,
// its own uniquely named records, and those records are deleted afterwards
// whether the test passed or failed.
import { test as base, expect, request as playwrightRequest, type APIRequestContext, type APIResponse, type Page } from '@playwright/test'

export const API_URL = process.env.API_URL ?? 'http://localhost:8080'
export const BASE_URL = process.env.BASE_URL ?? 'http://localhost:3001'

export const ADMIN = {
  email: process.env.ADMIN_EMAIL ?? 'admin@barbershop.com',
  password: process.env.ADMIN_PASSWORD ?? 'Admin@123',
}

/** Suffix that makes a record identifiable and unique to one test. */
export function uniqueSuffix(): string {
  return `${Date.now()}${Math.floor(Math.random() * 1000)}`
}

async function adminToken(request: APIRequestContext): Promise<string> {
  const res = await request.post(`${API_URL}/api/auth/login`, { data: ADMIN })
  if (!res.ok()) {
    throw new Error(
      `Admin login failed with ${res.status()}. If this says the account is locked, ` +
      'a spec is burning failed logins against the shared admin — see lockoutUser.',
    )
  }
  return (await res.json()).token as string
}

/**
 * Waits until Nuxt has hydrated the page it just loaded: the same signal
 * @nuxt/test-utils' own waitForHydration reads, which Nuxt exposes in
 * production builds too.
 *
 * Until then the server-rendered form is on screen but not yet Vue's. Text
 * typed into it is wiped when v-model takes the inputs over, and a click on a
 * button with no handler yet does nothing. page.goto resolves on the load
 * event, and on this app hydration finishes 50-100 ms after it, so a test that
 * typed straight away lost the race on some runs. The symptom was a login
 * whose email field ended up empty: the browser's own `required` check
 * blocked the submit, and the test timed out waiting for /admin, or for an
 * error toast that never came.
 */
export async function waitForHydration(page: Page): Promise<void> {
  await page.waitForFunction(
    () => (window as unknown as { useNuxtApp?: () => { isHydrating: boolean } })
      .useNuxtApp?.().isHydrating === false,
    null,
    // Bounded, so a page that never hydrates fails here and says so.
    { timeout: 15_000 },
  )
}

/** Signs in through the UI and waits for the admin surface. */
/**
 * Types credentials into the login form and makes sure they stayed there.
 *
 * Arriving on /login through a client-side redirect from a protected page
 * swaps the admin layout for the default one with an out-in transition, and
 * the form can mount a second time after it first appears. Text typed into
 * the first mount is lost: "post-login redirect" failed now and then with
 * both fields empty on screen. So this waits until no page or layout
 * transition is running, then fills until both values hold.
 */
export async function fillCredentials(page: Page, email: string, password: string): Promise<void> {
  await page.waitForFunction(() => !document.querySelector(
    '.page-enter-active, .page-leave-active, .layout-enter-active, .layout-leave-active',
  ))
  await expect(async () => {
    await page.fill('#email', email)
    await page.fill('#password', password)
    await expect(page.locator('#email')).toHaveValue(email, { timeout: 1_000 })
    await expect(page.locator('#password')).toHaveValue(password, { timeout: 1_000 })
  }).toPass({ timeout: 15_000 })
}

export async function loginAsAdmin(page: Page): Promise<void> {
  await page.goto('/login')
  await fillCredentials(page, ADMIN.email, ADMIN.password)
  await page.click('button[type="submit"]')
  await expect(page).toHaveURL(/\/admin$/)
}

export interface Created { id: number }

/**
 * Creates records through the API and removes them when the test ends.
 *
 * Tests assert against the record they made, by its unique name, instead of
 * whatever happens to be in row one.
 */
export class Fixtures {
  private readonly cleanup: Array<() => Promise<void>> = []

  constructor(
    private readonly request: APIRequestContext,
    private token: string,
  ) {}

  private get headers() {
    return { Authorization: `Bearer ${this.token}` }
  }

  /** Admin auth headers, for requests a test issues directly. */
  authHeaders(): Record<string, string> {
    return this.headers
  }

  /**
   * Re-authenticates after the shared token stops being accepted.
   *
   * The token is created once per worker to stay under the auth rate limit,
   * but the backend revokes outstanding tokens by rotating the user's
   * SecurityStamp — which auth.spec's logout test does to the admin. Every
   * later API call in that worker then came back 401, surfacing as
   * "POST /users failed: 401" in a spec that had nothing to do with logout.
   */
  private async reauth(): Promise<void> {
    this.token = await adminToken(this.request)
  }

  /** Runs a request, retrying once with a fresh token if the first is refused. */
  private async authed(
    send: (headers: Record<string, string>) => Promise<APIResponse>,
  ): Promise<APIResponse> {
    const first = await send(this.headers)
    if (first.status() !== 401) return first
    await this.reauth()
    return send(this.headers)
  }

  private track(path: string, id: number): void {
    // Unshift so teardown runs newest-first: a worker created for an
    // appointment has to outlive it.
    this.cleanup.unshift(async () => {
      await this.request.delete(`${API_URL}${path}/${id}`, { headers: this.headers })
        .catch(() => { /* already gone, or blocked by history — not this test's problem */ })
    })
  }

  private async create<T extends Created>(path: string, body: unknown): Promise<T> {
    const res = await this.authed((headers) =>
      this.request.post(`${API_URL}${path}`, { data: body, headers }))
    if (!res.ok()) throw new Error(`POST ${path} failed: ${res.status()} ${await res.text()}`)
    const created = await res.json() as T
    this.track(path, created.id)
    return created
  }

  /**
   * Registers a record the test created through the UI, so it is removed too.
   *
   * The id is not known at that point, so teardown looks it up by the unique
   * name the test typed. Without this the "create" specs leaked a row on
   * every run, and the tables they later assert against kept growing.
   */
  trackUiCreated(path: string, value: string, field: 'name' | 'email' | 'customerName' = 'name'): void {
    this.cleanup.unshift(async () => {
      const res = await this.request.get(`${API_URL}${path}/all`, { headers: this.headers })
        .catch(() => null)
      if (!res?.ok()) return
      const rows = await res.json() as Array<Record<string, unknown> & { id: number }>
      for (const row of rows.filter((r) => r[field] === value)) {
        await this.request.delete(`${API_URL}${path}/${row.id}`, { headers: this.headers })
          .catch(() => { /* already gone */ })
      }
    })
  }

  async service(overrides: Record<string, unknown> = {}) {
    return this.create<Created & { name: string; price: number }>('/api/services', {
      name: `Svc ${uniqueSuffix()}`,
      description: 'Created by an E2E test',
      duration: 30,
      price: 25,
      ...overrides,
    })
  }

  async customer(overrides: Record<string, unknown> = {}) {
    return this.create<Created & { name: string }>('/api/customers', {
      name: `Cust ${uniqueSuffix()}`,
      email: `cust${uniqueSuffix()}@example.com`,
      phoneNumber: '+64 9 000 0000',
      ...overrides,
    })
  }

  async worker(overrides: Record<string, unknown> = {}) {
    return this.create<Created & { name: string }>('/api/workers', {
      name: `Worker ${uniqueSuffix()}`,
      email: `worker${uniqueSuffix()}@example.com`,
      phoneNumber: '+64 9 000 0000',
      address: '1 Test St',
      position: 'Barber',
      wagePerHour: 30,
      ...overrides,
    })
  }

  /**
   * Books an appointment directly, so a test can set up the state it needs
   * without walking the booking wizard first.
   *
   * `scheduledFor` is naive wall-clock in the shop's zone — no Z, no offset.
   * The API stores it as given, and sending a UTC instant here would land the
   * booking at the wrong hour.
   */
  async appointment(scheduledFor: string, overrides: Record<string, unknown> = {}) {
    return this.create<Created & { scheduledFor: string }>('/api/appointments', {
      customerId: 1,
      workerId: 1,
      serviceId: 1,
      scheduledFor,
      status: 0,
      ...overrides,
    })
  }

  /**
   * POST an appointment and hand back the raw response, errors included.
   *
   * A successful booking is registered for cleanup just like one made through
   * the factory. Without that the winner of a race test survived the run and
   * blocked the slot for the next one — the retry then saw both requests
   * refused, which looks like the guard over-rejecting rather than leftover
   * state.
   */
  async tryBook(body: Record<string, unknown>) {
    const res = await this.authed((headers) =>
      this.request.post(`${API_URL}/api/appointments`, { data: body, headers }))

    if (res.status() === 201) {
      // APIResponse buffers its body, so reading it here does not consume it
      // for the caller.
      const created = await res.json() as { id: number }
      this.track('/api/appointments', created.id)
    }

    return res
  }

  /** PUT an appointment and hand back the raw response, errors included. */
  async tryReschedule(id: number, body: Record<string, unknown>) {
    return this.authed((headers) =>
      this.request.put(`${API_URL}/api/appointments/${id}`, { data: body, headers }))
  }

  /**
   * A throwaway account for tests that damage the one they sign in with —
   * the lockout spec above all. Burning attempts against the shared admin
   * locked it for every spec that ran afterwards.
   */
  async throwawayUser(userRole = 0, prefix = 'user') {
    const password = `Throwaway@${uniqueSuffix()}`
    const email = `${prefix}${uniqueSuffix()}@example.com`
    const user = await this.create<Created>('/users', {
      email,
      passwordHash: password,
      userRole,
      isActive: true,
    })
    return { ...user, email, password }
  }

  /** A client account for tests that lock the account they sign in with. */
  lockoutUser() {
    return this.throwawayUser(0, 'lockout')
  }

  /**
   * An admin account for tests that sign out.
   *
   * Logging out rotates the user's SecurityStamp, which revokes every token
   * issued for them — including the worker-scoped one the rest of the suite
   * shares. Doing that to the seeded admin left later specs holding a cookie
   * the auth middleware accepts (it only checks that one is present) while
   * every API call behind the page came back 401, so pages rendered their
   * error state and table-waiting hooks timed out.
   */
  adminUser() {
    return this.throwawayUser(3, 'signout')
  }

  /**
   * Drives an account into lockout and confirms it, rather than assuming a
   * fixed number of bad logins does it.
   *
   * Two things make the naive loop unreliable: the API answers both "invalid
   * credentials" and "account is locked" with 400 and a plain-text body, so
   * the status says nothing; and the auth endpoint is rate limited, so
   * attempts fired back-to-back can be rejected without ever reaching the
   * failed-attempt counter. This polls the real state instead.
   */
  private async lockState(email: string): Promise<string> {
    const res = await this.authed((headers) =>
      this.request.get(`${API_URL}/users/all`, { headers }))
    if (!res.ok()) return `list:${res.status()}`
    const rows = await res.json() as Array<{ email: string; lockoutEnd: string | null }>
    const row = rows.find((r) => r.email === email)
    if (!row) return `absent(of ${rows.length})`
    if (!row.lockoutEnd) return 'unlocked'
    return new Date(row.lockoutEnd) > new Date() ? 'locked' : 'expired'
  }

  async lockAccount(email: string, maxAttempts = 15): Promise<void> {
    const seen: Array<number | string> = []

    for (let i = 0; i < maxAttempts; i++) {
      const res = await this.request.post(`${API_URL}/api/auth/login`, {
        data: { email, password: 'WrongPassword!99', rememberMe: false },
      })
      seen.push(`${res.status()}:${(await res.text()).slice(0, 40)}`)

      // The auth endpoint allows 30 requests per minute per IP and answers
      // 429 beyond that. A throttled attempt never reaches the failed-login
      // counter, so hammering simply never locks the account — which is why
      // the first version of this helper gave up after a dozen tries while
      // the slower UI-driven spec locked it every time. Wait the window out.
      if (res.status() === 429) {
        await new Promise((r) => setTimeout(r, 61_000))
        continue
      }

      const state = await this.lockState(email)
      if (state === 'locked') return
      seen.push(state as unknown as number)
    }

    throw new Error(
      `${email} did not lock after ${maxAttempts} failed logins (trace: ${seen.join(' ')})`,
    )
  }

  async teardown(): Promise<void> {
    for (const remove of this.cleanup) await remove()
    this.cleanup.length = 0
  }
}

/**
 * Signs a page in as any account by seeding its session cookie.
 *
 * Tokens are cached per email for the life of the process. The auth endpoint
 * allows 30 requests per minute per IP, and specs that drove the login form
 * once per test burned through that partway into a full run: the submit came
 * back throttled, the page stayed on /login, and the failure surfaced as a
 * navigation timeout with nothing wrong where it was reported.
 *
 * The login form itself is covered by auth.spec.ts. Everywhere else, signing
 * in is setup, not the thing under test.
 */
const tokenCache = new Map<string, string>()

/**
 * A token for these credentials, signed in for once per worker process.
 *
 * Every raw `request.post('/api/auth/login')` in a spec is a login the cache
 * cannot see, and the auth endpoint allows 30 per minute per IP for the whole
 * suite. Going over does not fail the request that went over — it fails some
 * later test that needed to sign in, and that reads as an application bug.
 * Use this instead, or `api.authHeaders()` where the admin token will do.
 */
export async function tokenFor(
  creds: { email: string; password: string },
): Promise<string> {
  const cached = tokenCache.get(creds.email)
  if (cached) return cached

  const ctx = await playwrightRequest.newContext()
  try {
    const res = await ctx.post(`${API_URL}/api/auth/login`, { data: creds })
    if (!res.ok()) throw new Error(`login for ${creds.email} failed: ${res.status()}`)
    const token = (await res.json()).token as string
    tokenCache.set(creds.email, token)
    return token
  } finally {
    await ctx.dispose()
  }
}

/** The same token, planted as the session cookie the app reads. */
export async function seedSession(
  page: Page,
  creds: { email: string; password: string },
): Promise<void> {
  const token = await tokenFor(creds)
  const origin = new URL(page.url() === 'about:blank' ? BASE_URL : page.url()).origin
  await page.context().addCookies([{ name: 'bs_token', value: token, url: origin }])
}

interface AppFixtures {
  /** API request context already carrying an admin bearer token. */
  api: Fixtures
  /** A page authenticated as admin, ready on /admin. */
  adminPage: Page
}

interface WorkerFixtures {
  /** One admin token per worker process, not per test. */
  sharedToken: string
}

export const test = base.extend<AppFixtures, WorkerFixtures>({
  // Every navigation to one of the app's pages waits for hydration before the
  // test can touch the page. See waitForHydration for the race this closes.
  // In the fixture rather than in each spec, so a spec written tomorrow gets
  // it without knowing it exists. Only goto: pwa.spec reloads offline, where
  // a page may legitimately never hydrate.
  page: async ({ page }, use) => {
    const goto = page.goto.bind(page)
    page.goto = async (url, options) => {
      // DOMContentLoaded, not load, unless a test asks otherwise: the
      // hydration wait below is what says the app is ready. `load` also waits
      // for third-party iframes. The Google Maps embed on the public pages
      // held it for over 30 s whenever Google was slow from this machine, and
      // /book/success timed out fully rendered. The suite tests this app, not
      // the network to Google.
      const response = await goto(url, { waitUntil: 'domcontentloaded', ...options })
      if (response?.headers()['content-type']?.includes('text/html')) {
        await waitForHydration(page)
      }
      return response
    }
    await use(page)
  },

  // The auth endpoint allows 30 requests per minute per IP. Signing in once
  // per test — twice, counting the UI form and the API call — pushed a full
  // run past that, and the throttled logins failed in ways that looked like
  // application bugs. One token per worker, reused.
  // Playwright requires the first argument to be a destructuring pattern,
  // even when nothing is taken from it; eslint objects to the empty one.
  // eslint-disable-next-line no-empty-pattern
  sharedToken: [async ({}, use, workerInfo) => {
    const ctx = await playwrightRequest.newContext({ baseURL: workerInfo.project.use.baseURL })
    const token = await adminToken(ctx)
    await use(token)
    await ctx.dispose()
  }, { scope: 'worker' }],

  api: async ({ request, sharedToken }, use) => {
    const fixtures = new Fixtures(request, sharedToken)
    await use(fixtures)
    await fixtures.teardown()
  },

  adminPage: async ({ page, sharedToken }, use) => {
    // Seed the session cookie rather than driving the login form: one less
    // round trip against the rate limiter per test, and several seconds
    // saved across the suite. The form itself is covered by auth.spec.ts,
    // which is where that behaviour belongs.
    const { origin } = new URL(page.url() === 'about:blank' ? BASE_URL : page.url())

    const seed = async (token: string) => {
      await page.context().addCookies([{ name: 'bs_token', value: token, url: origin }])
      await page.goto('/admin')
    }

    await seed(sharedToken)

    // The worker token can be revoked mid-run — auth.spec's logout test
    // rotates the admin's SecurityStamp — and the auth middleware then
    // bounces us to /login. Mint a fresh one rather than running the test
    // against a signed-out page.
    if (new URL(page.url()).pathname.endsWith('/login')) {
      const ctx = await playwrightRequest.newContext({ baseURL: origin })
      await seed(await adminToken(ctx))
      await ctx.dispose()
    }

    await use(page)
  },
})

export { expect }
