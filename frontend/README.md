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

```bash
docker compose up --build
```

Starts the complete development environment.
Or

Download and Run the image simply by using the command:
```bash
docker run -d --name barbershop-full ghcr.io/eduardohanacleto/barbershop-full:1.0.0
```
and later access the website by the url: http://localhost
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
