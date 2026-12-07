# Portfolio demo mode

This repository is the whole BarberShop demo embedded in PortfolioHub: the
ASP.NET Core API at the root and the Nuxt front in [`frontend/`](frontend).
It is live at [barbershop.eduardohaporthub.com](https://barbershop.eduardohaporthub.com),
and inside the hub at
[eduardohaporthub.com/projects/barbershop](https://eduardohaporthub.com/projects/barbershop).

`ASPNETCORE_ENVIRONMENT=Portfolio` runs the API as a self-contained public
demo. Development and Production behave exactly as before; everything
Portfolio-specific lives in [`BarberShop.API/Demo/`](BarberShop.API/Demo) and
[`appsettings.Portfolio.json`](BarberShop.API/appsettings.Portfolio.json). The
front's demo build (static SPA for Cloudflare, demo-logins panel) is described
in [`frontend/PORTFOLIO_DEMO.md`](frontend/PORTFOLIO_DEMO.md).

## What changes in Portfolio mode

| Concern | Production | Portfolio |
|---|---|---|
| Database | SQL Server (`database/schema.sql`) | EF Core **InMemory**, seeded on startup |
| Relational rules | Enforced by SQL Server | Re-created by `InMemoryIntegrityInterceptor`: FK checks, `ON DELETE CASCADE`/`NO ACTION` as in `schema.sql`, unique indexes — filtered ones too, so the booking key (one live booking per barber and start time) frees the slot of a cancelled booking |
| Booking lock | `sp_getapplock` per barber calendar (`UnitOfWork.RunLockedAsync`) | An in-process lock per barber calendar (`DemoLockingUnitOfWork`): the demo is one process, so two visitors booking the same slot at once still get one booking and one "no longer available" |
| Data lifetime | Persistent | Rebuilt every `Demo:ResetIntervalHours` (default **6 h**) and on restart |
| Cache | Redis | Redis (tiny, no persistence) — flushed on every reset |
| Email | SMTP when `Email:Enabled=true` | **Never sent** — logged only |
| Google sign-in | `Google:ClientId` | Disabled (no client id) |
| OTLP export | Tempo/collector | Off (`/metrics` still served) |
| JWT signing key | `Jwt__Key` | `Jwt__Key`, or a random key per container start |
| Swagger | On (`Swagger:Enabled`) | On, with the demo logins in its description |

### Resets without downtime

Each reset seeds a **new, uniquely named** InMemory database and only then
switches new requests to it; requests already in flight finish on the old one,
which is dropped two minutes later. All dates are relative to the shop's
current time, so the demo always shows the last four weeks of history and the
next two weeks of bookings.

With a stable `DEMO_JWT_KEY`, a signed-in demo login stays signed in across
resets and container restarts: its id and security stamp are seeded identically
every time. Accounts visitors registered themselves are removed by a reset, so
their tokens stop working.

### Demo data

- 3 barbers (Mia is off on Saturdays, Liam on Mondays), 6 services, 8 customers
- ~4 weeks of completed visits, cancellations and reviews; ~2 weeks of upcoming bookings
- a weekly recurring booking and two waitlist entries
- the demo client (Jordan) has 7 completed visits (loyalty progress), 2 upcoming bookings and 2 visits left to review

## Demo logins

| Role | Email | Password |
|---|---|---|
| Admin | `admin@barbershop.com` | `Admin@123` |
| Barber (worker portal) | `carlos@barbershop.com` | `Worker@123` |
| Client | `client@barbershop.com` | `Client@123` |

These accounts are shared by every visitor, so they **can't be edited, deleted,
have their password changed or be locked out** by failed logins, and logging out
of one doesn't revoke the server-side sessions of other visitors using it (the
logout only clears the caller's own token). Accounts that visitors register
themselves behave normally. `GET /api/demo` returns the
logins and the next reset time (for a banner in the frontend).

## Run it

```bash
docker compose -f docker-compose.demo.yml up -d --build
# Site:     http://localhost:8180
# Swagger:  http://localhost:5180/swagger
# Info:     http://localhost:5180/api/demo
```

Hosted, the front is served by Cloudflare, so the server only runs the API and
Redis, from the image the `Demo image` workflow publishes. Nothing is built on
the server (compiling .NET on a small instance is slow and can run out of
memory):

```bash
docker compose -f docker-compose.demo.yml pull api
docker compose -f docker-compose.demo.yml up -d redis api
```

Run the same two commands to update it after a push to `main`.

Without Docker (needs a Redis on `localhost:6379`):

```bash
ASPNETCORE_ENVIRONMENT=Portfolio ConnectionStrings__Redis=localhost:6379 \
  dotnet run --project BarberShop.API
```

## Configuration

`docker-compose.demo.yml` reads these from the shell or a `.env` file — all optional:

| Variable | Default | Meaning |
|---|---|---|
| `DEMO_API_IMAGE` | `ghcr.io/eduardohanacleto/barbershop-demo-api:latest` | API image to pull instead of building (pin a `sha-<short>` tag to stay on one build) |
| `DEMO_API_PORT` | `5180` | API host port (bound to 127.0.0.1) |
| `DEMO_WEB_PORT` | `8180` | Front host port (bound to 127.0.0.1) |
| `DEMO_API_BASE` | `http://localhost:5180` | API URL baked into the front's static build |
| `DEMO_FRAME_ANCESTORS` | `'self' http://localhost:3010` | Who may embed the front (`frame-ancestors`) |
| `DEMO_JWT_KEY` | random per start | JWT signing key, ≥ 32 chars — generate with `openssl rand -base64 64 \| tr -d '\n'`. Set it (in `.env`) to keep sessions across restarts and resets |
| `DEMO_CORS_ALLOWED_ORIGINS` | `http://localhost:8180,http://localhost:3010` | Comma-separated origins of the front and PortfolioHub |
| `DEMO_RESET_INTERVAL_HOURS` | `6` | `0` disables scheduled resets |
| `DEMO_SHOP_TIMEZONE` | `Pacific/Auckland` | Shop-local clock for bookings |
| `DEMO_FRONTEND_URL` | `http://localhost:8180` | Base URL used in (logged) emails |

The same settings map to `Jwt__Key`, `Cors__AllowedOrigins`,
`Demo__ResetIntervalHours`, `Shop__TimeZone` and `Frontend__BaseUrl` when the
container runs elsewhere.

## Deploying behind Cloudflare Tunnel

- Point the tunnel at `http://api:8080` on the compose network; no port needs to
  be open to the internet.
- The API trusts forwarded headers from private networks (10/8, 172.16/12,
  192.168/16) and reads the whole chain (`ForwardedHeadersSetup`, every
  environment), so behind cloudflared the per-IP auth rate limit sees the
  real visitor and the request scheme is `https`.
- Add the frontend's and PortfolioHub's HTTPS origins to `DEMO_CORS_ALLOWED_ORIGINS`.
- The image targets x86 (`linux/amd64`):
  `.github/workflows/demo-image.yml` publishes `ghcr.io/<owner>/barbershop-demo-api`
  (`latest` plus `sha-<short>`) on every push to `main`. The package is public,
  so the server pulls it without logging in.
- The live demo runs this way on a 1 GB AWS Lightsail instance, beside the
  pharmacy demo's API, from the compose file and setup in PortfolioHub's
  [`deploy/`](https://github.com/EduardoHAnacleto/PortfolioHub/tree/main/deploy)
  (in Portuguese). There the service is named `barbershop-api`, so the tunnel
  points at `http://barbershop-api:8080`.

## Frontend integration

- REST base URL: the API origin (routes are `/api/...`, plus `/users/...`).
- Auth: `POST /api/auth/login` → `{ token }`, sent as `Authorization: Bearer <token>`.
- SignalR hubs: `/appointmentsHub`, `/workersHub`, `/servicesHub`, `/customersHub`,
  `/usersHub`, `/reviewsHub`, `/scheduleHub`, `/workerSchedulesHub` (credentials
  allowed for the configured origins).

## Keeping up with the original projects

This demo started from the `main` branches of the original API and front
repositories, with their history. To bring in later changes (`<branch>` is
`main`, or whichever branch holds the work; in November 2026 both originals'
`fix/code-review-2026-08` was merged in before reaching their `main`):

```bash
# API (this repository shares history with the original BarberShop repo)
git pull https://github.com/EduardoHAnacleto/BarberShop.git <branch>

# Front (added with git subtree under frontend/)
git subtree pull --prefix=frontend https://github.com/EduardoHAnacleto/BarberShop-Front.git <branch>
```

Changes to auth, Swagger, forwarded headers, the booking guard or the data
model can conflict with the Portfolio-mode code, or need it to follow:

- A new **unique index with a filter** must use a shape
  `InMemoryIntegrityInterceptor` understands (`[Col] IN (...)`,
  `[Col] IS NOT NULL`, joined by AND); any other shape fails the demo at
  startup, on purpose.
- A new **required column** needs a value in `DemoDataSeeder` (as
  `ServicePrice` did).
- A new **`IUnitOfWork` member** must be forwarded by `DemoLockingUnitOfWork`
  (the build fails until it is).
- The front's **workflow** lives at the root here (`.github/workflows/frontend-ci.yml`);
  port changes from the original's `.github/workflows/frontend-ci.yml` by hand
  and delete the copy `git subtree pull` leaves under `frontend/.github/`.
