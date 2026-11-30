# 💈 BarberShop Management System

<div align="center">

![Nuxt](https://img.shields.io/badge/Nuxt-3-00DC82?style=for-the-badge&logo=nuxtdotjs&logoColor=white)
![Vue](https://img.shields.io/badge/Vue-3-42B883?style=for-the-badge&logo=vuedotjs&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-8-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL_Server-CC2927?style=for-the-badge&logo=microsoftsqlserver&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Ready-2496ED?style=for-the-badge&logo=docker&logoColor=white)
![Playwright](https://img.shields.io/badge/Tested-Playwright-45BA4B?style=for-the-badge&logo=playwright&logoColor=white)

</div>

> **Portfolio demo:** `npm run generate:demo` builds the static, embeddable demo
> hosted on Cloudflare (SPA, demo logins panel). See [PORTFOLIO_DEMO.md](PORTFOLIO_DEMO.md).

> **A modern Full-Stack Barber Shop Management System built with Nuxt 3, ASP.NET Core and Docker.**

Designed as a production-inspired application to demonstrate modern software engineering practices including authentication, real-time communication, responsive UI, automated testing and containerised deployment.

---

# 📸 Preview

- Login
- Dashboard
- Appointment Calendar
- Employee Portal
- Customer Management
- Analytics Dashboard

- Anonymous Booking flow
<p align="center">
    <img src="assets/demo/AnonymousBooking.gif" width="90%">
</p>

- Employee Panel
<p align="center">
    <img src="assets/demo/Worker.gif" width="90%">
</p>

- Admin Panel
<p align="center">
    <img src="assets/demo/AdminPanel.gif" width="90%">
</p>

- Instant Update of whole system using SignalR (From left to right: Customer Booking - Employee Panel - Admin Panel)
<p align="center">
    <img src="assets/demo/SignalRBooking.gif" width="90%">
</p>

---

# 🚀 Why this project?

Managing a modern barbershop involves much more than booking appointments.

This application simulates a complete business platform capable of managing customers, employees, appointments, services, analytics and day-to-day operations through a responsive web application.

The project was designed to demonstrate modern Full-Stack development using production-oriented technologies, clean architecture and Docker-based deployment.

---

# ✨ Highlights

- Full-Stack Architecture
- Nuxt 3 + ASP.NET Core
- Authentication & Authorization
- Google OAuth
- SignalR Real-time Updates
- Responsive Design
- Progressive Web App (PWA)
- Docker Ready
- 114+ Automated Tests
- Lighthouse Performance Audits
- Accessibility Testing
- Sentry Monitoring

---

# ⚡ Quick Start

The stack needs two secrets and a time zone before it will start. There are no
built-in defaults: a published fallback signing key would let anyone forge an
admin token, so compose fails fast instead.

```bash
cp .env.example .env
```

Then edit `.env` and set:

| Variable | What to put there |
| --- | --- |
| `SA_PASSWORD` | SQL Server SA password — 8+ chars, three of upper/lower/digit/symbol |
| `JWT_KEY` | 32+ characters of random data, unique per deployment |
| `SHOP_TIMEZONE` | The shop's IANA zone, e.g. `Pacific/Auckland` or `America/Sao_Paulo` |

```bash
docker compose up --build
```

Starts the complete environment on <http://localhost>, seeding a demo database
on first run. `deploy/new-client.ps1` generates the two secrets automatically
when provisioning a client instance.

Or download and run the published image directly:

```bash
docker run -d --name barbershop-full ghcr.io/eduardohanacleto/barbershop-full:1.0.0
```

and later access the website at <http://localhost>.

> **The published `1.0.0` tag predates this branch.** It does not carry the
> fixes here — the guard that refuses a time already past, the database key
> that stops double-booking under concurrency, or the input validation
> layer. Use it to see the app; build from source, or publish a new tag, to
> run it.

> **Serving on plain `localhost`?** `docker-compose.yml` builds the frontend
> against `https://${DOMAIN}`, and the proxy serves plain HTTP on port 80 — the
> certificate lives at Cloudflare, not here. On `localhost` there is no
> Cloudflare, so the browser would ask for `https://localhost` and get nothing.
> For a local run add the overlay, which rebuilds it against `http://localhost`:
>
> ```bash
> docker compose -f docker-compose.yml -f docker-compose.local.yml up -d --build
> ```

---

# 🔒 Deploying behind Cloudflare

TLS terminates at Cloudflare. The stack is built for that: the frontend is
compiled against `https://${DOMAIN}` because the browser only ever talks to
Cloudflare, and `nginx/` is set up to recover what the CDN hides.

**Point the domain at the server** and leave the Cloudflare proxy on (the
orange cloud). Then set the SSL mode under *SSL/TLS → Overview*:

| Mode | Browser → Cloudflare | Cloudflare → this server | Needs |
| --- | --- | --- | --- |
| Flexible | HTTPS | **plain HTTP** | nothing; works as shipped |
| **Full (strict)** | HTTPS | HTTPS, certificate verified | an origin certificate — see below |

Flexible works out of the box, but the hop from the edge to the server crosses
the public internet unencrypted, which is the thing the certificate was there
to prevent. Cloudflare advises against it. Full (strict) is the mode to run.

**For Full (strict):** create an Origin Certificate under *SSL/TLS → Origin
Server*, save the certificate and key as `nginx/tls/origin.pem` and
`nginx/tls/origin.key`, then enable the listener that uses them:

```bash
cp nginx/tls/origin-tls.conf.example nginx/tls/origin-tls.conf
docker compose restart nginx
```

The key is shown once and cannot be recovered; `.gitignore` already keeps both
files out of the repository. `nginx/tls/origin-tls.conf.example` carries the
full procedure in its comments, including enabling HSTS at the edge.

**Two things that are easy to miss.**

*Client addresses.* Every public request reaches the server from a Cloudflare
address, so without help the API sees one visitor. That matters because the auth
rate limiter buckets by client address: a single shared bucket means 30 requests
a minute for sign-in, registration and password resets *across the whole
internet*, and the first few visitors to sign in lock everyone else out.
`nginx/cloudflare-realip.conf` fixes it by trusting `CF-Connecting-IP` from
Cloudflare's published ranges, and only from those — anything else keeps its own
address whatever headers it sends. **Those ranges change.** Refresh them with
the `curl` lines in that file's comments before a rollout.

*Lock the origin down.* An Origin Certificate is trusted only by Cloudflare,
not by browsers, which is the point — but it does not stop anyone who learns
the server's address from reaching it directly on port 80. Restrict the
firewall to Cloudflare's ranges so the CDN is the only way in.

---


# 🏗 Architecture

```text
Browser
   │
 Nginx
   │
 ├── Nuxt 3 Frontend
 └── ASP.NET Core API
          │
      SignalR
          │
     SQL Server
```

---

# 🛠 Technology Stack

| Layer | Technology |
|--------|------------|
| Frontend | Nuxt 3, Vue 3, TypeScript |
| Backend | ASP.NET Core (.NET 8) |
| Database | SQL Server |
| Authentication | JWT + Google OAuth |
| Real-Time | SignalR |
| DevOps | Docker, Docker Compose |
| Reverse Proxy | Nginx |
| Testing | Playwright |
| Monitoring | Sentry |

---

# 🤖 AI-Assisted Development

AI tools were used to assist with frontend implementation, component generation, UI improvements, debugging, refactoring, documentation and development acceleration.

All architectural decisions and final implementation remained under developer supervision.

---

# 📂 Repository Structure

```text
BarberShop-Front/
├── frontend
├── docker
├── docs
├── configuration
└── related backend repository
```

---

# 🔗 Related Repository

Backend API:

https://github.com/EduardoHAnacleto/BarberShop

---

# 📖 Technical Documentation

Keep the existing detailed sections below this point:

- Frontend Architecture
- State Management
- Authentication
- SignalR
- Docker Environment
- Testing
- CI/CD
- Environment Variables
- Scripts

---

# 🚀 Roadmap

- Mobile Application
- Push Notifications
- Multi-language Support
- Kubernetes
- Advanced Analytics

---

# 👨‍💻 About

Developed by **Eduardo Hipolito Anacleto**

Full-Stack Software Developer

Auckland, New Zealand

Currently seeking Software Development opportunities across New Zealand.

- LinkedIn: https://linkedin.com/in/eduardohipolitoanacleto
- GitHub: https://github.com/EduardoHAnacleto
- Email: eduardohanacleto@gmail.com

# 📜 License

**All rights reserved — source-available for evaluation.**

This repository is published as a professional portfolio. You are welcome to view, clone,
build and run it locally to evaluate the work (see [LICENSE](LICENSE) for the exact terms).
Production or commercial use — including operating it for a real business — requires a
separate written agreement: the application is offered as a **rented, managed per-client
instance** (dedicated stack, domain, database and support).

Licensing / rental inquiries: **eduardohanacleto@gmail.com**
