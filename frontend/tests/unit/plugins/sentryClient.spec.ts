// Unit tests for plugins/sentry.client.ts — that the Sentry SDK stays off the
// page's critical path without losing what it reports.
//
// The SDK used to be in the entry chunk: @sentry/nuxt/module's client plugin
// imported it statically, so about 140 KB were downloaded and run before any
// page could hydrate. Now it is fetched after load, when the page is idle.
// These cases pin both halves of that trade:
//
//   * nothing is fetched without a DSN, and nothing before the page is idle;
//   * errors raised before the SDK arrives are still reported once it does,
//     and later ones are reported directly, each exactly once.
//
// The first half is the one that regresses silently. Importing the SDK
// statically again changes nothing anyone would notice, and costs every
// visitor the download again.
import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest'
import { mockNuxtImport } from '@nuxt/test-utils/runtime'
// Nuxt's createError, not h3's: only Nuxt's marks an error as a NuxtError,
// and that mark is what app:error's 3xx/4xx rule reads.
import { createError } from '#imports'

const runtime = vi.hoisted(() => ({ dsn: '' as string }))
mockNuxtImport('useRuntimeConfig', () => () => ({ public: { sentry: { dsn: runtime.dsn } } }))


const sdk = vi.hoisted(() => ({
  loaded: false,
  init: vi.fn(),
  browserTracingIntegration: vi.fn((options: unknown) => ({ name: 'BrowserTracing', options })),
  vueIntegration: vi.fn((options: unknown) => ({ name: 'Vue', options })),
  captureException: vi.fn(),
  addIntegration: vi.fn(),
  replayIntegration: vi.fn(() => ({ name: 'Replay' })),
}))
vi.mock('@sentry/nuxt', () => {
  sdk.loaded = true
  return { init: sdk.init }
})
vi.mock('@sentry/vue', () => {
  sdk.loaded = true
  return {
    browserTracingIntegration: sdk.browserTracingIntegration,
    vueIntegration: sdk.vueIntegration,
    replayIntegration: sdk.replayIntegration,
    captureException: sdk.captureException,
    addIntegration: sdk.addIntegration,
  }
})

type Hook = (...args: unknown[]) => void

/** A stand-in for the NuxtApp the plugin sees: just hooks and the Vue app. */
function fakeNuxtApp() {
  const hooks: Record<string, Hook> = {}
  return {
    hooks,
    vueApp: { name: 'the vue app' },
    $router: { name: 'the router' },
    hook: (name: string, fn: Hook) => { hooks[name] = fn },
  }
}

/** Load the plugin fresh and run its setup, as Nuxt would on page start. */
async function startPlugin(app = fakeNuxtApp()) {
  vi.resetModules()
  const { default: plugin, MAX_QUEUED_ERRORS } = await import('~/plugins/sentry.client')
  await (plugin as unknown as (app: unknown) => unknown)(app)
  return { app, MAX_QUEUED_ERRORS }
}

/** Run what was scheduled for idle time, and let the SDK's imports settle. */
async function runIdle(idle: ReturnType<typeof vi.fn>): Promise<void> {
  const [callback] = idle.mock.calls.at(-1) ?? []
  await callback?.()
  await vi.dynamicImportSettled()
}

function throwOnWindow(error: Error): void {
  window.dispatchEvent(new ErrorEvent('error', { error, message: error.message }))
}

function rejectOnWindow(reason: unknown): void {
  window.dispatchEvent(Object.assign(new Event('unhandledrejection'), { reason }))
}

const DSN = 'https://key@o0.ingest.sentry.io/0'

function resetSdk(): void {
  for (const value of Object.values(sdk)) {
    if (typeof value === 'function') value.mockClear()
  }
  sdk.loaded = false
}

describe('plugins/sentry.client — off the critical path', () => {
  let idle: ReturnType<typeof vi.fn>

  beforeEach(() => {
    resetSdk()
    idle = vi.fn()
    vi.stubGlobal('requestIdleCallback', idle)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.useRealTimers()
  })

  it('does nothing at all when no DSN is configured', async () => {
    runtime.dsn = ''
    const { app } = await startPlugin()

    expect(Object.keys(app.hooks)).toHaveLength(0)
    expect(idle).not.toHaveBeenCalled()
    expect(sdk.loaded).toBe(false)
  })

  it('fetches nothing before the page is idle', async () => {
    runtime.dsn = DSN
    await startPlugin()

    // Scheduled, with a timeout so a page that never idles still reports.
    expect(idle).toHaveBeenCalledTimes(1)
    expect(idle.mock.calls[0]![1]).toEqual({ timeout: 5_000 })
    expect(sdk.loaded).toBe(false)
    expect(sdk.init).not.toHaveBeenCalled()
  })

  it('waits for the load event while the page is still loading', async () => {
    runtime.dsn = DSN
    // An own property over the prototype's getter, deleted afterwards. Not
    // vi.spyOn: restoring a spy on happy-dom's readyState left a getter that
    // called itself, and every later test that read it overflowed the stack.
    Object.defineProperty(document, 'readyState', { configurable: true, get: () => 'loading' })
    try {
      await startPlugin()
      expect(idle).not.toHaveBeenCalled()

      window.dispatchEvent(new Event('load'))
      expect(idle).toHaveBeenCalledTimes(1)
    }
    finally {
      delete (document as { readyState?: unknown }).readyState
    }
  })

  it('starts the SDK at idle, with routing spans, the Vue app and Replay', async () => {
    runtime.dsn = DSN
    const { app } = await startPlugin()
    await runIdle(idle)

    expect(sdk.init).toHaveBeenCalledTimes(1)
    const options = sdk.init.mock.calls[0]![0]
    expect(options.dsn).toBe(DSN)
    expect(options.replaysSessionSampleRate).toBe(0.1)
    expect(options.replaysOnErrorSampleRate).toBe(1.0)

    expect(sdk.browserTracingIntegration).toHaveBeenCalledWith({ router: app.$router, routeLabel: 'path' })
    // attachErrorHandler stays off: the hooks report Vue errors, and the
    // integration's own handler would send each one a second time.
    expect(sdk.vueIntegration).toHaveBeenCalledWith({ app: app.vueApp, attachErrorHandler: false })

    expect(sdk.addIntegration).toHaveBeenCalledWith({ name: 'Replay' })
  })

  it('falls back to a timer where requestIdleCallback does not exist', async () => {
    // Safari did not ship it for a long time.
    vi.stubGlobal('requestIdleCallback', undefined)
    vi.useFakeTimers()
    runtime.dsn = DSN
    await startPlugin()
    expect(sdk.init).not.toHaveBeenCalled()

    await vi.advanceTimersByTimeAsync(2_000)
    await vi.dynamicImportSettled()

    expect(sdk.init).toHaveBeenCalledTimes(1)
  })
})

describe('plugins/sentry.client — nothing reported is lost', () => {
  let idle: ReturnType<typeof vi.fn>

  beforeEach(() => {
    resetSdk()
    idle = vi.fn()
    vi.stubGlobal('requestIdleCallback', idle)
    runtime.dsn = DSN
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('reports errors raised before the SDK arrived, once it does', async () => {
    const { app } = await startPlugin()

    const vueError = new Error('in a component')
    const appError = new Error('in the app')
    const windowError = new Error('outside Vue')
    const rejection = new Error('unhandled rejection')
    app.hooks['vue:error']!(vueError, {}, 'setup function')
    app.hooks['app:error']!(appError)
    throwOnWindow(windowError)
    rejectOnWindow(rejection)

    // Held: not lost, and not sent yet.
    expect(sdk.captureException).not.toHaveBeenCalled()

    await runIdle(idle)

    const sent = sdk.captureException.mock.calls.map(([error, hint]) => [error, hint.mechanism.type])
    expect(sent).toEqual([
      [vueError, 'auto.function.nuxt.vue-error'],
      [appError, 'auto.function.nuxt.app-error'],
      [windowError, 'auto.browser.global_handlers.onerror'],
      [rejection, 'auto.browser.global_handlers.onunhandledrejection'],
    ])
    // The Vue hook's info travels with it, as in @sentry/nuxt's own reporter.
    expect(sdk.captureException.mock.calls[0]![1].captureContext.contexts.nuxt.info).toBe('setup function')
  })

  it('reports later errors straight away', async () => {
    const { app } = await startPlugin()
    await runIdle(idle)

    const error = new Error('after load')
    app.hooks['vue:error']!(error, {}, 'render function')

    expect(sdk.captureException).toHaveBeenCalledTimes(1)
    expect(sdk.captureException.mock.calls[0]![0]).toBe(error)
  })

  it('leaves errors outside Vue to the SDK once it is up, so none is sent twice', async () => {
    await startPlugin()
    await runIdle(idle)

    // The SDK's own global handlers own these now (mocked away here). The
    // plugin's listeners must be gone, or each error would go out twice.
    throwOnWindow(new Error('after load, outside Vue'))
    rejectOnWindow(new Error('after load, rejected'))

    expect(sdk.captureException).not.toHaveBeenCalled()
  })

  it('does not report redirects and client errors, as @sentry/nuxt does not', async () => {
    const { app } = await startPlugin()
    await runIdle(idle)

    app.hooks['app:error']!(createError({ statusCode: 404, statusMessage: 'Not Found' }))
    app.hooks['app:error']!(createError({ statusCode: 302 }))
    expect(sdk.captureException).not.toHaveBeenCalled()

    app.hooks['app:error']!(createError({ statusCode: 500 }))
    expect(sdk.captureException).toHaveBeenCalledTimes(1)
  })

  it('holds a bounded number of early errors, the first ones', async () => {
    const { app, MAX_QUEUED_ERRORS } = await startPlugin()

    for (let i = 0; i < MAX_QUEUED_ERRORS + 25; i++) {
      app.hooks['vue:error']!(new Error(`early ${i}`), {}, 'loop')
    }
    await runIdle(idle)

    expect(sdk.captureException).toHaveBeenCalledTimes(MAX_QUEUED_ERRORS)
    // The first ones are the ones that say what went wrong.
    expect(sdk.captureException.mock.calls[0]![0].message).toBe('early 0')
  })

  it('keeps a failure to start the SDK from becoming an error of its own', async () => {
    sdk.init.mockImplementationOnce(() => { throw new Error('SDK failed to start') })
    await startPlugin()

    await expect(runIdle(idle)).resolves.toBeUndefined()
  })
})
