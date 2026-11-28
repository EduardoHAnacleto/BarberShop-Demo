// Sentry client-side configuration.
// Loaded automatically by @sentry/nuxt/module on the browser bundle.
//
// The DSN comes from runtimeConfig.public.sentry.dsn (NUXT_PUBLIC_SENTRY_DSN),
// NOT from import.meta.env. Vite only inlines env vars matching its envPrefix
// (`VITE_` by default), so the previous `import.meta.env.SENTRY_DSN` compiled
// to a literal `void 0` in the production bundle — Sentry was permanently
// disabled and no environment variable could ever switch it back on.
// The nested `sentry.dsn` shape is the one Sentry's own Nuxt docs prescribe.
import * as Sentry from '@sentry/nuxt'
import { useRuntimeConfig } from '#imports'

const dsn = useRuntimeConfig().public.sentry?.dsn as string | undefined

if (dsn) {
  Sentry.init({
    dsn,

    // Capture 100% of transactions in development; reduce in production as needed.
    tracesSampleRate: import.meta.env.DEV ? 1.0 : 0.2,

    // Replay 10% of sessions; 100% on error sessions. The rates stay here even
    // though the integration is added below — Sentry reads them from init.
    replaysSessionSampleRate: 0.1,
    replaysOnErrorSampleRate: 1.0,

    // No replayIntegration() here. See addReplayWhenIdle below.
  })

  addReplayWhenIdle()
}
else if (import.meta.env.DEV) {
  // Loud in development, silent in production: a missing DSN is a valid
  // configuration (Sentry off), but it should never be a silent surprise.
  console.warn('[sentry] NUXT_PUBLIC_SENTRY_DSN is empty — error reporting is disabled.')
}

/**
 * Add Session Replay once the page is idle, from a chunk of its own.
 *
 * Replay used to be instantiated inside init(), which made its recorder (rrweb)
 * part of the eagerly loaded bundle: about 168 KB on every page, 149 KB of it
 * unused on the landing page per Lighthouse — and downloaded whether or not a
 * DSN was set, because the import was unconditional even though init() is not.
 * With no DSN this function is never reached and the recorder is never fetched.
 *
 * This is the lazy-loading Sentry documents for exactly this. The trade-off it
 * also documents: Replay starts recording when it arrives, not at navigation,
 * so the first moments of a session — and an error thrown before the
 * recorder loads — come without a replay. Errors themselves are still reported
 * either way; only the recording is late.
 */
function addReplayWhenIdle(): void {
  const add = (): void => {
    import('@sentry/browser')
      .then(({ replayIntegration }) => {
        Sentry.addIntegration(replayIntegration())
      })
      .catch(() => {
        // Replay is best-effort. A failed chunk load must not take error
        // reporting down with it, and that is already initialised above.
      })
  }

  // After the page has painted and settled, but not indefinitely: the timeout
  // makes sure a page that never goes idle still starts recording.
  if (typeof window.requestIdleCallback === 'function') {
    window.requestIdleCallback(add, { timeout: 5_000 })
  }
  else {
    setTimeout(add, 2_000)
  }
}
