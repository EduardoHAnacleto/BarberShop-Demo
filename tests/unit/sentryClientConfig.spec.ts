// Unit tests for sentry.client.config.ts — that Session Replay stays off the
// critical path.
//
// Replay used to be instantiated inside Sentry.init(), which put its recorder
// (rrweb, about 128 KB) in the eagerly loaded bundle on every page — whether or
// not a DSN was configured, because the import was unconditional even though
// init() is not. These cases pin the two properties that fix bought:
//
//   * with no DSN, the recorder is never fetched at all;
//   * with a DSN, init() does not instantiate Replay, and Replay is added once
//     the page is idle, from its own lazily loaded chunk.
//
// The first is the one that regresses silently: putting replayIntegration()
// back into init() changes no behaviour anyone would notice, and costs every
// visitor the recorder again.
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'

const runtime = vi.hoisted(() => ({ dsn: '' as string }))
mockNuxtImport('useRuntimeConfig', () => () => ({ public: { sentry: { dsn: runtime.dsn } } }))

const nuxt = vi.hoisted(() => ({
  init: vi.fn(),
  addIntegration: vi.fn(),
  // Present so that reintroducing `integrations: [Sentry.replayIntegration()]`
  // fails on the assertion that names the problem, not on a TypeError.
  replayIntegration: vi.fn(() => ({ name: 'Replay (eager)' })),
}))
vi.mock('@sentry/nuxt', () => nuxt)

const browser = vi.hoisted(() => ({
  loaded: false,
  replayIntegration: vi.fn(() => ({ name: 'Replay' })),
}))
vi.mock('@sentry/browser', () => {
  browser.loaded = true
  return { replayIntegration: browser.replayIntegration }
})

/** Load the config fresh: it does its work at import time. */
async function loadConfig(): Promise<void> {
  vi.resetModules()
  await import('~/sentry.client.config')
}

/** Run whatever was scheduled for idle time, then let the dynamic import settle. */
async function runIdle(idle: ReturnType<typeof vi.fn>): Promise<void> {
  const [callback] = idle.mock.calls[0] ?? []
  callback?.()
  await vi.dynamicImportSettled()
}

describe('sentry.client.config — Session Replay', () => {
  let idle: ReturnType<typeof vi.fn>

  beforeEach(() => {
    nuxt.init.mockClear()
    nuxt.addIntegration.mockClear()
    browser.replayIntegration.mockClear()
    browser.loaded = false
    idle = vi.fn()
    vi.stubGlobal('requestIdleCallback', idle)
  })

  it('does not start Sentry, or fetch the recorder, when no DSN is configured', async () => {
    runtime.dsn = ''
    await loadConfig()

    expect(nuxt.init).not.toHaveBeenCalled()
    expect(idle).not.toHaveBeenCalled()
    expect(browser.loaded).toBe(false)
  })

  it('initialises without Replay, so the recorder is not in the eager bundle', async () => {
    runtime.dsn = 'https://key@o0.ingest.sentry.io/0'
    await loadConfig()

    expect(nuxt.init).toHaveBeenCalledTimes(1)
    const options = nuxt.init.mock.calls[0]![0]
    // The sample rates stay in init — Sentry reads them from there even though
    // the integration arrives later.
    expect(options.replaysSessionSampleRate).toBe(0.1)
    expect(options.replaysOnErrorSampleRate).toBe(1.0)
    // And nothing instantiated eagerly. A replayIntegration() here would pull
    // the recorder back into the bundle every page loads.
    expect(options.integrations ?? []).toHaveLength(0)
    expect(browser.loaded).toBe(false)
  })

  it('adds Replay once the page is idle', async () => {
    runtime.dsn = 'https://key@o0.ingest.sentry.io/0'
    await loadConfig()

    // Scheduled, with a timeout so a page that never idles still records.
    expect(idle).toHaveBeenCalledTimes(1)
    expect(idle.mock.calls[0]![1]).toEqual({ timeout: 5_000 })
    expect(nuxt.addIntegration).not.toHaveBeenCalled()

    await runIdle(idle)

    expect(browser.replayIntegration).toHaveBeenCalledTimes(1)
    expect(nuxt.addIntegration).toHaveBeenCalledWith({ name: 'Replay' })
  })

  it('falls back to a timer where requestIdleCallback does not exist', async () => {
    // Safari did not ship it for a long time.
    vi.stubGlobal('requestIdleCallback', undefined)
    vi.useFakeTimers()
    try {
      runtime.dsn = 'https://key@o0.ingest.sentry.io/0'
      await loadConfig()
      expect(nuxt.addIntegration).not.toHaveBeenCalled()

      await vi.advanceTimersByTimeAsync(2_000)
      await vi.dynamicImportSettled()

      expect(nuxt.addIntegration).toHaveBeenCalledWith({ name: 'Replay' })
    }
    finally {
      vi.useRealTimers()
    }
  })
})
