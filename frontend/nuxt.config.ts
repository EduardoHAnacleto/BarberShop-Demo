// Nuxt configuration for the BarberShop frontend.
// Locks the runtime to TypeScript strict mode, registers every module the
// sprints rely on, exposes typed runtime config, declares the dark-theme color
// mode defaults, and wires the global stylesheet plus Google Fonts/GSI script.
// See .claude/barbershop-frontend-sprints.md S1.1 for the full spec.

// ── Portfolio demo build ────────────────────────────────────────────────────
// NUXT_PUBLIC_DEMO_MODE=true (set by `npm run generate:demo`) produces the
// static SPA embedded in PortfolioHub and hosted on Cloudflare: SSR off, no
// Google sign-in, no service worker, no Sentry unless a DSN is provided, and
// a banner with the demo logins. Every other build is unchanged.
const isDemo = process.env.NUXT_PUBLIC_DEMO_MODE === 'true'
const sentryEnabled = !isDemo || !!process.env.SENTRY_DSN

export default defineNuxtConfig({
  // Build/compat date pinned to keep Nitro/Nuxt feature flags deterministic.
  compatibilityDate: '2025-04-01',

  // SSR enabled globally (sprint070726 §4.8) for the public marketing/booking
  // surface — faster first paint, real content for crawlers. The
  // authenticated, personalized areas (admin/worker/client portals) opt back
  // out below: no SEO value, heaviest Pinia/SignalR usage, and the least
  // benefit from paying SSR's extra complexity. routeRules only supports
  // disabling SSR under a true global default, not the reverse, so this is
  // the "opt out the few" shape rather than "opt in the few".
  // The demo is a static SPA (`nuxt generate`): there is no Node server on
  // Cloudflare, and the hub iframe gains nothing from server rendering.
  ssr: !isDemo,
  // The i18n module registers a locale-prefixed variant of every route, and
  // Nitro route rules don't see through that prefix — without the prefixed
  // twins below, /pt-BR/admin etc. would silently SSR the very portals these
  // rules exclude. Both locale prefixes are listed because DEFAULT_LOCALE is
  // a per-instance build arg: whichever locale is NOT the default gets the
  // prefix (prefix_except_default).
  routeRules: {
    '/admin/**': { ssr: false },
    '/worker/**': { ssr: false },
    '/my/**': { ssr: false },
    '/pt-BR/admin/**': { ssr: false },
    '/pt-BR/worker/**': { ssr: false },
    '/pt-BR/my/**': { ssr: false },
    '/en/admin/**': { ssr: false },
    '/en/worker/**': { ssr: false },
    '/en/my/**': { ssr: false },
  },

  // Port 3000 is occupied by Grafana in the local dev environment.
  devServer: { port: 3001 },

  // First-party modules required by Sprint 1 onward.
  modules: [
    '@nuxtjs/tailwindcss',
    // After Tailwind: it resolves fonts from the CSS Tailwind generates, and a
    // family it never sees there is silently left to the system font.
    '@nuxt/fonts',
    '@pinia/nuxt',
    '@vueuse/nuxt',
    '@nuxtjs/color-mode',
    '@vite-pwa/nuxt',
    '@nuxt/eslint',
    // Left out of demo builds without a DSN — nothing to report to, and it
    // keeps the replay integration out of the bundle.
    ...(sentryEnabled ? ['@sentry/nuxt/module'] : []),
    '@nuxtjs/i18n',
  ],

  // ── i18n (sprint070726 §4.6) ─────────────────────────────────────────────
  // English (default, unprefixed) + Portuguese (Brazil). Scoped to the
  // public-facing surface a bilingual customer actually sees — the
  // authenticated admin/worker/client portals are internal tooling with no
  // customer-facing audience (same boundary already used for the SSR
  // routeRules above) and stay English-only for now.
  // defaultLocale is a build-time decision (route generation depends on it),
  // so a per-client instance sets the DEFAULT_LOCALE build arg — the frontend
  // image is built per deployment (compose `build:`), unlike the shared API
  // image. The portfolio demo keeps 'en'.
  i18n: {
    strategy: 'prefix_except_default',
    defaultLocale: (process.env.DEFAULT_LOCALE as 'en' | 'pt-BR') || 'en',
    locales: [
      { code: 'en', language: 'en', name: 'English', file: 'en.json' },
      { code: 'pt-BR', language: 'pt-BR', name: 'Português (Brasil)', file: 'pt-BR.json' },
    ],
    // The Portfolio demo always opens in English, whatever the visitor's
    // browser prefers: it is a New Zealand shop shown to recruiters, and
    // detection redirected a Portuguese-speaking browser to /pt-BR. The
    // language switch still offers PT. Regular builds keep detection.
    ...(isDemo ? { detectBrowserLanguage: false as const } : {}),
  },

  // Dark/light toggle (sprint070726 §4.5). No class suffix so the module
  // writes a bare `dark`/`light` class matching tailwind.config.ts's
  // `darkMode: 'class'`. Defaults to dark (the site's original look) on
  // first visit; `UiThemeToggle` lets the user switch, persisted via the
  // module's own cookie.
  colorMode: {
    classSuffix: '',
    preference: 'dark',
    fallback: 'dark',
  },

  // Private (server-only) runtime config. Not exposed to the client bundle.
  // Server-side axios calls (SSR data fetching) can't resolve a relative
  // apiBase the way a browser resolves it against the page origin — Node has
  // no implicit base URL — so SSR uses this internal Docker service DNS name
  // instead. Irrelevant for the SPA-only routes excluded via routeRules above.
  runtimeConfig: {
    apiBaseInternal: 'http://api:8080',

    // Public runtime config, resolved from NUXT_PUBLIC_* env vars once at
    // Nitro startup (same resolved value used for both SSR and the client
    // hydration payload, so there's no server/client mismatch). Defaults to
    // empty/relative — proxied through nginx in production — and
    // $development below supplies the local API URL for `nuxt dev`.
    public: {
      apiBase: '',
      // SignalR hubs origin; empty = same as apiBase (the usual setup).
      signalrBase: '',
      googleClientId: '',
      // True only in the Portfolio demo build (see isDemo above); baked into
      // the static output by `nuxt generate`.
      demoMode: isDemo,
      // Fully-qualified site origin the i18n module needs to emit hreflang/
      // canonical alternate links from useLocaleHead() — without it every SSR
      // render logs "I18n baseUrl is required..." and skips those SEO tags.
      // Lives in runtimeConfig (not the i18n module block) so a deployment
      // can override it after build via NUXT_PUBLIC_I18N_BASE_URL.
      i18n: {
        baseUrl: 'http://localhost',
      },
      // Shop identity, contact & location — defaults are the portfolio demo
      // values. Each rented client instance overrides these at runtime via
      // NUXT_PUBLIC_SHOP_* env vars (white-label, sprint12072026license §4).
      shopName: 'BarberShop',
      shopAddress: '1 Sky City, Victoria St W, Auckland CBD 1010, New Zealand',
      shopPhone: '+64 9 000 0000',
      shopEmail: 'info@barbershop.com',
      shopLat: '-36.8682',
      shopLng: '174.7620',
      // IANA timezone the shop's opening hours and appointment times are
      // expressed in. The API stores ScheduledFor as a naive wall-clock value,
      // so the frontend needs to know which clock that is: without it, a client
      // (or owner) in a different zone gets .ics files and open/closed banners
      // shifted by the offset between their browser and the shop.
      shopTimeZone: 'Pacific/Auckland',
      // Optional Google Maps Embed API key (NUXT_PUBLIC_GOOGLE_MAPS_API_KEY).
      // Without it, a no-key embed URL is used (suitable for development).
      googleMapsApiKey: '',
      // Sentry DSN, resolved at Nitro startup from NUXT_PUBLIC_SENTRY_DSN
      // (Nuxt maps the trailing _SENTRY_DSN onto this nested `sentry.dsn` key).
      // It MUST live here rather than being read via import.meta.env: Vite only
      // inlines env vars matching its envPrefix (`VITE_`), so a bare SENTRY_DSN
      // compiled to `void 0` in the client bundle and silently disabled error
      // reporting no matter how the environment was configured.
      sentry: {
        dsn: '',
      },
    },
  },

  // Development-only overrides applied by Nuxt when NODE_ENV=development.
  // Frontend connects directly to the backend at localhost:8080. The backend
  // CORS policy whitelists localhost:3000/3001 with AllowCredentials so both
  // authenticated XHR (Axios) and SignalR WebSocket upgrades work without a
  // proxy. (The Vite WS proxy is too fragile for SignalR's reconnect cycle.)
  $development: {
    runtimeConfig: {
      // The Docker-internal DNS name doesn't resolve under `nuxt dev` — point
      // server-side SSR fetches at the same local API the browser uses.
      apiBaseInternal: 'http://localhost:8080',
      public: {
        apiBase: 'http://localhost:8080',
      },
    },
  },

  // Global CSS that defines the design system (S1.2 will populate this).
  // Pre-compress the built assets so the Nitro server can serve them
  // compressed on its own.
  //
  // nginx now gzips everything in front of this (see nginx/nginx.conf), which
  // is what production visitors go through — but not everything does. The CI
  // Lighthouse job serves `nuxt preview` and measures it directly, with no
  // proxy in the picture, so without this it keeps scoring an uncompressed
  // build and the performance gate reports a problem that production does not
  // have. It is also the fallback for any deployment that puts something other
  // than this nginx in front, or nothing at all.
  //
  // Build-time, so there is no per-request CPU cost: .gz and .br files are
  // written next to each asset and served when the client accepts them.
  // Skipped for the static demo build: Cloudflare compresses on the fly, and
  // the copies would only be uploaded as extra files.
  nitro: {
    compressPublicAssets: isDemo ? false : { gzip: true, brotli: true },
  },

  // Self-hosted web fonts.
  //
  // They came from a Google Fonts stylesheet in <head>, which was the single
  // biggest render-blocking cost on the landing page: 1.3 KB of CSS holding
  // first paint for about a second. The bytes were never the problem — the
  // connection chain was. DNS, TCP and TLS to fonts.googleapis.com before
  // anything could paint, then a second origin, fonts.gstatic.com, for the
  // files that stylesheet named. @nuxt/fonts downloads the same files at build
  // time and serves them from this origin, so neither connection happens, and
  // no visitor's address is sent to Google to fetch a typeface.
  //
  // It also generates metric-adjusted fallbacks (fontaine): Georgia and the
  // system sans are resized to match Playfair Display and DM Sans, so the swap
  // from fallback to web font does not shift the layout.
  fonts: {
    defaults: {
      // Upright only. The old request asked for Playfair Display 400 italic,
      // which nothing renders — the one italic class in the app is
      // `not-italic`.
      styles: ['normal'],
      // Every subset, each behind a unicode-range so the browser downloads one
      // only when the text on the page needs it — which is how the Google
      // stylesheet behaved. That matters for typed names as much as for the two
      // UI locales: a shop in Aotearoa will have Māori names with macrons,
      // which live in latin-ext.
      //
      // Latin is listed FIRST, and the order is load-bearing. This version of
      // the module preloads exactly one face per family — the first one it
      // resolves — and faces come out in subset order. The module's default
      // list puts latin-ext ahead of latin, so it preloaded a 17.8 KB file no
      // English or Portuguese page uses, while the latin face that every page
      // does use went unpreloaded.
      subsets: ['latin', 'latin-ext', 'vietnamese', 'cyrillic', 'cyrillic-ext', 'greek', 'greek-ext'],
    },
    families: [
      // Resolved from Fontsource, not Google, for the shape of what each
      // returns — the files are the same OFL fonts either way.
      //
      // The Google provider in this version (@nuxt/fonts 0.11.4, the last one
      // that runs on Nuxt 3) queries Google twice, with a modern user agent
      // and an ancient one, and emits both answers. The variable woff2 faces
      // came out with no font-weight, the legacy .woff ones with explicit
      // weights — and the browser's font matching picks the exact-weight face,
      // so it downloaded the .woff every time. Measured on the landing page:
      // about 170 KB of fonts, against roughly 90 KB from Google directly.
      // Fontsource returns woff2 only, with the variable face's full weight
      // range declared, so the variable file is the one that matches.
      //
      // Preloaded, because headings and body text are the first paint.
      { name: 'Playfair Display', provider: 'fontsource', weights: ['400 700'], preload: true },
      { name: 'DM Sans', provider: 'fontsource', weights: ['300 500'], preload: true },
      // Not preloaded: prices and times, small, and a preload competes for the
      // same bandwidth as the two above.
      { name: 'DM Mono', provider: 'fontsource', weights: [400, 500] },
    ],
  },

  // Tailwind comes from global.css alone, which carries its own @tailwind
  // directives. Left to its default, @nuxtjs/tailwindcss also injects a
  // stylesheet of its own when assets/css/tailwind.css does not exist, and
  // every page then inlined Tailwind twice: about 29 KB more HTML, with each
  // of the font's @font-face rules repeated. The extra copy decided nothing:
  // it came first, and global.css, later, wins every tie.
  tailwindcss: { cssPath: false },

  css: ['~/assets/css/global.css'],

  // Document head: charset, viewport, theme color, manifest link, the three
  // Google Fonts in the weights the design system uses, and the Google
  // Identity Services script loaded async/defer for the login page.
  app: {
    head: {
      charset: 'utf-8',
      viewport: 'width=device-width, initial-scale=1',
      // Build-time default only — app.vue overrides the title at runtime from
      // NUXT_PUBLIC_SHOP_NAME (white-label, sprint12072026license §4).
      title: process.env.NUXT_PUBLIC_SHOP_NAME || 'BarberShop',
      meta: [
        { name: 'description', content: 'Premium barbershop management and booking.' },
        { name: 'theme-color', content: '#0a0a0a' },
      ],
      link: [
        // No PWA in the demo build, so no manifest either.
        ...(isDemo ? [] : [{ rel: 'manifest', href: '/manifest.json' }]),
        // No Google Fonts stylesheet: the fonts are self-hosted by @nuxt/fonts,
        // configured under `fonts` below.
      ],
      // No global scripts. Google Identity Services used to be injected here,
      // so every page downloaded 96 KB of it — 81 KB never run, measured on the
      // landing page — including pages with no sign-in and deployments with no
      // Google client ID. pages/login.vue now loads it, and only when Google
      // sign-in is configured. See utils/googleSignIn.ts.
    },
    // Page-level fade transition (defined in global.css under @layer components).
    pageTransition: { name: 'page', mode: 'out-in' },
    // Layout-level fade transition used when switching between default/admin.
    layoutTransition: { name: 'layout', mode: 'out-in' },
  },

  // TypeScript strict mode is mandatory per the Sprint 1 DoD.
  typescript: {
    strict: true,
  },

  // Strip the /dev design-system sandbox from production builds so it can never
  // be reached in a deployed environment (Sprint070726 §4.7).
  hooks: {
    'pages:extend'(pages) {
      if (!import.meta.dev) {
        const devIndex = pages.findIndex((p) => p.path === '/dev')
        if (devIndex !== -1) pages.splice(devIndex, 1)
      }
    },

    // No <link rel="prefetch"> for the Sentry SDK. Nuxt adds one for every
    // chunk the entry imports dynamically, and plugins/sentry.client.ts imports
    // the SDK dynamically precisely so it is not fetched while the page loads:
    // the hint would fetch its 127 KB (brotli) then anyway, competing with the
    // page's own requests on a slow connection. The plugin fetches it itself,
    // after load. Only chunks nothing but Sentry reaches lose the hint; a chunk
    // that other code also imports keeps it.
    'build:manifest'(manifest) {
      const isSentry = (key: string): boolean =>
        /(^|\/)node_modules\/@sentry(-internal)?\//.test(manifest[key]?.src ?? key)
      const reach = (key: string, into: Set<string>): void => {
        if (into.has(key) || !manifest[key]) return
        into.add(key)
        for (const dep of manifest[key].imports ?? []) reach(dep, into)
      }
      const fromSentry = new Set<string>()
      const fromEverythingElse = new Set<string>()
      for (const [key, chunk] of Object.entries(manifest)) {
        if (!chunk.isEntry && !chunk.isDynamicEntry) continue
        reach(key, isSentry(key) ? fromSentry : fromEverythingElse)
      }
      for (const key of fromSentry) {
        if (!fromEverythingElse.has(key)) manifest[key]!.prefetch = false
      }
    },
  },

  // ── Sentry (S8.4) ──────────────────────────────────────────────────────────
  // Build-time Sentry module options. The browser SDK is started by
  // plugins/sentry.client.ts, after the page has loaded: there is
  // deliberately no sentry.client.config.ts, because when that file exists
  // the module puts the whole SDK in every page's entry chunk.
  sentry: {
    // Source map upload is disabled until a Sentry org/project is configured.
    // Set SENTRY_AUTH_TOKEN + sourceMapsUploadOptions to enable.
  },

  // ── PWA (S6.1) ─────────────────────────────────────────────────────────────
  // Registers a service worker with auto-update strategy and workbox runtime
  // caching rules aligned with the sprint spec.
  pwa: {
    // No service worker in the demo build: a stale cache inside the
    // PortfolioHub iframe would keep serving old assets after a redeploy.
    disable: isDemo,
    registerType: 'autoUpdate',
    // Manifest identity is baked at build time — per-client instances pass
    // NUXT_PUBLIC_SHOP_NAME as a compose build arg (the frontend image is
    // built per deployment); the demo keeps the defaults.
    manifest: {
      name: process.env.NUXT_PUBLIC_SHOP_NAME || 'BarberShop',
      short_name: process.env.NUXT_PUBLIC_SHOP_NAME || 'BarberShop',
      description: 'Premium barbershop management & booking',
      start_url: '/',
      display: 'standalone',
      background_color: '#0a0a0a',
      theme_color: '#0a0a0a',
      icons: [
        { src: '/icon-192.png', sizes: '192x192', type: 'image/png' },
        { src: '/icon-512.png', sizes: '512x512', type: 'image/png' },
        { src: '/icon-512.png', sizes: '512x512', type: 'image/png', purpose: 'maskable' },
      ],
    },
    workbox: {
      // Declared explicitly to switch the module's default off. @vite-pwa/nuxt
      // sets navigateFallback to "/" unless the key is present, which emits
      // `new NavigationRoute(createHandlerBoundToURL("/"))` — a handler that
      // serves "/" *from the precache*. This app is server-rendered, so its
      // HTML is not a build artifact and never enters the precache manifest
      // (which holds only latest.json, a build meta file and the manifest).
      // Every offline navigation therefore resolved to nothing and the app
      // showed a blank page, despite shipping as an installable PWA.
      navigateFallback: undefined,

      runtimeCaching: [
        // Documents, so a page that has been visited once opens offline.
        // NetworkFirst keeps the live site authoritative: the cache is only
        // consulted when the network fails or stalls past the timeout.
        //
        // Limited to the public pages. /admin, /worker and /my are
        // ssr:false — their HTML is an empty shell carrying no data — but
        // caching authenticated documents on a shared machine is the kind of
        // thing that only looks harmless until it isn't, and nothing offline
        // works there anyway without the API.
        //
        // With their locale prefixes too: /pt-BR/admin and /en/my are the same
        // portals, and the routeRules above already list them, but this test
        // used to match only the bare paths. And never /reset-password: its URL
        // carries the one-time token, which would sit in the cache as a key.
        {
          urlPattern: ({ request, url }) =>
            request.mode === 'navigate'
            && !/^\/(?:(?:pt-BR|en)\/)?(?:admin|worker|my|reset-password)(?:\/|$)/.test(url.pathname),
          handler: 'NetworkFirst',
          options: {
            cacheName: 'pages',
            networkTimeoutSeconds: 3,
            expiration: { maxEntries: 20, maxAgeSeconds: 60 * 60 * 24 },
            cacheableResponse: { statuses: [200] },
          },
        },
        // Web fonts: cache-first, one year. Self-hosted under /_fonts/ by
        // @nuxt/fonts — this rule used to match fonts.googleapis.com and
        // fonts.gstatic.com, which nothing requests any more, and it is what
        // gave the fonts offline support: .woff2 is not in the precache, whose
        // default glob is js, css and html. The file names are content
        // hashes, so a cached copy can never be stale.
        {
          urlPattern: /\/_fonts\/.+\.(?:woff2?|ttf|otf)$/i,
          handler: 'CacheFirst',
          options: {
            cacheName: 'fonts',
            expiration: { maxEntries: 30, maxAgeSeconds: 60 * 60 * 24 * 365 },
          },
        },
        // Strategy for static images: cache-first, 50 entries max.
        {
          urlPattern: /\.(?:png|jpg|jpeg|svg|gif|webp|ico)$/i,
          handler: 'CacheFirst',
          options: {
            cacheName: 'images',
            expiration: { maxEntries: 50, maxAgeSeconds: 60 * 60 * 24 * 30 },
          },
        },
        // Services and workers lists. NetworkFirst, not StaleWhileRevalidate:
        // SWR answers from cache and refreshes behind the request, so the
        // admin tables showed the list as it was up to five minutes ago. An
        // operator would create a service, get the success toast, and not see
        // the row — the write had landed, the view was serving a stale copy.
        //
        // The review looked at caching these two routes and cleared them, but
        // on authorization grounds (both are AllowAnonymous and do not vary by
        // role). Staleness after a write was never the question asked.
        //
        // NetworkFirst keeps the offline benefit for the booking flow — the
        // cache still answers when the network does not — while anyone online
        // sees what they just did.
        //
        // Services only. The workers list now depends on who asks: an admin
        // gets each barber's personal details, everyone else only the public
        // fields. A cache keyed by URL alone would hand the admin's copy to
        // the next visitor on a shared browser whenever the network was slow
        // or down, which would undo that protection.
        {
          urlPattern: /\/api\/services\/all/i,
          handler: 'NetworkFirst',
          options: {
            cacheName: 'api-static',
            networkTimeoutSeconds: 3,
            expiration: { maxAgeSeconds: 60 * 5 },
          },
        },
        // Business schedule: always prefer fresh data from network.
        {
          urlPattern: /\/api\/working-hours\/.*/i,
          handler: 'NetworkFirst',
          options: { cacheName: 'api-schedule' },
        },
      ],
    },
    // Expose useRegisterSW() composable for the UiUpdatePrompt component.
    client: { installPrompt: true },
    devOptions: {
      // Disabled in dev: workbox files are not generated until `nuxt build`,
      // so enabling here causes ENOENT errors on the dev server.
      enabled: false,
    },
  },
})
