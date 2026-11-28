# Portfolio demo mode

`ASPNETCORE_ENVIRONMENT=Portfolio` runs this API as a self-contained public
demo — the build embedded in PortfolioHub. Development and Production behave
exactly as before; everything Portfolio-specific lives in
[`BarberShop.API/Demo/`](BarberShop.API/Demo) and
[`appsettings.Portfolio.json`](BarberShop.API/appsettings.Portfolio.json).

## What changes in Portfolio mode

| Concern | Production | Portfolio |
|---|---|---|
| Database | SQL Server (`database/schema.sql`) | EF Core **InMemory**, seeded on startup |
| Relational rules | Enforced by SQL Server | Re-created by `InMemoryIntegrityInterceptor`: FK checks, `ON DELETE CASCADE`/`NO ACTION` as in `schema.sql`, unique indexes |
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
# Swagger:  http://localhost:5180/swagger
# Info:     http://localhost:5180/api/demo
```

Without Docker (needs a Redis on `localhost:6379`):

```bash
ASPNETCORE_ENVIRONMENT=Portfolio ConnectionStrings__Redis=localhost:6379 \
  dotnet run --project BarberShop.API
```

## Configuration

`docker-compose.demo.yml` reads these from the shell or a `.env` file — all optional:

| Variable | Default | Meaning |
|---|---|---|
| `DEMO_API_PORT` | `5180` | Host port (bound to 127.0.0.1) |
| `DEMO_JWT_KEY` | random per start | JWT signing key, ≥ 32 chars — generate with `openssl rand -base64 64 \| tr -d '\n'`. Set it (in `.env`) to keep sessions across restarts and resets |
| `DEMO_CORS_ALLOWED_ORIGINS` | `localhost:3000`, `:3001`, `:3010` | Comma-separated origins of the frontend and PortfolioHub |
| `DEMO_RESET_INTERVAL_HOURS` | `6` | `0` disables scheduled resets |
| `DEMO_SHOP_TIMEZONE` | `Pacific/Auckland` | Shop-local clock for bookings |
| `DEMO_FRONTEND_URL` | `http://localhost:3001` | Base URL used in (logged) emails |

The same settings map to `Jwt__Key`, `Cors__AllowedOrigins`,
`Demo__ResetIntervalHours`, `Shop__TimeZone` and `Frontend__BaseUrl` when the
container runs elsewhere.

## Deploying behind Cloudflare Tunnel

- Point the tunnel at `http://api:8080` on the compose network; no port needs to
  be open to the internet.
- Forwarded headers from private networks (10/8, 172.16/12, 192.168/16) are
  trusted in Portfolio mode, so the per-IP auth rate limit sees the real
  visitor and the request scheme is `https`.
- Add the frontend's and PortfolioHub's HTTPS origins to `DEMO_CORS_ALLOWED_ORIGINS`.
- The image targets x86 (`linux/amd64`, e.g. an EC2 t3/t3a instance):
  `.github/workflows/demo-image.yml` publishes `ghcr.io/<owner>/barbershop-demo-api`
  on every push to `main`.

## Frontend integration

- REST base URL: the API origin (routes are `/api/...`, plus `/users/...`).
- Auth: `POST /api/auth/login` → `{ token }`, sent as `Authorization: Bearer <token>`.
- SignalR hubs: `/appointmentsHub`, `/workersHub`, `/servicesHub`, `/customersHub`,
  `/usersHub`, `/reviewsHub`, `/scheduleHub`, `/workerSchedulesHub` (credentials
  allowed for the configured origins).
