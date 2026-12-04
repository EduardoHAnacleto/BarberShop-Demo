// Unit tests for utils/chartSetup.ts — that each dashboard chart registers the
// Chart.js pieces it draws with, by itself.
//
// Registration used to live in a global client plugin. A plugin runs on every
// page, so its import put Chart.js in the entry chunk every visitor downloads,
// even though the admin dashboard already loaded the charts as async
// components to keep it out. Now each chart component imports chartSetup, and
// Chart.js arrives with the charts.
//
// These cases pin what that move must not lose. A chart whose pieces are not
// registered fails only when it renders, in the browser — "\"category\" is not
// a registered scale" — and never at build or type-check time. Each chart is
// checked on its own because either one can be the first, or the only, chart
// a session renders.
import { describe, it, expect, vi, afterEach } from 'vitest'
import {
  Chart,
  CategoryScale,
  LinearScale,
  BarElement,
  ArcElement,
  PointElement,
  LineElement,
  Filler,
  Title,
  Tooltip,
  Legend,
} from 'chart.js'

const PIECES = [
  CategoryScale, LinearScale, BarElement, ArcElement, PointElement,
  LineElement, Filler, Title, Tooltip, Legend,
]

/** Throws, with Chart.js's own message, when something is not registered. */
function lookUpEverything(): void {
  Chart.registry.getScale('category')
  Chart.registry.getScale('linear')
  Chart.registry.getElement('bar')
  Chart.registry.getElement('arc')
  Chart.registry.getElement('point')
  Chart.registry.getElement('line')
  Chart.registry.getPlugin('filler')
  Chart.registry.getPlugin('title')
  Chart.registry.getPlugin('tooltip')
  Chart.registry.getPlugin('legend')
}

describe('chartSetup — each chart registers its own Chart.js pieces', () => {
  afterEach(() => {
    // The registry is global. Empty it so that one case passing cannot be
    // what makes the next one pass.
    Chart.unregister(...PIECES)
  })

  it.each([
    ['AppointmentsByDayChart', () => import('~/components/dashboard/AppointmentsByDayChart.vue')],
    ['ServiceDistributionChart', () => import('~/components/dashboard/ServiceDistributionChart.vue')],
  ])('%s', async (_name, loadChart) => {
    // Starts from nothing registered, or the assertion below proves nothing.
    expect(() => Chart.registry.getScale('category')).toThrow(/not a registered scale/)

    // Fresh modules, so chartSetup runs again for this chart rather than
    // being served from the cache of the previous case.
    vi.resetModules()
    await loadChart()

    expect(lookUpEverything).not.toThrow()
  })
})
