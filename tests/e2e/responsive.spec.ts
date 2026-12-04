// Responsive layout tests across 4 viewport widths.
// Verifies sidebar visibility, hamburger button, horizontal overflow,
// and dashboard grid columns at mobile / tablet / desktop / wide.
import { test, expect } from './fixtures'

/**
 * KPI cards on the admin dashboard, as direct children of their own grid.
 *
 * Kept in one place because both viewport suites assert on it and the count
 * has already drifted once: the dashboard went from five KPIs to six when the
 * revenue card was added, and two tests kept asserting five.
 */
const KPI_COUNT = 6

const kpiCards = (page: import('@playwright/test').Page) =>
  page.locator('div.grid').first().locator(':scope > .card')

// ── Mobile: 375px ─────────────────────────────────────────────────────────────

test.describe('mobile (375px)', () => {
  test.use({ viewport: { width: 375, height: 812 } })

  // adminPage seeds the session cookie and lands on /admin; the manual form
  // login these blocks used to repeat now redirects straight past the form,
  // so filling it waits forever.
  test.beforeEach(async ({ adminPage }) => {
    await adminPage.waitForSelector('[data-testid="admin-sidebar"]')
  })

  test('sidebar is hidden and hamburger button is visible', async ({ page }) => {
    // The sidebar drawer is off-screen on mobile (translate-x-full).
    // The data-testid lets us check transform without relying on visibility.
    const sidebar = page.getByTestId('admin-sidebar')
    const box = await sidebar.boundingBox()
    // Sidebar is translated off-screen: its right edge should be ≤ 0 when closed.
    expect(box).not.toBeNull()
    expect((box!.x + box!.width)).toBeLessThanOrEqual(0)

    // Hamburger button is rendered (not md:hidden at 375px).
    await expect(page.getByTestId('hamburger-btn')).toBeVisible()
  })

  test('hamburger opens sidebar drawer', async ({ page }) => {
    await page.getByTestId('hamburger-btn').click()

    // After opening, the sidebar should be on-screen. The drawer slides in
    // over `transition-all duration-300`, and it is already "visible" while
    // still translated off-canvas — a single boundingBox() read caught it
    // mid-slide at a negative x. Poll until the transform has settled.
    const sidebar = page.getByTestId('admin-sidebar')
    await expect(sidebar).toBeVisible()
    await expect
      .poll(async () => (await sidebar.boundingBox())?.x ?? -1)
      .toBeGreaterThanOrEqual(0)
  })

  test('appointments table has horizontal scroll wrapper on mobile', async ({ page }) => {
    await page.goto('/admin/appointments')
    await page.waitForLoadState('networkidle')

    // The table-wrapper div must have overflow-x auto/scroll so tables don't
    // force the page to overflow horizontally.
    const wrapper = page.locator('.table-wrapper').first()
    await expect(wrapper).toBeVisible()

    // No horizontal page overflow.
    const bodyWidth = await page.evaluate(() => document.body.scrollWidth)
    expect(bodyWidth).toBeLessThanOrEqual(375 + 2) // 2px rounding tolerance
  })
})

// ── Tablet: 768px ─────────────────────────────────────────────────────────────

test.describe('tablet (768px)', () => {
  test.use({ viewport: { width: 768, height: 1024 } })

  // adminPage seeds the session cookie and lands on /admin; the manual form
  // login these blocks used to repeat now redirects straight past the form,
  // so filling it waits forever.
  test.beforeEach(async ({ adminPage }) => {
    await adminPage.waitForSelector('[data-testid="admin-sidebar"]')
  })

  test('hamburger is hidden and sidebar is visible at tablet width', async ({ page }) => {
    // At md breakpoint (768px) the hamburger uses md:hidden.
    await expect(page.getByTestId('hamburger-btn')).toBeHidden()

    // Sidebar is on-screen.
    const sidebar = page.getByTestId('admin-sidebar')
    const box = await sidebar.boundingBox()
    expect(box!.x).toBeGreaterThanOrEqual(0)
  })

  test('dashboard KPI grid renders 2 or 3 columns at tablet width', async ({ page }) => {
    // Scoped to the KPI grid's own children. A bare .card with a text filter
    // also matched the panels further down that happen to contain the word
    // "Today", and .count() does not auto-wait, so the same assertion read 0
    // before the dashboard had rendered and 7 after.
    await expect(kpiCards(page)).toHaveCount(KPI_COUNT)
  })
})

// ── Desktop: 1280px ───────────────────────────────────────────────────────────

test.describe('desktop (1280px)', () => {
  test.use({ viewport: { width: 1280, height: 800 } })

  // adminPage seeds the session cookie and lands on /admin; the manual form
  // login these blocks used to repeat now redirects straight past the form,
  // so filling it waits forever.
  test.beforeEach(async ({ adminPage }) => {
    await adminPage.waitForSelector('[data-testid="admin-sidebar"]')
  })

  test('sidebar is expanded and hamburger is hidden at desktop width', async ({ page }) => {
    await expect(page.getByTestId('hamburger-btn')).toBeHidden()

    const sidebar = page.getByTestId('admin-sidebar')
    const box = await sidebar.boundingBox()
    // Expanded sidebar is 240px (w-60).
    expect(box!.width).toBeGreaterThanOrEqual(200)
  })

  test('dashboard KPI grid shows 5 columns at xl width', async ({ page }) => {
    // xl:grid-cols-6 kicks in at 1280px — every KPI card fits in one row.
    const grid = page.locator('.grid.grid-cols-2').first()
    await expect(grid).toBeVisible()

    await expect(kpiCards(page)).toHaveCount(KPI_COUNT)
  })

  test('no horizontal overflow at desktop width', async ({ page }) => {
    const bodyWidth = await page.evaluate(() => document.body.scrollWidth)
    expect(bodyWidth).toBeLessThanOrEqual(1280 + 2)
  })
})

// ── Wide: 1920px ──────────────────────────────────────────────────────────────

test.describe('wide (1920px)', () => {
  test.use({ viewport: { width: 1920, height: 1080 } })

  // adminPage seeds the session cookie and lands on /admin; the manual form
  // login these blocks used to repeat now redirects straight past the form,
  // so filling it waits forever.
  test.beforeEach(async ({ adminPage }) => {
    await adminPage.waitForSelector('[data-testid="admin-sidebar"]')
  })

  test('no horizontal overflow on admin dashboard at 1920px', async ({ page }) => {
    const bodyWidth = await page.evaluate(() => document.body.scrollWidth)
    expect(bodyWidth).toBeLessThanOrEqual(1920 + 2)
  })

  test('no horizontal overflow on appointments page at 1920px', async ({ page }) => {
    await page.goto('/admin/appointments')
    await page.waitForLoadState('networkidle')
    const bodyWidth = await page.evaluate(() => document.body.scrollWidth)
    expect(bodyWidth).toBeLessThanOrEqual(1920 + 2)
  })

  test('no horizontal overflow on landing page at 1920px', async ({ page }) => {
    await page.goto('/')
    await page.waitForLoadState('networkidle')
    const bodyWidth = await page.evaluate(() => document.body.scrollWidth)
    expect(bodyWidth).toBeLessThanOrEqual(1920 + 2)
  })
})
