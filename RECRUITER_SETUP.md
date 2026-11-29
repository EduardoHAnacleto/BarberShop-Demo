# BarberShop API — Recruiter Quick Start

## Prerequisites

- [Docker Desktop](https://www.docker.com/products/docker-desktop/) installed and running
- Ports **8080**, **1433**, **6379**, **3000**, **9090** available

---

## One-Command Setup

### Windows (PowerShell)
```powershell
git clone https://github.com/EduardoHAnacleto/BarberShop-Demo.git
cd BarberShop-Demo
copy .env.example .env
docker compose up -d --build
```

### Linux / macOS
```bash
git clone https://github.com/EduardoHAnacleto/BarberShop-Demo.git
cd BarberShop-Demo
cp .env.example .env
docker compose up -d --build
```

> First run takes ~3–5 minutes (SQL Server initialization).

---

## What's Running

| Service        | URL                                        | Description                  |
|---------------|--------------------------------------------|------------------------------|
| **API**        | http://localhost:8080/health               | REST API (health check)      |
| **Grafana**    | http://localhost:3000                      | Dashboards (no login needed) |
| **Prometheus** | http://localhost:9090                      | Metrics scraping             |
| **Tempo**      | http://localhost:3200                      | Distributed tracing          |

---

## Admin Credentials

```
Email:    admin@barbershop.com
Password: Admin@123
```

Use `POST /api/auth/login` to get a JWT token, then send it on later requests as
`Authorization: Bearer <token>`.

Swagger UI is not served by this stack: it runs in Production, where Swagger is
off because it would publish the whole API surface to anyone. To browse the API
in Swagger, run it in Development (`dotnet run --project BarberShop.API`, then
http://localhost:5263/swagger, where **Authorize** takes the token), or set
`Swagger__Enabled=true` on the `api` service in `docker-compose.yml`.

---

## Stopping Everything

```bash
docker compose down
# To also remove volumes (database data):
docker compose down -v
```

---

## Architecture Highlights

- **Clean Architecture** — Domain / Application / Infrastructure / API layers
- **CQRS-ready** — Repository + Unit of Work pattern
- **Real-time** — SignalR hubs for live updates
- **Caching** — Redis with prefix-based invalidation
- **Observability** — OpenTelemetry → Prometheus + Loki + Tempo → Grafana
- **Testing** — xUnit + Moq + FluentAssertions (~60 unit tests)
- **CI** — GitHub Actions on push to `main` / `develop`
