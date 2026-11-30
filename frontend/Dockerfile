# Multi-stage build for the Nuxt 3 frontend.
# Stage 1: install dependencies and build the app.
# Stage 2: lightweight runtime image with only the .output folder.

# ── Build stage ────────────────────────────────────────────────────────────────
FROM node:22-alpine AS build

WORKDIR /app

COPY package*.json ./
# Pin npm itself, not just the dependency tree. node:22-alpine ships npm 10.x,
# which mis-resolves optional peer dependencies of transitive packages: it
# demands a lock entry for `commander@13`, an *optional* peer of
# `@bomb.sh/tab` (a nuxt dependency), and aborts `npm ci` with
# "Missing: commander@13.1.0 from lock file". npm 11 honours
# peerDependenciesMeta.optional and omits it correctly, which is why the lock
# is right and every local check passes while the image build fails.
# Pinning the version keeps the build independent of whatever npm the base
# image happens to bundle — the point of using `npm ci` in the first place.
RUN npm i -g npm@11.13.0

# `npm ci` (not `npm install`) so the build is reproducible: it installs exactly
# what package-lock.json pins and fails if the lock and package.json disagree.
# With `npm install`, two builds of the same commit could resolve different
# transitive versions and a broken upstream patch release would ship unreviewed.
RUN npm ci

ARG NUXT_PUBLIC_API_BASE=http://api:8080
ARG NUXT_PUBLIC_GOOGLE_CLIENT_ID=
# White-label identity + default locale (sprint12072026license §4) — the
# manifest name and the i18n route strategy are baked at build time, so each
# rented client instance builds its own frontend image with these args.
ARG NUXT_PUBLIC_SHOP_NAME=BarberShop
ARG DEFAULT_LOCALE=en
ARG NUXT_PUBLIC_SHOP_ADDRESS=
ARG NUXT_PUBLIC_SHOP_PHONE=
ARG NUXT_PUBLIC_SHOP_EMAIL=
ARG NUXT_PUBLIC_SHOP_LAT=
ARG NUXT_PUBLIC_SHOP_LNG=
ARG NUXT_PUBLIC_GOOGLE_MAPS_API_KEY=

ENV NUXT_PUBLIC_API_BASE=$NUXT_PUBLIC_API_BASE
ENV NUXT_PUBLIC_GOOGLE_CLIENT_ID=$NUXT_PUBLIC_GOOGLE_CLIENT_ID
ENV NUXT_PUBLIC_SHOP_NAME=$NUXT_PUBLIC_SHOP_NAME
ENV DEFAULT_LOCALE=$DEFAULT_LOCALE
ENV NUXT_PUBLIC_SHOP_ADDRESS=$NUXT_PUBLIC_SHOP_ADDRESS
ENV NUXT_PUBLIC_SHOP_PHONE=$NUXT_PUBLIC_SHOP_PHONE
ENV NUXT_PUBLIC_SHOP_EMAIL=$NUXT_PUBLIC_SHOP_EMAIL
ENV NUXT_PUBLIC_SHOP_LAT=$NUXT_PUBLIC_SHOP_LAT
ENV NUXT_PUBLIC_SHOP_LNG=$NUXT_PUBLIC_SHOP_LNG
ENV NUXT_PUBLIC_GOOGLE_MAPS_API_KEY=$NUXT_PUBLIC_GOOGLE_MAPS_API_KEY

COPY . .
RUN npm run build

# ── Portfolio demo: static SPA served by nginx ─────────────────────────────────
# Only built with `--target demo` (docker-compose.demo.yml). Regular builds
# still end in the `runtime` stage below, which stays the default target.
FROM node:22-alpine AS demo-build

WORKDIR /app

COPY package*.json ./
# Same npm pin as the build stage above, for the same reason: npm 10.x
# rejects the lock file over an optional peer (commander@13).
RUN npm i -g npm@11.13.0
# Reproducible install from the lock file; the cache mount keeps rebuilds
# fast and less exposed to registry hiccups.
RUN --mount=type=cache,target=/root/.npm npm ci --no-audit --no-fund

ARG NUXT_PUBLIC_API_BASE=http://localhost:5180
ARG DEMO_FRAME_ANCESTORS="'self' http://localhost:3010"
ENV NUXT_PUBLIC_API_BASE=$NUXT_PUBLIC_API_BASE
ENV DEMO_FRAME_ANCESTORS=$DEMO_FRAME_ANCESTORS

COPY . .
RUN npm run generate:demo

FROM nginx:1.27-alpine AS demo

# Same frame-ancestors value the Cloudflare _headers file was generated with;
# nginx's entrypoint substitutes it into the template at container start.
ARG DEMO_FRAME_ANCESTORS="'self' http://localhost:3010"
ENV DEMO_FRAME_ANCESTORS=$DEMO_FRAME_ANCESTORS

COPY nginx/demo.conf.template /etc/nginx/templates/default.conf.template
COPY --from=demo-build /app/.output/public /usr/share/nginx/html

EXPOSE 80

HEALTHCHECK --interval=30s --timeout=5s --start-period=5s   CMD wget -qO- http://127.0.0.1/ >/dev/null || exit 1

# ── Runtime stage ──────────────────────────────────────────────────────────────
FROM node:22-alpine AS runtime

WORKDIR /app

ENV NODE_ENV=production
ENV PORT=3000
ENV HOST=0.0.0.0

COPY --from=build --chown=node:node /app/.output ./.output

# Drop root. The node image ships an unprivileged `node` user; without this the
# server process runs as uid 0 inside the container, so any RCE in the Node
# process starts with root in that namespace.
USER node

EXPOSE 3000

HEALTHCHECK --interval=30s --timeout=10s --start-period=20s \
  CMD wget -qO- http://127.0.0.1:3000/ || exit 1

CMD ["node", ".output/server/index.mjs"]
