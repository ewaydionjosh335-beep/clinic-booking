# ClinicBooking

[![CI](https://github.com/ewaydionjosh335-beep/clinic-booking/actions/workflows/ci.yml/badge.svg)](https://github.com/ewaydionjosh335-beep/clinic-booking/actions/workflows/ci.yml)

ClinicBooking is a clinic appointment booking and operations prototype built with ASP.NET Core Razor Pages. It is designed for clinic administrators, staff, doctors, and patients to manage schedules, appointments, waiting queues, and post-visit feedback.

## Features

### Booking
- Service-based time slot booking, rescheduling, cancellation, and `CB-XXXX-XXXX` booking references
- Per-service booking rules for patient audience, allowed doctors, notice windows, auto-confirm, and active caps
- Multi-seat group sessions, link-based online telehealth visits, and offline-assigned session packages
- Family dependent profiles without separate logins, waitlist alerts on cancellations, `.ics` calendar exports, and post-visit ratings
- Searchable doctor directory with specialty, language, rating, and upcoming-availability filters

### Clinic operations
- Day and week staff and doctor calendars with unavailable blocks, click-to-book slots, and mobile agenda view
- Check-in workflow and live waiting queue board with per-doctor queue numbers, wait times, and polling refresh
- Doctor weekly working hours, breaks, leave, clinic holidays, and configurable clinic time zone (`Asia/Manila` default)

### Notifications
- Automated SMTP email notifications and 24-hour appointment reminders via a background service
- Per-role notification preferences with locked essential clinic updates

### Reports and administration
- Admin operational reports with KPI cards, wait times, inline SVG charts, weekday-hour heatmap, and PII-free CSV export
- Feedback moderation, staff and doctor account management, clinic services, and package templates

## Roles

| Role | Capabilities |
|---|---|
| **Admin** | Manage doctors, staff/doctor accounts, schedules, holidays, services, package templates, feedback moderation, and operational reports. |
| **Staff** | Manage calendars, check-ins, live queue, appointments, group sessions, offline packages, telehealth links, and rule overrides. |
| **Doctor** | View own schedule, calendar, queue, and patient feedback; update own profile; add telehealth links and complete or mark visits no-show. |
| **Patient** | Browse doctors, book solo or group visits for self or dependents, redeem packages, join waitlists, export `.ics`, join online visits, and leave reviews. |

## Tech Stack

- **Framework:** .NET 10 / ASP.NET Core Razor Pages
- **Database:** SQLite 3 (`Microsoft.EntityFrameworkCore.Sqlite` 10.0.16)
- **ORM:** Entity Framework Core 10.0.16
- **Authentication:** ASP.NET Core Identity 10.0.16
- **Email:** MailKit 5.1.0
- **UI:** Bootstrap 5.3.3, CSS Grid, and inline SVG
- **Tests:** xUnit 2.9.3
- **CI:** GitHub Actions (`actions/checkout@v4`, `actions/setup-dotnet@v4`)

## Screenshots

| Doctor directory | Doctor profile | Feedback moderation |
|---|---|---|
| ![Doctor directory](docs/screenshots/doctor-directory.png) | ![Doctor profile](docs/screenshots/doctor-profile.png) | ![Feedback moderation](docs/screenshots/feedback-moderation.png) |

| Group session | Online visit | Patient packages |
|---|---|---|
| ![Group session](docs/screenshots/group-session.png) | ![Online visit](docs/screenshots/online-visit.png) | ![Patient packages](docs/screenshots/packages.png) |

| Notification preferences | Staff calendar | Queue board |
|---|---|---|
| ![Notification preferences](docs/screenshots/notification-preferences.png) | ![Staff calendar](docs/screenshots/staff-calendar.png) | ![Queue board](docs/screenshots/queue-board.png) |

| Doctor dashboard | Admin reports | Appointment details |
|---|---|---|
| ![Doctor dashboard](docs/screenshots/doctor-dashboard.png) | ![Admin reports](docs/screenshots/admin-reports.png) | ![Appointment details](docs/screenshots/appointment-details-workflow.png) |

| Admin dashboard | Staff dashboard | Mobile calendar agenda |
|---|---|---|
| ![Admin dashboard](docs/screenshots/admin-dashboard.png) | ![Staff dashboard](docs/screenshots/staff-dashboard.png) | ![Mobile calendar agenda](docs/screenshots/mobile-agenda-360px.png) |

| Mobile patient dashboard | Mobile slot booking | |
|---|---|---|
| ![Mobile patient dashboard](docs/screenshots/mobile-patient-dashboard-360px.png) | ![Mobile slot booking](docs/screenshots/mobile-slot-booking-360px.png) | |
