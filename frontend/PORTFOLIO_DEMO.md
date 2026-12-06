# Portfolio demo build

`npm run generate:demo` builds the version of this frontend that is hosted on
Cloudflare and embedded in PortfolioHub. It talks to the BarberShop API at the
root of this repository, running in its Portfolio mode (EF Core InMemory,
shared demo logins — see [`../PORTFOLIO_DEMO.md`](../PORTFOLIO_DEMO.md)).
Regular builds (`npm run build`, the Dockerfile's default target,
`docker-compose.yml`) are unchanged, SSR included.

## What demo mode changes

`generate:demo` sets `NUXT_PUBLIC_DEMO_MODE=true`, which in `nuxt.config.ts`:

| | Regular build | Demo build |
|---|---|---|
| Rendering | SSR (Node server) | Static SPA (`ssr: false`, `nuxt generate`) |
| Google sign-in | When `NUXT_PUBLIC_GOOGLE_CLIENT_ID` is set | Off (script not loaded) |
| PWA / service worker | On | Off — a stale cache inside the hub iframe would outlive redeploys |
| Sentry | Module loaded | Left out unless `SENTRY_DSN` is set |
| Demo logins panel | — | Reads `GET /api/demo`: logins, one-click sign-in per role, next data reset |

After the build, the script also writes `.output/public/_headers` (Cloudflare):
`Content-Security-Policy: frame-ancestors <DEMO_FRAME_ANCESTORS>`, so only the
hub can embed the site, and removes the top-level `404.html` so Cloudflare
serves the SPA for deep links such as `/admin/workers`.

The script also pins Nitro's `static` preset. Left to itself, Nitro picks a
preset from the build environment: on Cloudflare Workers Builds that is
`cloudflare-module`, which writes a redirect (`.wrangler/deploy/config.json`)
sending `wrangler deploy` to a generated config whose server entry
`nuxt generate` never builds.

## Cloudflare (Workers static assets, or Pages)

The hosted demo is a Worker with static assets only, built by Workers Builds:

| Setting | Value |
|---|---|
| Worker name | `barbershop-demo` (must match `name` in `wrangler.jsonc`) |
| Root directory | `frontend` |
| Build command | `npx -y npm@11.13.0 ci && npm run generate:demo` |
| Deploy command | `npx wrangler deploy` — uploads `.output/public` with the SPA fallback, as `wrangler.jsonc` says |
| Node version | 22 (`NODE_VERSION=22`, a build variable) |
| `SKIP_DEPENDENCY_INSTALL` | `1` (a build variable) |

A Cloudflare Pages project builds it the same way, with `.output/public` as
the output directory; Pages ignores `wrangler.jsonc`, which has no
`pages_build_output_dir`.

The lock file needs npm 11 (npm 10 aborts `npm ci` with "Missing:
commander@13.1.0 from lock file" over an optional peer; the CI workflow and
the Dockerfile pin npm 11 for the same reason). Cloudflare's build image ships
npm 10 and has no setting for its version, so its automatic install is turned
off and the build command installs with npm 11 instead.

| Environment variable | Example | Default |
|---|---|---|
| `NUXT_PUBLIC_API_BASE` | `https://barbershop-api.example.com` | `http://localhost:5180` |
| `DEMO_FRAME_ANCESTORS` | `'self' https://example.com` | `'self' http://localhost:3010` |
| `NUXT_PUBLIC_SIGNALR_BASE` | only if the hubs live on another origin | the API base |
| `NUXT_PUBLIC_SHOP_NAME` etc. | white-label values, as in regular builds | demo shop |

All of them are baked into the static files at build time; change them and
rebuild. The API must list the site's origin in its `DEMO_CORS_ALLOWED_ORIGINS`.
Host the site on a subdomain of the hub's domain (e.g. `barbershop.example.com`
next to `example.com`): the session cookie (`bs_token`) then stays first-party
inside the hub's iframe.

## Run it locally

From the repository root, one compose file starts the API, Redis and this
front together:

```bash
docker compose -f docker-compose.demo.yml up -d --build
# → http://localhost:8180  (the API is on http://localhost:5180)
```

Its `web` service builds the same static output and serves it with nginx,
sending the same `frame-ancestors` header (`DEMO_FRAME_ANCESTORS`, default
`'self' http://localhost:3010`). `DEMO_API_BASE` (default
`http://localhost:5180`) and `DEMO_WEB_PORT` (default `8180`) are optional.
