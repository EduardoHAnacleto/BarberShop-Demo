# BarberShop API

[![CI](https://github.com/EduardoHAnacleto/BarberShop-Demo/actions/workflows/ci.yml/badge.svg)](https://github.com/EduardoHAnacleto/BarberShop-Demo/actions/workflows/ci.yml)
[![Frontend CI](https://github.com/EduardoHAnacleto/BarberShop-Demo/actions/workflows/frontend-ci.yml/badge.svg)](https://github.com/EduardoHAnacleto/BarberShop-Demo/actions/workflows/frontend-ci.yml)
![.NET](https://img.shields.io/badge/.NET-10.0-purple)
![Docker](https://img.shields.io/badge/Docker-ready-blue)

A production-ready barbershop appointment management REST API built with **ASP.NET Core 10**, following Clean Architecture principles.

> **Try it live:** [eduardohaporthub.com/projects/barbershop](https://eduardohaporthub.com/projects/barbershop),
> inside the portfolio hub, or on its own at
> [barbershop.eduardohaporthub.com](https://barbershop.eduardohaporthub.com).
> The *Demo logins* button signs in as the admin, a barber or a client in one
> click. No setup needed.
>
> **Portfolio demo:** this repository holds the whole BarberShop — this API at
> the root and the Nuxt front in [`frontend/`](frontend) — and runs as a
> lightweight public demo: EF Core InMemory instead of SQL Server, seeded data
> that resets every 6 h, shared demo logins. Hosted, the front is static files
> on Cloudflare Workers and the API runs on AWS Lightsail behind Cloudflare
> Tunnel. To run it locally:
> `docker compose -f docker-compose.demo.yml up -d --build` → site on
> http://localhost:8180, API on http://localhost:5180/swagger.
> See [PORTFOLIO_DEMO.md](PORTFOLIO_DEMO.md).

---

## 🚀 Quick Start (Docker)

> **Requires:** [Docker Desktop](https://www.docker.com/products/docker-desktop/) — nothing else.

```bash
# 1. Clone
git clone https://github.com/EduardoHAnacleto/BarberShop-Demo.git
cd BarberShop-Demo

# 2. Copy environment file
cp .env.example .env          # Linux / macOS
# copy .env.example .env      # Windows PowerShell

# 3. Start everything
docker compose up -d --build

# 4. Wait for the API to be ready (~3-5 min on first run)
bash wait-for-api.sh          # Linux / macOS
# .\wait-for-api.ps1          # Windows PowerShell
```

### Access Points

| Service      | URL                              |
|-------------|----------------------------------|
| API (health) | http://localhost:8080/health    |
| Grafana      | http://localhost:3000           |
| Prometheus   | http://localhost:9090           |

> **Swagger UI is not part of the Docker stack.** It publishes every route and
> model with no authentication of its own, so it is off in Production, which is
> what `docker compose` runs. To browse it, run the API in Development —
> `dotnet run --project BarberShop.API`, then open http://localhost:5263/swagger —
> or set `Swagger__Enabled=true` on the `api` service to switch it on deliberately.

### Admin Credentials
```
Email:    admin@barbershop.com
Password: Admin@123
```

---

## 🏗️ Architecture

```
BarberShop/
├── BarberShop.Domain/          # Entities, enums — zero dependencies
├── BarberShop.Application/     # Use cases, interfaces, DTOs, services
├── BarberShop.Infrastructure/  # EF Core, Redis, repositories, UoW
├── BarberShop.API/             # Controllers, hubs, middleware, Program.cs
└── BarberShop.Tests/           # xUnit tests (700+)
```

**Patterns & practices:**
- Clean Architecture (Domain → Application → Infrastructure → API)
- Repository + Unit of Work
- Result pattern (no exception-driven flow control)
- CQRS-ready service layer

---

## 🛠️ Tech Stack

| Layer           | Technology                                    |
|----------------|-----------------------------------------------|
| Runtime         | .NET 10 / ASP.NET Core                       |
| Database        | SQL Server 2022                              |
| Cache           | Redis 7                                      |
| Real-time       | SignalR                                      |
| Auth            | JWT Bearer + Google OAuth                    |
| ORM             | Entity Framework Core 10                     |
| Mapping         | AutoMapper 16                                |
| Observability   | OpenTelemetry → Prometheus + Loki + Tempo → Grafana |
| Testing         | xUnit · Moq · FluentAssertions · Coverlet    |
| CI              | GitHub Actions                               |
| Container       | Docker + Docker Compose                      |

---

## 📡 API Endpoints

### Auth
| Method | Route                      | Auth     |
|--------|---------------------------|----------|
| POST   | /api/auth/login           | Public   |
| POST   | /api/auth/google          | Public   |
| POST   | /api/auth/unlock/{userId} | Admin    |

### Appointments
| Method | Route                              | Auth   |
|--------|-----------------------------------|--------|
| GET    | /api/appointments/all             | Public |
| GET    | /api/appointments/{id}            | Public |
| POST   | /api/appointments                 | Public |
| PUT    | /api/appointments/{id}            | Public |
| DELETE | /api/appointments/{id}            | Public |
| GET    | /api/appointments/range           | Public |
| GET    | /api/appointments/worker/{id}     | Public |
| GET    | /api/appointments/customer/{id}   | Public |
| GET    | /api/appointments/status/{status} | Public |

### Workers / Customers / Services / Users
Standard CRUD on `/api/workers`, `/api/customers`, `/api/services`, `/users`.

### Working Hours
| Method | Route                           | Auth   |
|--------|---------------------------------|--------|
| GET    | /api/working-hours/schedule     | Public |
| PUT    | /api/working-hours/schedule/{id}| Admin  |
| GET    | /api/working-hours/closures     | Public |
| POST   | /api/working-hours/closures     | Admin  |
| DELETE | /api/working-hours/closures/{id}| Admin  |
| GET    | /api/working-hours/is-open      | Public |

---

## 🧪 Running Tests

```bash
dotnet test BarberShop.slnx --configuration Release --verbosity normal
```

---

## 📊 Observability

The stack ships with a full observability pipeline out of the box:

- **Traces** — every service operation emits OpenTelemetry spans visible in **Grafana Tempo**
- **Metrics** — custom counters/histograms (appointments created, auth failures, operation durations) scraped by **Prometheus**
- **Logs** — structured logs shipped to **Loki**, correlated with traces via `TraceId`
- **Dashboards** — pre-provisioned **Grafana** dashboard at `http://localhost:3000`

---

## 🛑 Stopping

```bash
docker compose down        # stop containers, keep volumes
docker compose down -v     # stop containers + delete database data
```

---

## 🤖 AI-Assisted Development

This project was developed with assistance from AI-powered development tools to improve productivity and development efficiency.

AI was used to assist with:

- Code generation
- Refactoring suggestions
- Bug investigation
- API implementation
- Code explanations
- Development acceleration

All architectural decisions, implementation validation and code reviews remained under developer supervision.

---

## 🔭 Future Improvements

- JWT Refresh Tokens
- Performance Optimisation

---

## 📜 License

**All rights reserved — source-available for evaluation.**

This repository is published as a professional portfolio. You are welcome to view, clone,
build and run it locally to evaluate the work (see [LICENSE](LICENSE) for the exact terms).
Production or commercial use — including operating it for a real business — requires a
separate written agreement: the application is offered as a **rented, managed per-client
instance** (dedicated stack, domain, database and support).

Licensing / rental inquiries: **eduardohanacleto@gmail.com**

---

## 👤 About

Developed by **Eduardo Hipolito Anacleto**

Full-Stack Software Developer

🇳🇿 Auckland, New Zealand

Master of Information Technology

Bachelor of Information Systems

Currently seeking Software Development opportunities throughout New Zealand.

### Contact

📧 eduardohanacleto@gmail.com

💼 LinkedIn

https://linkedin.com/in/eduardohipolitoanacleto

🐙 GitHub

https://github.com/EduardoHAnacleto
