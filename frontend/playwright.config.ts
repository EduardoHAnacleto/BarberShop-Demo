// Playwright configuration for E2E tests.
// Assumes the Nuxt dev server is started separately (or via webServer below)
// and the BarberShop API is running at http://localhost:8080.
import { defineConfig, devices } from '@playwright/test'

export default defineConfig({
  testDir: './tests/e2e',
  timeout: 30_000,
  retries: 0,
  // CI also prints each test to the job log; the HTML report is uploaded as
  // an artifact when the job fails.
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'html',

  // Two, for two separate reasons, both of which bite as unrelated-looking
  // failures somewhere later in the run.
  //
  // 1. Shared rows. Several admin specs act on whatever the table happens to
  //    show — `.first()`, nth(0), a seeded customer by name — so two workers
  //    on the same page edit and delete each other's rows. At the machine
  //    default of 8 that cost 17 failures, none reproducible alone.
  //
  // 2. The auth budget. AuthController allows 30 requests per minute per IP,
  //    and the whole suite comes from one. What matters is the burst, not the
  //    total: every worker mints its own admin token at startup and then one
  //    per account it signs in as, and auth.spec's lockout case spends nine
  //    on purpose. At 4 workers the run finishes in ~2 minutes and packs that
  //    into the opening window — a worker whose token mint comes back 429
  //    takes every test in its file down at setup, which reads as the app
  //    being broken. At 2 the same work spreads over ~4 minutes.
  //
  // Neither is fixed by this number; it just keeps them out of the way. For
  // (1), specs should create and address their own rows — fixtures.ts already
  // returns the id of everything it makes and removes it on teardown. For
  // (2), every sign-in should go through `api.authHeaders()` or `tokenFor()`,
  // which cache per process; a raw request.post('/api/auth/login') in a spec
  // is a login nothing can see coming.
  workers: 2,

  use: {
    // Base URL for page.goto('/login') style navigation. Port 3001 because
    // 3000 is occupied by Grafana in this developer's local environment.
    baseURL: process.env.BASE_URL ?? 'http://localhost:3001',
    trace: 'on-first-retry',
    screenshot: 'only-on-failure',
  },

  // Playwright owns the server in CI, and reuses whatever is already running
  // locally.
  //
  // The command differs by environment on purpose. Locally `npm run dev` is
  // what a developer already has up, and reuseExistingServer finds it rather
  // than starting a second one on the same port. In CI reuseExistingServer is
  // false, so this command is what actually serves the tests — and it has to
  // be `preview`, which serves the build the job just produced. With
  // `npm run dev` there, CI would have ignored that build, started a dev
  // server, and tested something other than what it shipped.
  webServer: {
    command: process.env.CI ? 'npm run preview' : 'npm run dev',
    url: process.env.BASE_URL ?? 'http://localhost:3001',
    reuseExistingServer: !process.env.CI,
    timeout: 120_000,
  },

  projects: [
    { name: 'chromium',      use: { ...devices['Desktop Chrome'] } },
    { name: 'firefox',       use: { ...devices['Desktop Firefox'] } },
    { name: 'webkit',        use: { ...devices['Desktop Safari'] } },
    { name: 'mobile-chrome', use: { ...devices['Pixel 5'] } },
    { name: 'mobile-safari', use: { ...devices['iPhone 13'] } },
  ],
})
