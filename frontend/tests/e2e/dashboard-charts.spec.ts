// The admin dashboard's two charts draw.
//
// Each chart registers the Chart.js scales, elements and plugins it uses
// itself (utils/chartSetup.ts), because registering them from a global plugin
// put Chart.js in every visitor's entry chunk. The unit tests pin that each
// chart module does the registering. This pins that it is enough: what a
// missing piece costs is an exception in the browser when the chart mounts —
// "\"category\" is not a registered scale" — and an empty card, with nothing
// at build time, in the types or on the server to notice it first.
import { test, expect } from './fixtures'
import type { Locator } from '@playwright/test'

/**
 * A Monday in this spec's own stretch of the calendar, clear of the stretches
 * sprint070726.spec (400-900 days out) and booking-rules.spec (1000-4000) book
 * into, so the one appointment made here never lands on a taken slot.
 */
const CHART_MONDAY = (() => {
  const d = new Date()
  d.setDate(d.getDate() + 4100 + Math.floor(Math.random() * 800))
  while (d.getDay() !== 1) d.setDate(d.getDate() + 1)
  const pad = (n: number) => String(n).padStart(2, '0')
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
})()

/** Whether anything at all has been painted on a canvas. */
function painted(canvas: Locator): Promise<boolean> {
  return canvas.evaluate((c: HTMLCanvasElement) => {
    const ctx = c.getContext('2d')
    if (!ctx || c.width === 0 || c.height === 0) return false
    const { data } = ctx.getImageData(0, 0, c.width, c.height)
    for (let alpha = 3; alpha < data.length; alpha += 4) {
      if (data[alpha] !== 0) return true
    }
    return false
  })
}

test('the admin dashboard draws both of its charts', async ({ adminPage, api }) => {
  // The doughnut shows "No appointments yet" instead of a canvas when there
  // is nothing to count. One appointment of this test's own makes sure there
  // is, whatever the database holds; the fixture deletes it afterwards.
  await api.appointment(`${CHART_MONDAY}T10:00:00`)

  const errors: string[] = []
  adminPage.on('pageerror', (e) => errors.push(e.message))
  adminPage.on('console', (m) => { if (m.type() === 'error') errors.push(m.text()) })

  await adminPage.goto('/admin')

  for (const heading of ['Appointments — last 7 days', 'Services distribution']) {
    const card = adminPage.locator('.card').filter({
      has: adminPage.getByRole('heading', { name: heading }),
    })
    const canvas = card.locator('canvas')

    await expect(canvas, `${heading}: no canvas`).toBeVisible({ timeout: 15_000 })
    // Polled: Chart.js animates in, so the first frames can still be blank.
    await expect.poll(() => painted(canvas), {
      message: `${heading}: the canvas is there but nothing was drawn on it`,
      timeout: 10_000,
    }).toBe(true)
  }

  // Named on failure, so a red run says which piece went missing.
  expect(errors.filter((e) => /is not a registered/.test(e))).toEqual([])
})
