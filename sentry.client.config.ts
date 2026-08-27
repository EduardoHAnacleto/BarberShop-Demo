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

    // Replay 10% of sessions; 100% on error sessions.
    replaysSessionSampleRate: 0.1,
    replaysOnErrorSampleRate: 1.0,

    integrations: [
      Sentry.replayIntegration(),
    ],
  })
}
else if (import.meta.env.DEV) {
  // Loud in development, silent in production: a missing DSN is a valid
  // configuration (Sentry off), but it should never be a silent surprise.
  console.warn('[sentry] NUXT_PUBLIC_SENTRY_DSN is empty — error reporting is disabled.')
}
