// Error reporting and performance monitoring (Sentry), loaded after the page.
//
// This replaces sentry.client.config.ts. While that file existed,
// @sentry/nuxt/module injected two client plugins of its own, and the second
// imported @sentry/core and @sentry/vue statically. The whole SDK, about 140 KB
// and close to a third of the entry chunk, was downloaded and run before any
// page could hydrate, although nothing in it is needed to paint or respond.
// The module stays registered for its build-time work (source maps). With no
// client config file to find, it adds nothing to the browser bundle.
//
// Here the SDK is fetched only when a DSN is configured, and only once the
// page has loaded and gone idle. That leaves a window before it arrives, and
// errors raised in it are not lost: they are queued and reported as soon as
// the SDK is up. Tracing loses nothing either. The pageload span is dated
// from the navigation's time origin, not from init, and web vitals are read
// from buffered performance entries.
//
// What this does in place of the module's plugins, so nothing it reported is
// dropped: routing spans named by path, Vue error and app error hooks (with
// 3xx/4xx Nuxt errors skipped, as there), and Replay.
import type { Router } from 'vue-router'
import { defineNuxtPlugin, useRuntimeConfig, isNuxtError } from '#imports'

/**
 * How many early errors are kept for the SDK. A page throwing in a loop before
 * it loads must not grow the queue without bound; the first ones are the ones
 * that say what went wrong.
 */
export const MAX_QUEUED_ERRORS = 30

type Source = 'vue' | 'app' | 'onerror' | 'onunhandledrejection'

interface Report { error: unknown, source: Source, info?: string }

/** The mechanism each source is reported under — the SDK's own names for them. */
const MECHANISM: Record<Source, string> = {
  vue: 'auto.function.nuxt.vue-error',
  app: 'auto.function.nuxt.app-error',
  onerror: 'auto.browser.global_handlers.onerror',
  onunhandledrejection: 'auto.browser.global_handlers.onunhandledrejection',
}

/** Run `task` once the page has loaded and the main thread is idle. */
function afterLoadAndIdle(task: () => void): void {
  const whenIdle = (): void => {
    // The timeout makes sure a page that never goes idle still loads it.
    if (typeof window.requestIdleCallback === 'function') {
      window.requestIdleCallback(task, { timeout: 5_000 })
    }
    else {
      setTimeout(task, 2_000)
    }
  }
  if (document.readyState === 'complete') whenIdle()
  else window.addEventListener('load', whenIdle, { once: true })
}

export default defineNuxtPlugin({
  name: 'sentry-lazy',
  // Ahead of the `pre` plugins (-20), so its hooks and listeners are in place
  // as early as they can be. The router plugin is one of those, and it waits
  // for the first navigation, middleware and async components included, before
  // any plugin after it runs. Placed after it, this was set up after the load
  // event on some loads, and an error raised in between found nobody
  // listening. After revive-payload (-30), which restores the payload. The
  // setup is synchronous and does no work of its own.
  order: -25,
  setup(nuxtApp) {
    // The DSN comes from runtimeConfig (NUXT_PUBLIC_SENTRY_DSN), never from
    // import.meta.env: Vite inlines only VITE_-prefixed variables, so a bare
    // SENTRY_DSN compiled to `void 0` and switched Sentry off for good.
    const dsn = useRuntimeConfig().public.sentry?.dsn as string | undefined
    if (!dsn) {
      // Loud in development, silent in production: no DSN is a valid
      // configuration (Sentry off), but it should never be a silent surprise.
      if (import.meta.dev) {
        console.warn('[sentry] NUXT_PUBLIC_SENTRY_DSN is empty — error reporting is disabled.')
      }
      return
    }

    // Until the SDK is up, reports wait here. Then `report` is swapped for
    // one that sends, and the queue is sent first.
    const queue: Report[] = []
    let report = (item: Report): void => {
      if (queue.length < MAX_QUEUED_ERRORS) queue.push(item)
    }

    nuxtApp.hook('vue:error', (error, _instance, info) => report({ error, source: 'vue', info }))
    nuxtApp.hook('app:error', (error) => {
      // Redirects and client errors (a 404) are not faults of the app.
      if (isNuxtError(error) && error.statusCode >= 300 && error.statusCode < 500) return
      report({ error, source: 'app' })
    })

    // Errors outside Vue. Once the SDK is up, its own global handlers take
    // these over and the listeners are removed, so nothing is sent twice.
    const onError = (event: ErrorEvent): void =>
      report({ error: event.error ?? event.message, source: 'onerror' })
    const onRejection = (event: PromiseRejectionEvent): void =>
      report({ error: event.reason, source: 'onunhandledrejection' })
    window.addEventListener('error', onError)
    window.addEventListener('unhandledrejection', onRejection)

    afterLoadAndIdle(async () => {
      try {
        // Destructured, so the bundler keeps only what is used. `init` comes
        // from the Nuxt SDK, which tags events as Nuxt; the integrations come
        // from @sentry/vue, since @sentry/nuxt's own vueIntegration only
        // records options for the module's plugin, which no longer runs.
        const [
          { init },
          { browserTracingIntegration, vueIntegration, replayIntegration, captureException, addIntegration },
        ] = await Promise.all([import('@sentry/nuxt'), import('@sentry/vue')])

        init({
          dsn,
          // Every transaction in development; a fifth in production.
          tracesSampleRate: import.meta.dev ? 1.0 : 0.2,
          // Replay 10% of sessions, and every session with an error. The rates
          // live in init even though Replay is added further down.
          replaysSessionSampleRate: 0.1,
          replaysOnErrorSampleRate: 1.0,
          integrations: [
            // Read now, not at setup: this plugin runs before the router
            // plugin has provided it.
            browserTracingIntegration({ router: nuxtApp.$router as Router, routeLabel: 'path' }),
            // Errors arrive through the hooks above, as the module's plugin
            // had it. The integration's own handler would report them twice.
            vueIntegration({ app: nuxtApp.vueApp, attachErrorHandler: false }),
          ],
        })

        window.removeEventListener('error', onError)
        window.removeEventListener('unhandledrejection', onRejection)

        report = ({ error, source, info }) => {
          captureException(error, {
            captureContext: { contexts: { nuxt: { info } } },
            mechanism: { handled: false, type: MECHANISM[source] },
          })
        }
        for (const item of queue.splice(0)) report(item)

        // Replay last: its recorder is the least urgent part. It used to be
        // fetched on its own as well, when the rest of the SDK was in the
        // entry chunk. With the whole SDK arriving after load there is no
        // critical path left to keep it off, and a separate import would make
        // the SDK's shared chunk a dynamic entry of the app, which Nuxt then
        // prefetches during page load (see `build:manifest` in nuxt.config).
        addIntegration(replayIntegration())
      }
      catch {
        // Reporting is best-effort. A failed chunk load must not become an
        // error of its own; the page works the same without it.
      }
    })
  },
})
