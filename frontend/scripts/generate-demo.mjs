// Builds the Portfolio demo: a static SPA for Cloudflare (Pages / Workers
// static assets), embedded in PortfolioHub.
//
//   NUXT_PUBLIC_API_BASE=https://barbershop-api.example.com \
//   DEMO_FRAME_ANCESTORS="'self' https://example.com" \
//   npm run generate:demo            → .output/public
//
// Cross-platform replacement for `NUXT_PUBLIC_DEMO_MODE=true nuxt generate`,
// plus two post-build steps Cloudflare needs:
//   * _headers — lets PortfolioHub (and only it) frame the site
//     (Content-Security-Policy: frame-ancestors), from DEMO_FRAME_ANCESTORS;
//   * no top-level 404.html — Cloudflare then treats the project as an SPA
//     and serves index.html for deep links such as /admin/workers.
import { spawnSync } from 'node:child_process'
import { existsSync, rmSync, writeFileSync } from 'node:fs'
import { join } from 'node:path'

const env = { ...process.env, NUXT_PUBLIC_DEMO_MODE: 'true' }
// Plain static files, whatever the host. Otherwise Nitro picks its preset from
// the build environment (on Cloudflare Workers Builds, cloudflare-module), and
// that preset points `wrangler deploy` at a generated config whose server entry
// `nuxt generate` never builds, instead of frontend/wrangler.jsonc.
env.NITRO_PRESET = 'static'
// Google sign-in is off in the demo whatever the environment says.
delete env.NUXT_PUBLIC_GOOGLE_CLIENT_ID

if (!env.NUXT_PUBLIC_API_BASE) {
  env.NUXT_PUBLIC_API_BASE = 'http://localhost:5180'
  console.warn('[generate:demo] NUXT_PUBLIC_API_BASE not set — using http://localhost:5180')
}

const frameAncestors = (env.DEMO_FRAME_ANCESTORS || "'self' http://localhost:3010").trim()

// Run the local Nuxt CLI with this Node binary — no shell, works the same on
// Windows, Linux CI and Cloudflare's build image.
const nuxtCli = join(process.cwd(), 'node_modules', 'nuxt', 'bin', 'nuxt.mjs')
const result = spawnSync(process.execPath, [nuxtCli, 'generate'], { stdio: 'inherit', env })
if (result.status !== 0) process.exit(result.status ?? 1)

const publicDir = join(process.cwd(), '.output', 'public')

writeFileSync(
  join(publicDir, '_headers'),
  [
    '/*',
    `  Content-Security-Policy: frame-ancestors ${frameAncestors}`,
    '  X-Content-Type-Options: nosniff',
    '  Referrer-Policy: strict-origin-when-cross-origin',
    '',
    '/_nuxt/*',
    '  Cache-Control: public, max-age=31536000, immutable',
    '',
  ].join('\n'),
)

const notFound = join(publicDir, '404.html')
if (existsSync(notFound)) rmSync(notFound)

console.log(`[generate:demo] API: ${env.NUXT_PUBLIC_API_BASE}`)
console.log(`[generate:demo] frame-ancestors: ${frameAncestors}`)
console.log(`[generate:demo] static site ready in ${publicDir}`)
